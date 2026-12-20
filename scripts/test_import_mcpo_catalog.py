import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock
from import_mcpo_catalog import CatalogError, convert, write_private_output

SCRIPT = Path(__file__).with_name("import_mcpo_catalog.py")


def run_cli(source_text):
    """Runs the importer on raw JSON text in a new temporary folder; returns the process and written text."""
    with tempfile.TemporaryDirectory() as directory:
        source, target = Path(directory) / "mcpo-config.json", Path(directory) / "catalog.json"
        source.write_text(source_text, encoding="utf-8")
        process = subprocess.run([sys.executable, str(SCRIPT), str(source), str(target)],
                                 capture_output=True, text=True, check=False)
        return process, target.read_text(encoding="utf-8") if target.exists() else None


def streamable(url, **settings):
    """An mcpo Streamable HTTP entry. (mcpo reads a url without a type as SSE, which the catalog cannot keep.)"""
    return {"type": "streamable-http", "url": url, **settings}


class CatalogImportTests(unittest.TestCase):
    def test_stdio_preserves_arguments_environment_and_filters(self):
        result = convert({"mcpServers": {"files": {"command": "server", "args": ["C:/allowed root"],
            "env": {"DATA_ROOT": "private"}, "include_tools": ["read_file"]}}})
        entry = result["Plugins"]["ToolAgent"]["McpServers"][0]
        self.assertEqual(entry["Arguments"], ["C:/allowed root"])
        self.assertEqual(entry["Environment"], {"DATA_ROOT": "private"})
        self.assertEqual(entry["IncludeTools"], ["read_file"])

    def test_http_preserves_auth_and_transport(self):
        entry = convert({"mcpServers": {"kanban": streamable("https://example.com/mcp",
            headers={"Authorization": "Bearer fixture"})}})["Plugins"]["ToolAgent"]["McpServers"][0]
        self.assertEqual(entry["Transport"], "Http")
        self.assertEqual(entry["Headers"]["Authorization"], "Bearer fixture")

    def test_every_mcpo_streamable_http_spelling_converts(self):
        # mcpo's normalize_server_type accepts three spellings of Streamable HTTP.
        for transport in ["streamable-http", "streamable_http", "streamablehttp", "http"]:
            with self.subTest(transport=transport):
                entry = convert({"mcpServers": {"remote": streamable("https://example.com/mcp", type=transport)}})[
                    "Plugins"]["ToolAgent"]["McpServers"][0]
                self.assertEqual((entry["Transport"], entry["Url"]), ("Http", "https://example.com/mcp"))

    def test_host_names_keep_dns_length_limits(self):
        # .NET's Uri rejects a leading all-digit label of 64 or more characters; DNS allows 63 per label, 253 in all.
        longest = ".".join(["a" * 63] * 3 + ["b" * 61])
        for host in ["1" * 63 + ".example", longest]:
            with self.subTest(host=host):
                self.assertEqual(len(convert({"mcpServers": {"remote": streamable(f"https://{host}/mcp")}})["Plugins"]["ToolAgent"][
                    "McpServers"]), 1)
        for host in ["1" * 64 + ".example", "example." + "a" * 64, longest + "b"]:
            with self.subTest(host=host), self.assertRaises(CatalogError):
                convert({"mcpServers": {"remote": streamable(f"https://{host}/mcp")}})

    def test_numeric_hosts_must_be_plain_dotted_quads(self):
        # .NET's Uri reads all-numeric hosts in shorthand, octal, hex or one-number form as IPv4 and rewrites them,
        # while HTTPX resolves them as names; only a plain dotted quad names one address for both, with either scheme.
        for host in ["127.1", "0x7f000001", "0x7f.0.0.1", "2130706433", "0177.0.0.1", "127.000.000.001", "1.2.3.4.5", "256.1.1.1",
                     "0x"]:
            with self.subTest(host=host), self.assertRaises(CatalogError):
                convert({"mcpServers": {"remote": streamable(f"https://{host}/mcp")}})
        for host in ["127.0.0.1", "10.20.30.40", "1e10.example", "0x7f.example", "123.example"]:
            with self.subTest(host=host):
                self.assertEqual(len(convert({"mcpServers": {"remote": streamable(f"https://{host}/mcp")}})["Plugins"]["ToolAgent"][
                    "McpServers"]), 1)

    def test_declared_type_must_match_the_connection_fields(self):
        # mcpo requires a url for sse and streamable-http, so these are malformed, not local processes to launch.
        for source in [{"type": "sse", "command": "server"}, {"type": "streamable-http", "command": "server"},
                       {"type": "streamablehttp", "command": "server"}, {"type": "websocket", "command": "server"},
                       {"type": "stdio", "url": "https://example.com/mcp"}, {"type": 5, "url": "https://example.com/mcp"}]:
            with self.subTest(source=source), self.assertRaises(CatalogError):
                convert({"mcpServers": {"bad": source}})
        # A missing or null type means stdio for a command, as in mcpo.
        for source in [{"type": "stdio", "command": "server"}, {"type": None, "command": "server"}]:
            with self.subTest(source=source):
                self.assertEqual(convert({"mcpServers": {"ok": source}})["Plugins"]["ToolAgent"]["McpServers"][0]["Transport"],
                                 "Stdio")

    def test_sse_servers_are_refused(self):
        # mcpo connects to an sse entry, and to a url without a type, with an SSE GET. The catalog has no SSE-only mode,
        # and ToolAgent's auto-detection POSTs first and keeps any successful reply, such as a proxy's HTML page.
        for source in [{"type": "sse", "url": "https://example.com/sse"}, {"url": "https://example.com/sse"},
                       {"type": None, "url": "https://example.com/sse"}]:
            with self.subTest(source=source), self.assertRaises(CatalogError):
                convert({"mcpServers": {"events": source}})

    def test_http_urls_are_limited_to_what_tool_agent_accepts(self):
        for url in ["https://example.com/mcp", "HTTPS://Example.com:8443/mcp", "https://example.com:/mcp",
                    "http://localhost:8000/mcp", "http://LOCALHOST/mcp", "http://127.0.0.1:8000/mcp",
                    "http://127.10.20.30/mcp", "http://[::1]:8000/mcp", "https://[2001:db8::1]/mcp",
                    "https://my_host.example/mcp"]:
            with self.subTest(url=url):
                entry = convert({"mcpServers": {"remote": streamable(url)}})["Plugins"]["ToolAgent"]["McpServers"][0]
                self.assertEqual(entry["Url"], url)
        # ToolAgentConfigValidator rejects these, and one invalid server stops the whole plugin.
        rejected_by_tool_agent = ["http://192.168.1.20:8000/mcp", "http://example.com/mcp", "http://localhost.:8000/mcp",
                                  "https://example.org:99999/mcp", "https://example.org:abc/mcp", "https://exa mple.org/mcp",
                                  "https://exa\tmple.org/mcp", "https://example..org/mcp", "https://example.org\\mcp",
                                  "https://ex%61mple.org/mcp", "https://1.2.3.-1/mcp", "https://[::1/mcp", "https:///mcp"]
        # .NET accepts these, but they are not plain enough to be sure both parsers read the same endpoint.
        unclear = ["http://[::ffff:127.0.0.1]/mcp", "http://127.1/mcp", "https://example.org:0/mcp",
                   "https://b\u00fccher.example/mcp", " https://example.org/mcp", "https://example.org/mcp\n",
                   "https://@example.org/mcp"]
        for url in rejected_by_tool_agent + unclear:
            with self.subTest(url=url), self.assertRaises(CatalogError):
                convert({"mcpServers": {"remote": streamable(url)}})

    def test_authentication_the_catalog_cannot_carry_is_rejected(self):
        remote = {"type": "streamable-http", "url": "https://example.com/mcp"}
        for source in [{**remote, "oauth": {"server_url": "https://example.com"}},
                       {"command": "server", "oauth": {"server_url": "https://example.com"}},
                       {**remote, "client_header_forwarding": {"enabled": True, "whitelist": ["X-User-*"]}},
                       {**remote, "client_header_forwarding": {"enabled": "yes"}},
                       {**remote, "client_header_forwarding": "on"}]:
            with self.subTest(source=source), self.assertRaises(CatalogError):
                convert({"mcpServers": {"remote": source}})
        # Empty or switched-off settings change nothing in mcpo either.
        for source in [{**remote, "oauth": {}}, {**remote, "client_header_forwarding": {"enabled": False}}]:
            with self.subTest(source=source):
                self.assertEqual(len(convert({"mcpServers": {"remote": source}})["Plugins"]["ToolAgent"]["McpServers"]), 1)

    def test_header_and_environment_names_survive_aspnet_configuration(self):
        # The JSON configuration provider throws on keys that differ only in case and reads ':' as a section path.
        for field, source in [("headers", streamable("https://example.com/mcp")), ("env", {"command": "server"})]:
            for names in [{"X-Test": "1", "x-test": "2"}, {"\u03c3": "1", "\u03c2": "2"}, {"A:B": "1"}, {"": "1"}]:
                with self.subTest(field=field, names=names), self.assertRaises(CatalogError):
                    convert({"mcpServers": {"bad": {**source, field: names}}})

    def test_headers_must_be_sendable_by_the_mcp_transport(self):
        # The SDK adds Headers with HttpRequestHeaders.TryAddWithoutValidation, which refuses content headers and
        # non-token names; its own MCP headers would get a second value; .NET sends CR or LF raw and refuses non-ASCII.
        remote = streamable("https://example.com/mcp")
        for headers in [{"Content-Type": "application/json"}, {"content-length": "1"}, {"Expires": "0"}, {"Allow": "GET"},
                        {"Accept": "text/plain"}, {"Mcp-Session-Id": "x"}, {"mcp-protocol-version": "2025-06-18"},
                        {"Last-Event-ID": "1"}, {"Mcp-Method": "x"}, {"Mcp-Param-Region": "x"}, {"X Api": "x"}, {"X-Api(1)": "x"},
                        {"X-T\u00e9st": "x"}, {"X-Api-Key": "a\r\nInjected: yes"}, {"X-Api-Key": "a\u0000b"},
                        {"X-Api-Key": "caf\u00e9"}]:
            with self.subTest(headers=headers), self.assertRaises(CatalogError):
                convert({"mcpServers": {"remote": {**remote, "headers": headers}}})
        allowed = {"Authorization": "Bearer a\tb", "X-Api-Key": "k!#$%&'*+-.^_`|~", "Host": "mcp.example.com"}
        entry = convert({"mcpServers": {"remote": {**remote, "headers": allowed}}})["Plugins"]["ToolAgent"]["McpServers"][0]
        self.assertEqual(entry["Headers"], allowed)
        # Environment names follow Windows rules, not HTTP ones.
        local = convert({"mcpServers": {"local": {"command": "server", "env": {"ProgramFiles(x86)": "x"}}}})["Plugins"]["ToolAgent"][
            "McpServers"][0]
        self.assertEqual(local["Environment"], {"ProgramFiles(x86)": "x"})

    def test_environment_entries_follow_windows_process_rules(self):
        # Windows keeps a process environment as NUL-separated name=value records: SETTING=EXTRA would arrive as SETTING
        # with the value EXTRA=value, and a NUL stops the process from starting.
        for env in [{"SETTING=EXTRA": "value"}, {"=C:": "C:\\"}, {"NAME\u0000X": "value"}, {"NAME": "a\u0000b"}]:
            with self.subTest(env=env), self.assertRaises(CatalogError):
                convert({"mcpServers": {"local": {"command": "server", "env": env}}})
        # A value may contain = and the characters arguments may not, as cmd.exe never reads it.
        entry = convert({"mcpServers": {"local": {"command": "server", "env": {"QUERY": "a=1&b=%2"}}}})["Plugins"]["ToolAgent"][
            "McpServers"][0]
        self.assertEqual(entry["Environment"], {"QUERY": "a=1&b=%2"})

    def test_accept_encoding_must_be_identity(self):
        # HTTPX decompresses gzip for mcpo, but the SDK's HttpClient does not, so a compressed reply would be unreadable.
        for value in ["gzip", "gzip, deflate", "br", "*", ""]:
            with self.subTest(value=value), self.assertRaises(CatalogError):
                convert({"mcpServers": {"remote": streamable("https://example.com/mcp", headers={"Accept-Encoding": value})}})
        for value in ["identity", "Identity"]:
            with self.subTest(value=value):
                entry = convert({"mcpServers": {"remote": streamable("https://example.com/mcp", headers={"accept-encoding": value})}})[
                    "Plugins"]["ToolAgent"]["McpServers"][0]
                self.assertEqual(entry["Headers"], {"accept-encoding": value})

    def test_duplicate_aliases_and_conflicting_filters_fail(self):
        with self.assertRaises(ValueError):
            convert({"mcpServers": {"one": {"command": "server"}, "two": {"command": "server"}}})
        with self.assertRaises(ValueError):
            convert({"mcpServers": {"one": {"command": "server", "include_tools": ["x"], "exclude_tools": ["y"]}}})

    def test_mcpo_disabled_tools_become_exclusions(self):
        for key in ["disabledTools", "disabled_tools", "exclude_tools"]:
            with self.subTest(key=key):
                entry = convert({"mcpServers": {"files": {"command": "server", key: ["write_file", "delete_file"]}}})[
                    "Plugins"]["ToolAgent"]["McpServers"][0]
                self.assertEqual(entry["ExcludeTools"], ["delete_file", "write_file"])
                self.assertEqual(entry["IncludeTools"], [])
        both = {"command": "server", "disabledTools": ["write_file"], "disabled_tools": ["write_file"]}
        self.assertEqual(convert({"mcpServers": {"files": both}})["Plugins"]["ToolAgent"]["McpServers"][0]["ExcludeTools"],
                         ["write_file"])
        # mcpo would use disabledTools and ignore the rest, so disagreeing lists must not be guessed.
        for source in [{"disabledTools": ["write_file"], "disabled_tools": []},
                       {"disabledTools": ["write_file"], "exclude_tools": ["delete_file"]},
                       {"disabled_tools": ["write_file"], "include_tools": ["read_file"]},
                       {"disabledTools": "write_file"}, {"disabled_tools": [None]}, {"disabledTools": None}]:
            with self.subTest(source=source), self.assertRaises(CatalogError):
                convert({"mcpServers": {"files": {"command": "server", **source}}})

    def test_http_duplicates_are_found_however_they_are_spelled(self):
        # .NET's Uri resolves each pair to one endpoint, so both names would offer the same tools.
        for first, second in [("https://EXAMPLE.org:443/mcp", "https://example.org/mcp"), ("https://example.org", "https://example.org/"),
                              ("http://localhost:80/mcp", "http://LOCALHOST/mcp"),
                              ("http://[0:0:0:0:0:0:0:1]:8000/mcp", "http://[::1]:8000/mcp")]:
            with self.subTest(first=first, second=second), self.assertRaises(CatalogError):
                convert({"mcpServers": {"one": streamable(first), "two": streamable(second)}})
        with self.assertRaises(CatalogError):
            convert({"mcpServers": {"one": streamable("https://example.org/mcp", headers={"Authorization": "Bearer a"}),
                                    "two": streamable("https://example.org/mcp", headers={"authorization": "Bearer a"})}})
        # Paths, ports, credential values and filters still describe distinct connections.
        for first, second in [(streamable("https://example.org/mcp"), streamable("https://example.org/MCP")),
                              (streamable("https://example.org/mcp"), streamable("https://example.org:8443/mcp")),
                              (streamable("https://example.org/mcp", headers={"Authorization": "Bearer a"}),
                               streamable("https://example.org/mcp", headers={"Authorization": "Bearer b"})),
                              (streamable("https://example.org/mcp"), streamable("https://example.org/mcp", disabledTools=["write"]))]:
            with self.subTest(first=first, second=second):
                catalog = convert({"mcpServers": {"one": first, "two": second}})["Plugins"]["ToolAgent"]["McpServers"]
                self.assertEqual(len(catalog), 2)

    def test_http_duplicates_compare_the_request_target_dotnet_sends(self):
        # Both HTTP clients escape these characters as UTF-8 and send no fragment. (Spellings they send differently are
        # refused outright.)
        for first, second in [("https://example.org/mcp", "https://example.org/mcp#alpha"),
                              ("https://example.org/caf\u00e9", "https://example.org/caf%C3%A9"),
                              ("https://example.org/a<b>", "https://example.org/a%3Cb%3E")]:
            with self.subTest(first=first, second=second), self.assertRaises(CatalogError):
                convert({"mcpServers": {"one": streamable(first), "two": streamable(second)}})
        for first, second in [("https://example.org/mcp", "https://example.org/mcp/"), ("https://example.org/a%2Fb", "https://example.org/a/b"),
                              ("https://example.org/mcp?a=1", "https://example.org/mcp?a=2"),
                              ("https://example.org/mcp", "https://example.org/mcp?a=1")]:
            with self.subTest(first=first, second=second):
                catalog = convert({"mcpServers": {"one": streamable(first), "two": streamable(second)}})["Plugins"]["ToolAgent"]["McpServers"]
                self.assertEqual(len(catalog), 2)
        # After a "%" that starts no escape, .NET stops decoding the rest of the URL in a way not worth modelling.
        for url in ["https://example.org/100%", "https://example.org/a%zz/%61", "https://example.org/mcp?q=%4"]:
            with self.subTest(url=url), self.assertRaises(CatalogError):
                convert({"mcpServers": {"one": streamable(url)}})

    def test_http_paths_mean_the_same_to_httpx_and_dotnet(self):
        # mcpo's HTTPX sends %2E escapes and backslashes as written and drops the trailing slash when it removes a final
        # "..", while .NET's Uri decodes %2E, removes dot segments and reads "\" as "/".
        for path in ["/a/%2E%2E/mcp", "/a/%2e/mcp", "/a/.%2E/mcp", "/a/../mcp", "/./mcp", "/a/b/..", "/a/.", "/x\\mcp"]:
            with self.subTest(path=path), self.assertRaises(CatalogError):
                convert({"mcpServers": {"remote": streamable("https://example.org" + path)}})
        # Dots inside a segment, and dot segments in the query, mean the same to both.
        for path in ["/.../mcp", "/..a/mcp", "/.well-known/mcp", "/mcp?next=../x"]:
            with self.subTest(path=path):
                entry = convert({"mcpServers": {"remote": streamable("https://example.org" + path)}})["Plugins"]["ToolAgent"][
                    "McpServers"][0]
                self.assertEqual(entry["Url"], "https://example.org" + path)

    def test_http_urls_are_sent_alike_by_httpx_and_dotnet(self):
        # HTTPX 0.28.1 sends these as written, while .NET escapes \ ^ | (and ` { } in a query), decodes escaped letters,
        # digits and - . _ ~, and upper-cases escaped UTF-8; a server that signs or routes on the raw target would notice.
        for target in ["/a|b", "/a^b", "/a`b", "/a{b}", "/mcp?scope=alpha|beta", "/mcp?q=a^b", "/mcp?q=a\\b", "/mcp?q=a`b",
                       "/mcp?q={a}", "/%6dcp", "/a%7Eb", "/a%2Eb/mcp", "/mcp?x=%6D", "/caf%c3%a9", "/a%2fb"]:
            with self.subTest(target=target), self.assertRaises(CatalogError):
                convert({"mcpServers": {"remote": streamable("https://example.org" + target)}})
        # Both send these the same way.
        for target in ["/caf\u00e9", "/caf%C3%A9", "/a%2Fb", "/a[b]", "/a<b>", "/a'b(c)*", "/mcp?a=1&b=[2]", "/mcp?"]:
            with self.subTest(target=target):
                entry = convert({"mcpServers": {"remote": streamable("https://example.org" + target)}})["Plugins"]["ToolAgent"][
                    "McpServers"][0]
                self.assertEqual(entry["Url"], "https://example.org" + target)

    def test_stdio_duplicates_ignore_environment_name_case(self):
        # Windows, where ToolGateway runs, reads environment names without regard to case.
        with self.assertRaises(CatalogError):
            convert({"mcpServers": {"one": {"command": "server", "env": {"DATA_ROOT": "x"}},
                                    "two": {"command": "server", "env": {"data_root": "x"}}}})
        # Names and values are emitted as written, and different values stay distinct connections.
        catalog = convert({"mcpServers": {"one": {"command": "server", "env": {"Data_Root": "x"}},
                                          "two": {"command": "server", "env": {"DATA_ROOT": "y"}}}})["Plugins"]["ToolAgent"]["McpServers"]
        self.assertEqual([entry["Environment"] for entry in catalog], [{"Data_Root": "x"}, {"DATA_ROOT": "y"}])

    def test_stdio_command_lines_survive_cmd_exe(self):
        # On Windows the SDK runs every command as cmd.exe /c, and mcpo runs .cmd shims such as npx.cmd through cmd.exe
        # without the SDK's escaping, so text cmd.exe would expand, split or re-quote is refused, not rewritten.
        for source in [{"command": "C:/Program Files/nodejs/npx.cmd"}, {"command": "C:/tools;x/server.exe"}, {"command": "server(1).exe"},
                       {"command": "a=b"}, {"command": "a,b"}, {"command": "%SERVER%"}, {"command": "server\tx"},
                       {"command": "server", "args": ["%PATH%"]}, {"command": "server", "args": ["50%"]},
                       {"command": "server", "args": ["!TOKEN!"]}, {"command": "server", "args": ['say "hi"']},
                       {"command": "server", "args": ["a&b"]}, {"command": "server", "args": ["a|b"]}, {"command": "server", "args": ["a<b"]},
                       {"command": "server", "args": ["a>b"]}, {"command": "server", "args": ["a^b"]},
                       {"command": "server", "args": ["line\nbreak"]}]:
            with self.subTest(source=source), self.assertRaises(CatalogError):
                convert({"mcpServers": {"local": source}})
        # These arguments reach the program unchanged through the SDK's cmd.exe launch (checked on Windows).
        args = ["-y", "@modelcontextprotocol/server-filesystem", "C:/allowed root", "", "tab\there", "(a),b;c=d", "C:\\dir\\",
                "caf\u00e9"]
        entry = convert({"mcpServers": {"files": {"command": "npx", "args": args}}})["Plugins"]["ToolAgent"]["McpServers"][0]
        self.assertEqual(entry["Arguments"], args)

    def test_stdio_cwd_must_be_a_drive_path(self):
        # mcpo resolved a relative cwd against the folder it started in; ToolGateway would resolve it against its own.
        # cmd.exe, which the SDK starts commands through, refuses a UNC folder and starts in C:\Windows instead.
        for absolute in ["C:\\work\\files", "d:/work", "C:\\"]:
            entry = convert({"mcpServers": {"files": {"command": "server", "cwd": absolute}}})["Plugins"]["ToolAgent"]["McpServers"][0]
            self.assertEqual(entry["WorkingDirectory"], absolute)
        for cwd in ["workspace", "./workspace", "..\\workspace", "~/workspace", "C:workspace", "\\workspace", "/work", "",
                    "\\\\fileserver\\workspace\\project", "//fileserver/workspace", "\\\\?\\C:\\work", "\\\\.\\C:\\work"]:
            with self.subTest(cwd=cwd), self.assertRaises(CatalogError):
                convert({"mcpServers": {"files": {"command": "server", "cwd": cwd}}})

    def test_null_cwd_and_headers_count_as_omitted(self):
        # mcpo's validator accepts both and treats them like missing keys.
        local = convert({"mcpServers": {"local": {"command": "server", "cwd": None}}})["Plugins"]["ToolAgent"]["McpServers"][0]
        self.assertNotIn("WorkingDirectory", local)
        remote = convert({"mcpServers": {"remote": streamable("https://example.com/mcp", headers=None)}})["Plugins"]["ToolAgent"][
            "McpServers"][0]
        self.assertEqual(remote["Headers"], {})
        # Other types are still rejected; mcpo fails on a null env itself.
        for source in [{"command": "server", "cwd": 5}, streamable("https://example.com/mcp", headers=[]),
                       {"command": "server", "env": None}]:
            with self.subTest(source=source), self.assertRaises(CatalogError):
                convert({"mcpServers": {"bad": source}})

    def test_stdio_duplicates_compare_windows_paths(self):
        # Windows resolves each pair to one folder or program, so both entries would start the same server.
        folder, alias, program = "C:\\Tools", "C:/TOOLS/", "C:\\Tools\\server.exe"
        for first, second in [({"command": "server", "cwd": folder}, {"command": "server", "cwd": alias}),
                              ({"command": program}, {"command": program.replace("\\", "/").upper()}),
                              ({"command": "server"}, {"command": "SERVER"})]:
            with self.subTest(first=first, second=second), self.assertRaises(CatalogError):
                convert({"mcpServers": {"one": first, "two": second}})
        # The emitted paths keep their spelling, and arguments stay case-sensitive.
        catalog = convert({"mcpServers": {"one": {"command": "server", "cwd": alias, "args": ["Read"]},
                                          "two": {"command": "server", "cwd": folder, "args": ["read"]}}})["Plugins"]["ToolAgent"]["McpServers"]
        self.assertEqual([(entry["WorkingDirectory"], entry["Arguments"]) for entry in catalog], [(alias, ["Read"]), (folder, ["read"])])

    def test_stdio_duplicates_ignore_pathext_extensions(self):
        # cmd.exe finds npx as npx.cmd and uvx as uvx.exe through PATHEXT, so each pair would start the same program.
        for first, second in [("npx", "npx.cmd"), ("uvx", "UVX.EXE"), ("C:\\Tools\\server", "c:/tools/server.com"), ("run", "run.bat")]:
            with self.subTest(first=first, second=second), self.assertRaises(CatalogError):
                convert({"mcpServers": {"one": {"command": first}, "two": {"command": second}}})
        # Other extensions and other names stay distinct, and each command keeps its spelling.
        catalog = convert({"mcpServers": {"one": {"command": "npx.cmd"}, "two": {"command": "npx.ps1"}, "three": {"command": "npm"}}})[
            "Plugins"]["ToolAgent"]["McpServers"]
        self.assertEqual([entry["Command"] for entry in catalog], ["npx.cmd", "npx.ps1", "npm"])

    def test_disabled_entries_do_not_start(self):
        self.assertEqual(convert({"mcpServers": {"inactive": {"disabled": True}}})["Plugins"]["ToolAgent"]["McpServers"], [])

    def test_disabled_flag_is_checked_before_names(self):
        # Like ToolAgentConfigValidator, disabled entries are left out unchecked and reserve no name.
        servers = {"old_server": {"disabled": True}, "old": {"disabled": True, "command": "old"}, "Old": {"command": "server"}}
        catalog = convert({"mcpServers": servers})["Plugins"]["ToolAgent"]["McpServers"]
        self.assertEqual([entry["Name"] for entry in catalog], ["Old"])
        on = convert({"mcpServers": {"on": {"command": "server", "disabled": False}}})["Plugins"]["ToolAgent"]["McpServers"]
        self.assertEqual([entry["Name"] for entry in on], ["on"])
        for flag in ["true", 1, None]:
            with self.subTest(flag=flag), self.assertRaises(CatalogError):
                convert({"mcpServers": {"maybe": {"command": "server", "disabled": flag}}})

    def test_malformed_or_ambiguous_input_fails(self):
        for source in [{"command": "x", "url": "https://example.com"}, {"command": "x", "args": "shell text"},
                       streamable("https://user:password@example.com/mcp"), {"env": {}}, streamable("file:///private")]:
            with self.subTest(source=source), self.assertRaises(ValueError):
                convert({"mcpServers": {"bad": source}})

    def test_output_cannot_overwrite_or_enter_a_checkout(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "private.json"
            write_private_output(target, {})
            with self.assertRaises(FileExistsError):
                write_private_output(target, {})
            (root / ".git").write_text("gitdir: fixture")
            with self.assertRaises(ValueError):
                write_private_output(root / "another.json", {})

    def test_cli_writes_catalog_without_printing_values(self):
        process, output = run_cli(json.dumps({"mcpServers": {"kanban": streamable("https://example.com/mcp",
            headers={"Authorization": "Bearer fixture-secret"}), "retired": {"disabled": True}}}))
        self.assertEqual(process.returncode, 0)
        self.assertIn("Converted 1 enabled MCP sources; left out 1 disabled.", process.stdout)
        self.assertNotIn("fixture-secret", process.stdout + process.stderr)
        entry = json.loads(output)["Plugins"]["ToolAgent"]["McpServers"][0]
        self.assertEqual(entry["Headers"], {"Authorization": "Bearer fixture-secret"})

    def test_cli_names_the_failed_rule_and_entry_but_no_values(self):
        process, output = run_cli(json.dumps({"mcpServers": {"time": {"command": "server"},
            "secret-name": streamable("file:///fixture-secret")}}))
        self.assertEqual(process.returncode, 2)
        self.assertIsNone(output)
        self.assertIn("mcpServers entry 2: Use an HTTP(S) URL", process.stderr)
        self.assertNotIn("fixture-secret", process.stdout + process.stderr)
        self.assertNotIn("secret-name", process.stdout + process.stderr)

    def test_cli_creates_no_file_for_text_utf8_cannot_carry(self):
        # json.load accepts an escaped unpaired surrogate, but the UTF-8 catalog cannot encode it.
        process, output = run_cli('{"mcpServers": {"files": {"command": "server", "env": {"TOKEN": "fixture-secret", '
                                  '"BROKEN": "\\ud800"}}}}')
        self.assertEqual(process.returncode, 2)
        self.assertIsNone(output)
        self.assertIn("not valid Unicode", process.stderr)
        self.assertNotIn("fixture-secret", process.stdout + process.stderr)

    def test_failed_write_removes_the_new_file(self):
        real_open = Path.open

        def open_then_fail(path, *args, **kwargs):
            handle = real_open(path, *args, **kwargs)
            handle.write = mock.Mock(side_effect=OSError("disk full"))
            return handle

        with tempfile.TemporaryDirectory() as directory:
            target = Path(directory) / "catalog.json"
            with mock.patch.object(Path, "open", open_then_fail), self.assertRaises(OSError):
                write_private_output(target, {"Plugins": {"ToolAgent": {"McpServers": []}}})
            self.assertFalse(target.exists())
            # Nothing is left behind, so the same path can be used again.
            write_private_output(target, {"Plugins": {"ToolAgent": {"McpServers": []}}})
            self.assertEqual(json.loads(target.read_text(encoding="utf-8")), {"Plugins": {"ToolAgent": {"McpServers": []}}})

    def test_cli_rejects_repeated_json_keys(self):
        # json.load keeps only the last occurrence, which would drop a server or a restriction unseen.
        for text in ['{"mcpServers": {"files": {"command": "a"}, "files": {"command": "b"}}}',
                     '{"mcpServers": {"files": {"command": "server", "disabledTools": ["write_file"], "disabledTools": []}}}']:
            with self.subTest(text=text):
                process, output = run_cli(text)
                self.assertEqual(process.returncode, 2)
                self.assertIsNone(output)
                self.assertIn("A JSON object repeats a key", process.stderr)

    def test_document_must_be_an_object_with_servers(self):
        for document in [[], {"mcpServers": []}, {}]:
            with self.subTest(document=document), self.assertRaises(CatalogError):
                convert(document)


if __name__ == "__main__":
    unittest.main()
