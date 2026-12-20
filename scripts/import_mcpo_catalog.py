"""Convert an existing mcpo server inventory to ToolGateway's canonical catalog.

Input/output may contain credentials. Neither is printed. Output must be a new
file outside a Git checkout, in an operator-protected configuration directory.
"""
import argparse
import ipaddress
import json
import ntpath
import re
import string
from pathlib import Path
from urllib.parse import urlsplit

# mcpo hides the tools named in disabledTools (older spelling disabled_tools); exclude_tools is this script's own.
EXCLUSION_KEYS = ("disabledTools", "disabled_tools", "exclude_tools")
# mcpo's normalize_server_type accepts all three Streamable HTTP spellings, which ToolAgent's Http transport tries
# first; "http" is accepted as before.
REMOTE_TYPES = ("http", "streamable-http", "streamable_http", "streamablehttp")
DEFAULT_PORTS = {"http": 80, "https": 443}
# A host name whose labels start and end with a letter or digit, or a bracketed IPv6 address, then an optional
# port. Python and .NET's Uri read these the same way; other spellings are rejected rather than guessed.
LABEL = r"[A-Za-z0-9](?:[A-Za-z0-9_-]*[A-Za-z0-9])?"
NETLOC = re.compile(rf"(?:\[(?P<ipv6>[0-9A-Fa-f:.]+)\]|(?P<host>{LABEL}(?:\.{LABEL})*))(?::(?P<port>[0-9]*))?")
NUMERIC_LABEL = re.compile(r"0[xX][0-9A-Fa-f]*|[0-9]+")
# Both HTTP clients send VERBATIM characters (and upper-case escapes of other than unreserved characters) as written
# and escape the rest as UTF-8; spellings one of them would rewrite are refused in http_endpoint.
UNRESERVED = frozenset(string.ascii_letters + string.digits + "-._~")
VERBATIM = UNRESERVED | frozenset("!$&'()*+,;=:@/?[]%")
ESCAPE = re.compile(r"%([0-9A-Fa-f]{2})")
DOT_SEGMENT = re.compile(r"(?:\.|%2[Ee]){1,2}")
# .NET's request headers accept only RFC 9110 token names and refuse content headers. The SDK sets Accept and the
# MCP headers itself (Mcp-Param-* too).
HEADER_NAME = re.compile(r"[!#$%&'*+.^_`|~0-9A-Za-z-]+")
UNSENDABLE_HEADERS = frozenset(name.casefold() for name in (
    "Allow", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Length", "Content-Location",
    "Content-MD5", "Content-Range", "Content-Type", "Expires", "Last-Modified",
    "Accept", "Mcp-Session-Id", "MCP-Protocol-Version", "Last-Event-ID", "Mcp-Method", "Mcp-Name"))
# cmd.exe expands % and ! (delayed expansion), pairs quotes its own way and treats & | < > ^ as operators; in the
# command itself , ; = ( ) also stop it from starting.
CMD_SPECIAL = frozenset('"%!&|<>^')
COMMAND_SPECIAL = CMD_SPECIAL | frozenset(",;=()")


class CatalogError(ValueError):
    """An input the catalog cannot represent. Messages name the rule, never input values."""


def convert(document):
    servers = document.get("mcpServers") if isinstance(document, dict) else None
    if not isinstance(servers, dict):
        raise CatalogError("Expected an mcpServers object")
    catalog, names, connections = [], set(), set()
    for position, (name, source) in enumerate(servers.items(), start=1):
        try:
            item = convert_source(name, source)
            if item is None:
                continue
            if name.lower() in names:
                raise CatalogError("Duplicate server name (case-insensitive)")
            names.add(name.lower())
            identity = connection_identity(item)
            if identity in connections:
                raise CatalogError("Duplicate enabled MCP connection; keep one canonical server name")
            connections.add(identity)
        except CatalogError as error:
            # Name the entry by position: names and values stay out of the output.
            raise CatalogError(f"mcpServers entry {position}: {error}") from None
        catalog.append(item)
    return {"Plugins": {"ToolAgent": {"McpServers": catalog}}}


def convert_source(name, source):
    if not isinstance(source, dict):
        raise CatalogError("Each server must be an object")
    disabled = source.get("disabled", False)
    if not isinstance(disabled, bool):
        raise CatalogError("disabled must be true or false")
    if disabled:
        # Left out unchecked, as ToolAgentConfigValidator ignores disabled servers; it reserves no name.
        return None
    if not isinstance(name, str) or not re.fullmatch(r"[A-Za-z0-9-]{1,32}", name):
        raise CatalogError("Server names must be 1-32 letters, digits or hyphens")
    # mcpo can sign in with OAuth and forward caller headers, but ToolAgent sends only the static Headers,
    # so a converted entry would connect differently. Those credentials must be migrated by hand.
    if source.get("oauth"):
        raise CatalogError("mcpo OAuth sign-in cannot be migrated; set up the backend credential by hand")
    forwarding = source.get("client_header_forwarding")
    if forwarding and (not isinstance(forwarding, dict) or not isinstance(forwarding.get("enabled", False), bool)):
        raise CatalogError("client_header_forwarding must be an object with a true or false enabled flag")
    if forwarding and forwarding.get("enabled"):
        raise CatalogError("Client header forwarding cannot be migrated; ToolGateway does not forward caller headers")
    if "command" in source and "url" in source:
        raise CatalogError("Choose command or URL for each server")
    item = {"Name": name, "Enabled": True}
    declared = source.get("type")
    if "command" in source:
        # mcpo requires a url for sse and streamable-http: such an entry is malformed, not a process to launch.
        if declared not in (None, "stdio"):
            raise CatalogError("A server with a command must have no type or type stdio")
        if not isinstance(source["command"], str) or not source["command"].strip():
            raise CatalogError("Stdio command must be nonempty")
        arguments = source.get("args", [])
        if not isinstance(arguments, list) or any(not isinstance(a, str) for a in arguments):
            raise CatalogError("Stdio args must be an array of strings")
        check_command_line(source["command"], arguments)
        item.update(Transport="Stdio", Command=source["command"], Arguments=arguments)
        # mcpo treats a null cwd or headers value like a missing one.
        if source.get("cwd") is not None:
            if not isinstance(source["cwd"], str):
                raise CatalogError("Stdio cwd must be a string")
            # mcpo resolved a relative cwd against the folder it started in; ToolGateway would use its own instead. cmd.exe,
            # which the SDK starts commands through, refuses a UNC or device folder and starts in C:\Windows.
            if not re.fullmatch(r"[A-Za-z]:[\\/].*", source["cwd"]):
                raise CatalogError("Stdio cwd must be a drive path such as C:\\work: a relative one would move to ToolGateway's "
                                   "folder, and cmd.exe does not start in a UNC folder")
            item["WorkingDirectory"] = source["cwd"]
        item["Environment"] = environment_map(source.get("env", {}))
    elif "url" in source:
        http_endpoint(source["url"])
        # mcpo connects to an sse entry, and to a url without a type, with an SSE GET. The catalog has no SSE-only mode,
        # and ToolAgent's auto-detection POSTs first and keeps any successful reply, such as a proxy's HTML page.
        if declared in (None, "sse"):
            raise CatalogError("SSE servers (type sse, or a url without a type) cannot be migrated: ToolAgent tries "
                               "Streamable HTTP first; use the server's Streamable HTTP endpoint")
        if declared not in REMOTE_TYPES:
            raise CatalogError("Unsupported HTTP transport")
        headers = source.get("headers")
        item.update(Transport="Http", Url=source["url"], Headers=header_map({} if headers is None else headers))
    else:
        raise CatalogError("Enabled server needs a command or URL")
    include, exclude = tool_names(source, ("include_tools",)), tool_names(source, EXCLUSION_KEYS)
    if include and exclude:
        raise CatalogError("Use include_tools or an exclusion list (disabledTools, disabled_tools, exclude_tools), not both")
    item.update(IncludeTools=include, ExcludeTools=exclude)
    return item


def check_command_line(command, arguments):
    # On Windows the SDK starts every command as cmd.exe /c, and mcpo starts .cmd shims such as npx.cmd through cmd.exe
    # without the SDK's escaping. Text cmd.exe would expand, split or re-quote is refused rather than rewritten; the
    # characters still allowed reach the program unchanged when the command itself has no spaces.
    if any(character in COMMAND_SPECIAL or character.isspace() or not character.isprintable() for character in command):
        raise CatalogError('A command must not contain spaces or any of " % ! & | < > ^ , ; = ( ), as Windows runs it '
                           "through cmd.exe")
    for argument in arguments:
        if any(character in CMD_SPECIAL or (not character.isprintable() and character != "\t") for character in argument):
            raise CatalogError('Arguments must not contain control characters or any of " % ! & | < > ^, as Windows runs '
                               "commands through cmd.exe")


def connection_identity(item):
    # Do not register the same source under two aliases. Credentials and tool
    # filters are part of identity because they can describe distinct permissions.
    identity = {k: v for k, v in item.items() if k != "Name"}
    if item["Transport"] == "Http":
        # Compare endpoints as .NET's Uri resolves them (scheme and host ignore case, default ports are implied,
        # an empty path is "/") and header names ignoring case. Paths and header values stay distinct.
        identity["Url"] = http_endpoint(item["Url"])
        identity["Headers"] = {key.casefold(): value for key, value in item["Headers"].items()}
    else:
        # Windows, where ToolGateway runs, reads environment names without regard to case and resolves a path the same
        # whatever its case, separators, trailing separator or . and .. segments. The emitted values are kept.
        identity["Environment"] = {key.casefold(): value for key, value in item["Environment"].items()}
        for key in ("Command", "WorkingDirectory"):
            if key in item:
                identity[key] = ntpath.normcase(ntpath.normpath(item[key]))
        # cmd.exe finds npx as npx.cmd and uvx as uvx.exe through PATHEXT, so such an extension does not distinguish.
        identity["Command"] = re.sub(r"\.(?:com|exe|bat|cmd)$", "", identity["Command"])
    return json.dumps(identity, sort_keys=True)


def tool_names(source, keys):
    lists = []
    for key in keys:
        if key in source:
            values = source[key]
            if not isinstance(values, list) or any(not isinstance(v, str) or not v for v in values):
                raise CatalogError("Tool filters must be arrays of nonempty tool names")
            lists.append(sorted(set(values)))
    # mcpo reads disabledTools and ignores disabled_tools when both are set; never guess between lists that differ.
    if any(values != lists[0] for values in lists[1:]):
        raise CatalogError("disabledTools, disabled_tools and exclude_tools disagree; keep one list")
    return lists[0] if lists else []


def http_endpoint(url):
    """Checks a URL against ToolAgentConfigValidator; returns (scheme, host, port, path, query) as .NET requests it."""
    if not isinstance(url, str):
        raise CatalogError("HTTP URL must be a string")
    # urlsplit silently drops tabs and newlines and .NET trims or rejects them, so both could read different hosts.
    if any(character.isspace() or not character.isprintable() for character in url):
        raise CatalogError("HTTP URL must not contain spaces or control characters")
    # After a "%" that starts no escape, .NET reads the rest of the URL differently; RFC 3986 forbids it anyway.
    if re.search(r"%(?![0-9A-Fa-f]{2})", url):
        raise CatalogError("HTTP URL has a % that does not start an escape such as %20")
    try:
        parsed = urlsplit(url)
    except ValueError:
        raise CatalogError("HTTP URL is malformed") from None
    # mcpo's HTTPX sends %2E escapes as written and drops the trailing slash when it removes a final "..", while .NET's
    # Uri decodes %2E and removes dot segments: the request would reach another endpoint.
    if any(DOT_SEGMENT.fullmatch(segment) for segment in parsed.path.split("/")):
        raise CatalogError("HTTP URL paths must not contain . or .. segments, escaped or not")
    # HTTPX 0.28.1 sends these as written, while .NET escapes them, decodes escaped unreserved characters and upper-cases
    # escaped UTF-8; a server that signs or routes on the raw request target would see a different one.
    target = parsed.path + parsed.query
    if any(character in "\\^|`{}" for character in target):
        raise CatalogError("HTTP URL paths and queries must not contain \\ ^ | ` { }, which mcpo and ToolAgent send "
                           "differently")
    if any(escape[1] != escape[1].upper() or chr(int(escape[1], 16)) in UNRESERVED for escape in ESCAPE.finditer(target)):
        raise CatalogError("Write URL escapes in upper case and leave letters, digits and - . _ ~ unescaped, as .NET "
                           "rewrites them")
    endpoint = NETLOC.fullmatch(parsed.netloc)
    if parsed.scheme not in DEFAULT_PORTS or not endpoint:
        raise CatalogError("Use an HTTP(S) URL with a plain ASCII host name or IP address and no embedded credentials")
    # DNS limits; .NET's Uri also rejects a leading all-digit label longer than 63 characters.
    if endpoint["host"] and (len(endpoint["host"]) > 253 or any(len(label) > 63 for label in endpoint["host"].split("."))):
        raise CatalogError("Host names allow at most 63 characters per label and 253 in all")
    # .NET's Uri reads an all-numeric host such as 127.1, 0x7f000001 or 2130706433 as IPv4 and rewrites it, while HTTPX
    # resolves it as a name; only a plain dotted quad names one address for both.
    if endpoint["host"] and all(NUMERIC_LABEL.fullmatch(label) for label in endpoint["host"].split(".")):
        try:
            ipaddress.IPv4Address(endpoint["host"])
        except ValueError:
            raise CatalogError("Write an IPv4 host as four plain decimal numbers, such as 127.0.0.1") from None
    port = int(endpoint["port"]) if endpoint["port"] else DEFAULT_PORTS[parsed.scheme]
    if not 1 <= port <= 65535:
        raise CatalogError("HTTP URL port must be 1-65535")
    try:
        host = str(ipaddress.IPv6Address(endpoint["ipv6"])) if endpoint["ipv6"] else endpoint["host"].lower()
    except ValueError:
        raise CatalogError("HTTP URL has an invalid IPv6 address") from None
    # ToolAgent allows plain http only to loopback hosts, and a single invalid server stops the whole plugin.
    if parsed.scheme == "http" and not is_loopback(host):
        raise CatalogError("Plain http is allowed only for localhost, 127.x.x.x or [::1]; use https")
    # HttpClient sends no fragment; .NET requests "/" for an empty path.
    return parsed.scheme, host, port, as_sent(parsed.path) or "/", as_sent(parsed.query)


def as_sent(text):
    """Spells an accepted path or query as both HTTP clients send it: other than VERBATIM characters escaped as UTF-8."""
    return "".join(character if character in VERBATIM else "".join(f"%{byte:02X}" for byte in character.encode("utf-8"))
                   for character in text)


def is_loopback(host):
    try:
        address = ipaddress.ip_address(host)
    except ValueError:
        return host == "localhost"
    return address == ipaddress.IPv6Address("::1") or (address.version == 4 and address.is_loopback)


def string_map(value):
    if not isinstance(value, dict) or any(not isinstance(k, str) or not isinstance(v, str) for k, v in value.items()):
        raise CatalogError("Environment and headers must map strings to strings")
    # ASP.NET configuration keys ignore case (a case-only duplicate stops the file from loading) and ':' separates
    # sections, so such names would not reach ToolAgent as written. casefold covers every .NET case-insensitive pair.
    if len({key.casefold() for key in value}) != len(value) or any(not key or ":" in key for key in value):
        raise CatalogError("Environment and header names must be nonempty, unique ignoring case and free of ':'")
    return dict(value)


def environment_map(value):
    # Windows keeps a process environment as NUL-separated name=value records: a = in a name moves the rest into the
    # value, and a NUL stops the process from starting.
    environment = string_map(value)
    if any("=" in name or "\0" in name or "\0" in text for name, text in environment.items()):
        raise CatalogError("Environment names must not contain = or NUL, and values must not contain NUL")
    return environment


def header_map(value):
    # The SDK adds Headers with HttpRequestHeaders.TryAddWithoutValidation and fails the connection, logging the value,
    # when it refuses one; a header the SDK sets itself would get a second value.
    headers = string_map(value)
    for name, text in headers.items():
        if not HEADER_NAME.fullmatch(name):
            raise CatalogError("Header names must be HTTP tokens: letters, digits and !#$%&'*+-.^_`|~")
        if name.casefold() in UNSENDABLE_HEADERS or name.casefold().startswith("mcp-param-"):
            raise CatalogError("Content headers such as Content-Type, and the Accept and MCP headers the transport sets, "
                               "cannot be configured")
        # .NET sends a CR or LF raw, which injects header lines, and fails a request with a non-ASCII value.
        if any(not (" " <= character <= "~" or character == "\t") for character in text):
            raise CatalogError("Header values must be visible ASCII characters, spaces or tabs")
        # HTTPX decompresses responses for mcpo; the SDK's HttpClient does not, so a compressed reply would be unreadable.
        if name.casefold() == "accept-encoding" and text.strip().casefold() != "identity":
            raise CatalogError("Accept-Encoding may only be identity, as ToolAgent's HTTP client does not decompress responses")
    return headers


def load_source(path):
    with Path(path).open(encoding="utf-8-sig") as source:
        return json.load(source, object_pairs_hook=unique_keys)


def unique_keys(pairs):
    # json.load keeps only the last of repeated keys, so a repeated server or setting would vanish unseen.
    document = dict(pairs)
    if len(document) != len(pairs):
        raise CatalogError("A JSON object repeats a key; remove the repeated server or setting")
    return document


def write_private_output(path, document):
    path = Path(path).resolve()
    if any((parent / ".git").exists() for parent in path.parents):
        raise ValueError("Credential-bearing configuration must be outside a Git checkout")
    if not path.parent.is_dir():
        raise ValueError("Create a protected output directory first")
    # Serialize and encode before the file exists: json.load accepts escaped unpaired surrogates that UTF-8 cannot carry.
    text = json.dumps(document, indent=2, ensure_ascii=False) + "\n"
    try:
        text.encode("utf-8")
    except UnicodeEncodeError:
        raise CatalogError("The catalog has text that is not valid Unicode, such as an unpaired surrogate escape") from None
    output = path.open("x", encoding="utf-8")  # exclusive: from here on the file is this run's own
    try:
        with output:
            output.write(text)
    except BaseException:
        # Leave no partial credential-bearing file, which would also block a retry with the same path.
        path.unlink(missing_ok=True)
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        document = load_source(args.source)
        result = convert(document)
        write_private_output(args.output, result)
    except CatalogError as error:
        parser.exit(2, f"Catalog conversion failed: {error}. Input values were not logged.\n")
    except (ValueError, OSError):
        parser.exit(2, "Catalog conversion failed. Check input shape, duplicate sources and the protected output path. Input values were not logged.\n")
    converted = len(result["Plugins"]["ToolAgent"]["McpServers"])
    # mcpo itself does not read "disabled", so say how many sources the catalog leaves out.
    print(f"Converted {converted} enabled MCP sources; left out {len(document['mcpServers']) - converted} disabled. "
          "Credentials were not printed.")


if __name__ == "__main__":
    main()
