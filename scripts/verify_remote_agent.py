"""Verify authenticated agent JSON/SSE responses and executed tool traces; print no credentials."""
import argparse
import json
import os
from pathlib import Path
import time
import urllib.error
import urllib.parse
import urllib.request


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def validate_base(value):
    url = urllib.parse.urlsplit(value)
    if url.username or url.password or url.query or url.fragment:
        raise ValueError("Base URL cannot contain credentials, query or fragment")
    if url.scheme != "https" and not (url.scheme == "http" and url.hostname in {"127.0.0.1", "::1", "localhost"}):
        raise ValueError("Use HTTPS, or HTTP on loopback for a local candidate")
    if not url.path.rstrip("/").endswith("/v1"):
        raise ValueError("Base URL must include /v1")
    return value.rstrip("/")


def sse_events(body):
    """Return the data of each complete SSE event; comments are skipped and a cut-off event is rejected."""
    lines = body.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    events, data = [], None
    for line in lines[:-1]:
        if not line:
            if data is not None:
                events.append("\n".join(data))
            data = None
        elif not line.startswith(":"):
            field, _, value = line.partition(":")
            if field != "data":
                raise ValueError("Unexpected SSE field")
            data = (data or []) + [value.removeprefix(" ")]
    if data is not None or lines[-1]:
        raise ValueError("Stream ended inside an event")
    return events


def extract_stream(body):
    """Assemble the streamed chunks into the shape of a non-streaming completion."""
    events = sse_events(body)
    if events.count("[DONE]") != 1 or events[-1] != "[DONE]":
        raise ValueError("Stream must end with exactly one DONE event")
    chunks = [json.loads(event) for event in events[:-1]]
    if not chunks or any(not isinstance(chunk, dict) or "error" in chunk for chunk in chunks):
        raise ValueError("Stream ended without a successful completion")
    model = chunks[0].get("model")
    if any(chunk.get("model") != model for chunk in chunks):
        raise ValueError("Stream chunks name different models")
    choices = [choice for chunk in chunks for choice in chunk.get("choices", [])]
    reasons = [choice.get("finish_reason") for choice in choices]
    if any(reason is not None for reason in reasons[:-1]):
        raise ValueError("Stream finished before its last chunk")
    content = "".join(choice.get("delta", {}).get("content") or "" for choice in choices)
    trace = next((chunk["tool_trace"] for chunk in reversed(chunks) if "tool_trace" in chunk), {})
    return {"model": model, "choices": [{"message": {"content": content}, "finish_reason": reasons[-1] if reasons else None}],
            "tool_trace": trace}


def verify(base, token, model, timeout, generate=False, expected_tool="gateway__gateway_status"):
    base = validate_base(base)
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    checks = []

    def request(path, credential, body=None):
        headers = {"Accept": "application/json", "Content-Type": "application/json"}
        if credential:
            headers["Authorization"] = "Bearer " + credential
        req = urllib.request.Request(base + path, headers=headers,
                                     data=None if body is None else json.dumps(body).encode())
        started = time.monotonic()
        try:
            response = opener.open(req, timeout=timeout)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            data = response.read(2_000_001)
            if len(data) > 2_000_000:
                raise ValueError("Response exceeds verification limit")
            return response.status, data.decode(), round(time.monotonic() - started, 3)

    for name, credential in [("missing_token", None), ("wrong_token", "tgk_invalid")]:
        status, _, elapsed = request("/models", credential)
        checks.append({"check": name, "passed": status == 401, "status": status, "seconds": elapsed})
    status, body, elapsed = request("/models", token)
    models = json.loads(body).get("data", []) if status == 200 else []
    checks.append({"check": "authenticated_model", "passed": status == 200 and any(m.get("id") == model for m in models),
                   "status": status, "seconds": elapsed})
    if generate and all(check["passed"] for check in checks):
        for stream in [False, True]:
            status, body, elapsed = request("/chat/completions", token, {
                "model": model, "stream": stream, "tool_trace": True,
                "messages": [{"role": "user", "content": f"Call {expected_tool} and report the current gateway status using its result."}]})
            content, trace = "", {}
            try:
                if status == 200:
                    result = extract_stream(body) if stream else json.loads(body)
                    if result.get("model") != model:
                        raise ValueError("Completion names another model")
                    if result["choices"][0].get("finish_reason") != "stop":
                        raise ValueError("Completion ended before its final answer")
                    content = result["choices"][0]["message"].get("content") or ""
                    trace = result.get("tool_trace", {})
                if not isinstance(content, str) or not isinstance(trace, dict) or not isinstance(trace.get("calls", []), list):
                    raise ValueError("Invalid completion or trace structure")
                calls = trace.get("calls", [])
                if any(not isinstance(call, dict) for call in calls):
                    raise ValueError("Invalid tool trace entry")
                executed = any(call.get("name") == expected_tool and call.get("is_error") is False for call in calls)
                passed = bool(content.strip()) and executed and trace.get("inference_calls", 0) >= 2
            except (ValueError, KeyError, IndexError, TypeError, AttributeError):
                passed = False
                trace = {}
            checks.append({"check": "agent_sse" if stream else "agent_json", "passed": passed, "status": status,
                           "seconds": elapsed, "inference_calls": trace.get("inference_calls"),
                           "executed_tools": [call.get("name") for call in trace.get("calls", []) if call.get("is_error") is False]})
    return {"base_url": base, "model": model, "generation_requested": generate, "checks": checks,
            "passed": all(check["passed"] for check in checks), "uses_https": base.startswith("https://")}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base-url", required=True)
    parser.add_argument("--model", default="dell-gpt-oss")
    keys = parser.add_mutually_exclusive_group(required=True)
    keys.add_argument("--token-env")
    keys.add_argument("--token-file", type=Path)
    parser.add_argument("--timeout", type=int, default=960, help="Socket timeout; permits cold model loading")
    parser.add_argument("--generate", action="store_true", help="Runs two real inference/tool loops: JSON and SSE")
    parser.add_argument("--expected-tool", default="gateway__gateway_status")
    parser.add_argument("--report", type=Path)
    args = parser.parse_args()
    try:
        token = os.environ[args.token_env] if args.token_env else args.token_file.read_text(encoding="utf-8-sig").strip()
        if not token or not 1 <= args.timeout <= 1800:
            raise ValueError("Empty credential or invalid timeout")
        report = verify(args.base_url, token, args.model, args.timeout, args.generate, args.expected_tool)
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        report = {"passed": False, "error": type(error).__name__}
    if args.report:
        with args.report.open("x", encoding="utf-8") as output:
            json.dump(report, output, indent=2)
    print(json.dumps(report))
    raise SystemExit(0 if report["passed"] else 1)


if __name__ == "__main__":
    main()
