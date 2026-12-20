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
checkout or over an existing file. The script does not launch servers or change
running services.

Sources with `"disabled": true` are left out unchecked, so their names do not
count as duplicates; the flag must be `true` or `false`. mcpo itself does not read
`disabled`, so the summary line reports how many sources were left out.

The import stops, naming the entry's position and the rule but no values, rather
than write a catalog that means something else or that ToolAgent would reject:

- A URL must be `https`, or plain `http` to `localhost`, `127.x.x.x` or `[::1]`,
  with a port of 1-65535 and a plain ASCII host name or IP address (use the `xn--`
  form of an international name), and no credentials, spaces or control
  characters. ToolAgent rejects other URLs, and one invalid server stops the
  whole plugin.
- `type` must match the connection: none or `stdio` with a `command`; none, `sse`,
  `streamable-http` (or `streamable_http`, `streamablehttp`) or `http` with a `url`.
- mcpo `oauth` settings and enabled `client_header_forwarding` cannot be
  migrated: ToolAgent sends only static `Headers`. Set up those credentials by hand.
- Exclusion lists must agree with each other and cannot be combined with
  `include_tools`.
- Header and environment names must be nonempty, unique ignoring case and free
  of `:`. ASP.NET configuration fails on names that differ only in case and reads
  `:` as a nested section.
- No JSON object may repeat a key, and no two enabled servers may share a name
  (ignoring case) or a connection. Connections are compared with scheme, host and
  header names ignoring case and default ports filled in; paths, header values
  and tool filters keep them distinct.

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
