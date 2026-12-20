"""Verify authenticated agent JSON/SSE responses and executed tool traces; print no credentials."""
import argparse
import http.client
import json
import os
from pathlib import Path
import re
import time
import urllib.error
import urllib.parse
import urllib.request

TOOL_NAME = re.compile(r"[A-Za-z0-9_-]{1,64}")  # the gateway's tool naming rule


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
    # The agent streams one completion with one choice (index 0); never stitch an answer from different ones.
    completion = chunks[0].get("id")
    if not isinstance(completion, str) or not completion or any(chunk.get("id") != completion for chunk in chunks):
        raise ValueError("Stream chunks belong to different completions")
    choices = [single_choice(chunk) for chunk in chunks]
    if any(choice.get("finish_reason") is not None for choice in choices[:-1]):
        raise ValueError("Stream finished before its last chunk")
    # AgentEndpoints.Chunk() always sends a delta object, even an empty one; its content is text or absent.
    if any(not isinstance(choice.get("delta"), dict) or not isinstance(choice["delta"].get("content"), (str, type(None)))
           for choice in choices):
        raise ValueError("Each stream choice must carry a delta with text content")
    content = "".join(choice["delta"].get("content") or "" for choice in choices)
    trace = next((chunk["tool_trace"] for chunk in reversed(chunks) if "tool_trace" in chunk), {})
    return {"model": model, "tool_trace": trace,
            "choices": [{"index": 0, "message": {"content": content}, "finish_reason": choices[-1].get("finish_reason")}]}


def single_choice(response):
    """Return the one choice, index 0, of an agent completion or stream chunk; the agent never returns more."""
    choices = response.get("choices")
    if (not isinstance(choices, list) or len(choices) != 1 or not isinstance(choices[0], dict)
            or type(choices[0].get("index")) is not int or choices[0]["index"] != 0):
        raise ValueError("A completion or stream chunk must carry exactly one choice, index 0")
    return choices[0]


def trace_summary(trace):
    """Return the inference count and executed tool names of a trace whose fields have the agent's types."""
    if not isinstance(trace, dict) or type(trace.get("inference_calls")) is not int or not isinstance(trace.get("calls"), list):
        raise ValueError("Invalid tool trace")
    if any(not isinstance(call, dict) or not isinstance(call.get("name"), str) or type(call.get("is_error")) is not bool
           for call in trace["calls"]):
        raise ValueError("Invalid tool trace entry")
    executed = [call["name"] for call in trace["calls"] if not call["is_error"]]
    if any(not TOOL_NAME.fullmatch(name) for name in executed):
        raise ValueError("Invalid executed tool name")
    return trace["inference_calls"], executed


def verify(base, token, model, timeout, generate=False, expected_tool="gateway__gateway_status"):
    base = validate_base(base)
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    checks = []

    def request(path, credential, body=None, accept="application/json"):
        headers = {"Accept": accept, "Content-Type": "application/json"}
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
            # read(amt) returns a short body without raising when a fixed-length response closes early.
            length = response.headers.get("Content-Length")
            if length is not None and not response.headers.get("Transfer-Encoding") and len(data) != int(length):
                raise http.client.IncompleteRead(data, int(length) - len(data))
            # get_content_type() drops parameters such as charset and lowercases the media type.
            return response.status, data.decode(), round(time.monotonic() - started, 3), response.headers.get_content_type()

    for name, credential in [("missing_token", None), ("wrong_token", "tgk_invalid")]:
        status, _, elapsed, _ = request("/models", credential)
        checks.append({"check": name, "passed": status == 401, "status": status, "seconds": elapsed})
    status, body, elapsed, media_type = request("/models", token)
    listing = json.loads(body) if status == 200 else None
    # Like a completion, a model list that reports an error fails before its data is read.
    models = listing.get("data") if isinstance(listing, dict) and "error" not in listing else None
    checks.append({"check": "authenticated_model", "status": status, "seconds": elapsed,
                   "passed": status == 200 and media_type == "application/json" and isinstance(models, list)
                   and any(isinstance(entry, dict) and entry.get("id") == model for entry in models)})
    if generate and all(check["passed"] for check in checks):
        for stream in [False, True]:
            status, body, elapsed, media_type = request("/chat/completions", token, {
                "model": model, "stream": stream, "tool_trace": True,
                "messages": [{"role": "user", "content": f"Call {expected_tool} and report the current gateway status using its result."}]},
                "text/event-stream" if stream else "application/json")
            passed, inference_calls, executed = False, None, []
            try:
                if status == 200:
                    result = extract_stream(body) if stream else json.loads(body)
                    # extract_stream() rejects error chunks; a JSON completion gets the same rule.
                    if not isinstance(result, dict) or "error" in result:
                        raise ValueError("Completion reports an error")
                    choice = single_choice(result)
                    content = choice["message"].get("content")
                    inference_calls, executed = trace_summary(result.get("tool_trace"))
                    passed = (media_type == ("text/event-stream" if stream else "application/json")
                              and result.get("model") == model and choice.get("finish_reason") == "stop"
                              and isinstance(content, str) and bool(content.strip())
                              and expected_tool in executed and inference_calls >= 2)
            except (ValueError, KeyError, IndexError, TypeError, AttributeError):
                passed, inference_calls, executed = False, None, []
            checks.append({"check": "agent_sse" if stream else "agent_json", "passed": passed, "status": status,
                           "seconds": elapsed, "inference_calls": inference_calls, "executed_tools": executed})
    return {"base_url": base, "model": model, "generation_requested": generate, "checks": checks,
            "passed": all(check["passed"] for check in checks), "uses_https": uses_https(base)}


def uses_https(base):
    # urlsplit() lowercases the scheme, as urllib does when it sends the request, so HTTPS:// counts.
    return urllib.parse.urlsplit(base).scheme == "https"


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
        # Reserve the report before any request, so an unusable path cannot cost a finished generation run.
        output = args.report.open("x", encoding="utf-8") if args.report else None
    except OSError as error:
        raise SystemExit("Cannot create the report file (" + type(error).__name__ + "); nothing was verified.")
    try:
        token = os.environ[args.token_env] if args.token_env else args.token_file.read_text(encoding="utf-8-sig").strip()
        if not token or not 1 <= args.timeout <= 1800:
            raise ValueError("Empty credential or invalid timeout")
        report = verify(args.base_url, token, args.model, args.timeout, args.generate, args.expected_tool)
    except (OSError, ValueError, KeyError, TypeError, AttributeError, http.client.HTTPException) as error:
        # HTTPException covers IncompleteRead, which a chunked response cut off mid-chunk raises.
        report = {"passed": False, "error": type(error).__name__}
    print(json.dumps(report))
    if output:
        try:
            with output:
                json.dump(report, output, indent=2)
        except OSError as error:
            raise SystemExit("Writing the report failed (" + type(error).__name__ + "); the result is printed above.")
    raise SystemExit(0 if report["passed"] else 1)


if __name__ == "__main__":
    main()
