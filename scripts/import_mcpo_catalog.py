"""Convert an existing mcpo server inventory to ToolGateway's canonical catalog.

Input/output may contain credentials. Neither is printed. Output must be a new
file outside a Git checkout, in an operator-protected configuration directory.
"""
import argparse
import json
import re
from pathlib import Path
from urllib.parse import urlsplit

# mcpo hides the tools named in disabledTools (older spelling disabled_tools); exclude_tools is this script's own.
EXCLUSION_KEYS = ("disabledTools", "disabled_tools", "exclude_tools")


class CatalogError(ValueError):
    """An input the catalog cannot represent. Messages name the rule, never input values."""


def convert(document):
    servers = document.get("mcpServers") if isinstance(document, dict) else None
    if not isinstance(servers, dict):
        raise CatalogError("Expected an mcpServers object")
    catalog, names, connections = [], set(), set()
    for position, (name, source) in enumerate(servers.items(), start=1):
        try:
            if not isinstance(name, str) or not re.fullmatch(r"[A-Za-z0-9-]{1,32}", name):
                raise CatalogError("Server names must be 1-32 letters, digits or hyphens")
            if name.lower() in names:
                raise CatalogError("Duplicate server name (case-insensitive)")
            names.add(name.lower())
            item = convert_source(name, source)
            if item is None:
                continue
            # Do not register the same source under two aliases. Credentials and tool
            # filters are part of identity because they can describe distinct permissions.
            identity = json.dumps({k: v for k, v in item.items() if k != "Name"}, sort_keys=True)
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
    if source.get("disabled", False) is True:
        return None
    if "command" in source and "url" in source:
        raise CatalogError("Choose command or URL for each server")
    item = {"Name": name, "Enabled": True}
    if "command" in source:
        if not isinstance(source["command"], str) or not source["command"].strip():
            raise CatalogError("Stdio command must be nonempty")
        arguments = source.get("args", [])
        if not isinstance(arguments, list) or any(not isinstance(a, str) for a in arguments):
            raise CatalogError("Stdio args must be an array of strings")
        item.update(Transport="Stdio", Command=source["command"], Arguments=arguments)
        if "cwd" in source:
            if not isinstance(source["cwd"], str):
                raise CatalogError("Stdio cwd must be a string")
            item["WorkingDirectory"] = source["cwd"]
        item["Environment"] = string_map(source.get("env", {}))
    elif "url" in source:
        url = source["url"]
        if not isinstance(url, str):
            raise CatalogError("HTTP URL must be a string")
        parsed = urlsplit(url)
        if parsed.scheme not in ("http", "https") or not parsed.hostname or parsed.username or parsed.password:
            raise CatalogError("Use an HTTP(S) URL without embedded credentials")
        transport = source.get("type", "http")
        if transport not in ("http", "sse", "streamable_http", "streamable-http"):
            raise CatalogError("Unsupported HTTP transport")
        item.update(Transport="Http", Url=url, Headers=string_map(source.get("headers", {})))
    else:
        raise CatalogError("Enabled server needs a command or URL")
    include, exclude = tool_names(source, ("include_tools",)), tool_names(source, EXCLUSION_KEYS)
    if include and exclude:
        raise CatalogError("Use include_tools or an exclusion list (disabledTools, disabled_tools, exclude_tools), not both")
    item.update(IncludeTools=include, ExcludeTools=exclude)
    return item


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


def string_map(value):
    if not isinstance(value, dict) or any(not isinstance(k, str) or not isinstance(v, str) for k, v in value.items()):
        raise CatalogError("Environment and headers must map strings to strings")
    return dict(value)


def write_private_output(path, document):
    path = Path(path).resolve()
    if any((parent / ".git").exists() for parent in path.parents):
        raise ValueError("Credential-bearing configuration must be outside a Git checkout")
    if not path.parent.is_dir():
        raise ValueError("Create a protected output directory first")
    with path.open("x", encoding="utf-8") as output:
        json.dump(document, output, indent=2, ensure_ascii=False)
        output.write("\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        with args.source.open(encoding="utf-8-sig") as source:
            result = convert(json.load(source))
        write_private_output(args.output, result)
    except CatalogError as error:
        parser.exit(2, f"Catalog conversion failed: {error}. Input values were not logged.\n")
    except (ValueError, OSError):
        parser.exit(2, "Catalog conversion failed. Check input shape, duplicate sources and the protected output path. Input values were not logged.\n")
    print(f"Converted {len(result['Plugins']['ToolAgent']['McpServers'])} enabled MCP sources. Credentials were not printed.")


if __name__ == "__main__":
    main()
