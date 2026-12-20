# One operational tool catalog

`Plugins:ToolAgent:McpServers` is the authoritative operational catalog. ToolAgent
discovers these sources, qualifies their names as `server__tool`, offers a bounded
selection to the model and executes the selected tools on the Dell. `/mcp`'s
three `gateway_*` status tools are a separate administrative discovery surface.

## Migrate the existing mcpo inventory

Use `scripts/import_mcpo_catalog.py` with the existing mcpo config and a **new
file in the protected configuration directory**. It preserves command arguments,
environment values, HTTP headers and tool filters without printing them: mcpo's
`disabledTools` (or `disabled_tools`) and `exclude_tools` become `ExcludeTools`,
and `include_tools` becomes `IncludeTools`. Output cannot be written inside a Git
checkout or over an existing file. The file is created only once the whole
catalog serializes, and a write that fails removes it again. The script does not
launch servers or change running services.

Sources with `"disabled": true` are left out unchecked, so their names do not
count as duplicates; the flag must be `true` or `false`. mcpo itself does not read
`disabled`, so the summary line reports how many sources were left out. As in
mcpo, a null `cwd` or `headers` counts as omitted.

The import stops, naming the entry's position and the rule but no values, rather
than write a catalog that means something else or that ToolAgent would reject:

- A URL must be `https`, or plain `http` to `localhost`, `127.x.x.x` or `[::1]`,
  with a port of 1-65535 and a plain ASCII host name (at most 63 characters per
  label and 253 in all; use the `xn--` form of an international name), a plain
  dotted-quad IPv4 address such as `127.0.0.1` (not `127.1` or hex) or an IPv6
  address, and no credentials, spaces, control characters or `%` outside an
  escape. ToolAgent rejects other URLs, and one invalid server stops the whole
  plugin.
- A URL path must not contain `.` or `..` segments, escaped or not, and neither
  the path nor the query may contain any of `` \ ^ | ` { } ``. Escapes must be
  upper case and must not stand for letters, digits or `- . _ ~`. mcpo's HTTPX
  and ToolAgent's .NET client would otherwise send a different request target.
- Header names must be HTTP tokens. Content headers such as `Content-Type`, and
  `Accept` and the `Mcp-*` and `Last-Event-ID` headers the MCP transport sets
  itself, cannot be configured; values must be visible ASCII, spaces or tabs.
  The transport could not send other headers and would fail to connect.
  `Accept-Encoding` may only be `identity`, as ToolAgent does not decompress.
- On Windows the MCP SDK starts every command through `cmd.exe /c`, and mcpo
  starts `.cmd` shims such as `npx.cmd` through it as well. A `command` must
  therefore not contain spaces or any of `" % ! & | < > ^ , ; = ( )`, and an
  argument must not contain control characters or any of `" % ! & | < > ^`.
  Put a program under `Program Files` on `PATH` and use its bare name, and pass
  such values through `env` instead of arguments.
- A `cwd` must be a drive path such as `C:\work`: mcpo resolved a relative one
  against the folder it started in, ToolGateway would use its own, and cmd.exe
  does not start in a UNC folder. A source without `cwd` starts in ToolGateway's
  working folder, so give it a `cwd` if its command or arguments use relative
  paths.
- Environment names must not contain `=` or NUL, and values must not contain
  NUL: Windows stores the environment as `name=value` records.
- `type` must match the connection: none or `stdio` with a `command`;
  `streamable-http` (or `streamable_http`, `streamablehttp`) or `http` with a
  `url`. SSE servers, `"type": "sse"` or a `url` without a type, which mcpo
  connects to over SSE, cannot be migrated: the catalog has no SSE-only mode and
  ToolAgent tries Streamable HTTP first. Use the server's Streamable HTTP
  endpoint.
- mcpo `oauth` settings and enabled `client_header_forwarding` cannot be
  migrated: ToolAgent sends only static `Headers`. Set up those credentials by hand.
- Exclusion lists must agree with each other and cannot be combined with
  `include_tools`.
- Header and environment names must be nonempty, unique ignoring case and free
  of `:`. ASP.NET configuration fails on names that differ only in case and reads
  `:` as a nested section.
- No JSON object may repeat a key, and no two enabled servers may share a name
  (ignoring case) or a connection. HTTP connections are compared by the request
  both clients send: scheme, host and header names ignoring case, default ports
  filled in, characters escaped the same way and no fragment. Stdio connections
  are compared as Windows reads them: environment names ignoring case, and the
  command and `cwd` ignoring case, separator style and trailing separators, with
  a command's `.com`, `.exe`, `.bat` or `.cmd` extension ignored (`npx` and
  `npx.cmd` are one program). URL paths, queries, arguments, values and tool
  filters keep connections distinct.

```powershell
python scripts/import_mcpo_catalog.py `
  "$env:USERPROFILE/LocalAI/mcpo-config.json" `
  "$env:USERPROFILE/LocalAI/remote-access-private/toolgateway-catalog-candidate.json"
```

Replace the entire `McpServers` array in the candidate's protected application
configuration with the converted array. Remove older environment/config array
entries so ASP.NET configuration-provider merging does not leave stale servers.
Maintain that array after migration; do not independently edit two inventories.

## Sources and permissions

| Source | Operations to offer | Configuration boundary |
| --- | --- | --- |
| `time` | Current time and timezone conversion | Reference time MCP process |
| `fetch` | Retrieve supplied public source URLs | Fetch MCP server's URL/network policy |
| `web-search` | Search, then retrieve actual result pages | Search backend credentials in protected environment/headers |
| `filesystem` | Read/search approved workspace files | Explicit allowed roots; use `IncludeTools` for read operations unless writes are needed |
| `memory` | Personal preferences | Explicit personal storage path; do not duplicate project decisions here |
| `kanban` | Project context and task retrieval | KanbanFlow API/MCP credentials and its project IDs |

Filters use each source's **unqualified** tool names. Query the real catalog to
check supported names rather than inventing an operation. Do not run two stdio
memory processes against the same file. Keep write, shell, submission and
installation operations out of a read-only profile.

Incoming `chat` credentials authorize the agent's configured capabilities;
`tools.invoke` authorizes direct `/v1/tools` listing/invocation. Backend credentials
are separate. These scopes are not a per-user filesystem sandbox: offer only
capabilities appropriate for every holder of that profile's chat key. Use
separate deployments/configurations when callers need different tool permissions.

## Open WebUI and mcpo

For server-side execution, point the OpenAI-compatible client at ToolGateway and
omit client `tools`. Sending client tool definitions selects passthrough mode,
where the client owns tool execution. Open WebUI can use the agent as an
OpenAI-compatible model without an mcpo bridge in that request path.

Keep mcpo only for browser workflows that still require its OpenAPI bridge while
migrating. It is not another harness and must not run a second model/tool loop
around the agent. Retire a bridge only after its browser workflow is verified.

## Verification

With a `tools.invoke` key, call `GET /v1/tools?refresh=true`; verify expected
sources, unique names and no degraded required source. Invoke a real read-only
tool with `POST /v1/tools/{name}/invoke` and its schema's arguments. Then submit
an agent request with `tool_trace: true` and confirm an actual operational tool
ran. A status-only response or a model's claim that it searched is insufficient.

Run `python scripts/test_import_mcpo_catalog.py` for import/permission-preservation
checks and the tool-agent registry/HTTP suites for runtime behavior.
