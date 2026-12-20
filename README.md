# ToolGateway

Modular local API gateway wrapping external tools behind a unified REST API with Blazor Server UI.

## Accounts and shared web access

The [account worker mode](docs/account-mode.md) connects to ZeroRouter's new account portal. Users register and manage both applications in one web interface, with a separate SQLite database and worker process per account. Only the designated owner can select other accounts. Use this mode for account-based web access; the legacy Blazor interface described below is for trusted local administration.

## Quick Start

```bash
cd src/ToolGateway.Host
dotnet run
```

Then open https://localhost:5001 in your browser.

## MCP access

This branch adds an optional Streamable HTTP MCP endpoint at `/mcp`. Set
`Mcp__ApiKey` to a random secret of at least 32 characters to enable it, and
send that value in an `Authorization: Bearer ...` header; whitespace around the
configured value is ignored. No MCP endpoint is mapped when the setting is
absent. An empty value (a JSON `null` included), or one shorter than 32
characters, with fewer than 8 different characters or with whitespace inside,
stops the host at startup with an error. The host reads the key only at startup,
so rotating it requires a restart. Use HTTPS for remote connections, bind
the host to loopback, and publish only `/mcp` through an authenticated reverse
proxy such as ZeroRouter.

The MCP endpoint exposes three read-only tools:

| Tool | Result |
| --- | --- |
| `gateway_status` | Service status, UTC time, registered plugin count |
| `gateway_plugins` | Plugin metadata, configured `enabled` flag and lifecycle status (`Disabled` when configuration disables the plugin) |
| `gateway_instructions` | Instructions for one registered plugin |

Registration does not mean a plugin is installed or enabled. These tools do not
execute plugin operations. Each additional operation needs an explicit MCP
adapter and its plugin's dependencies and configuration.

In legacy local mode, gateway authentication (`Auth`, section 10 of
[the app documentation](docs/APP_DOCUMENTATION.md)) protects the Blazor UI and administrative REST routes:
they need an API key or OAuth token, or a direct local caller while `Auth:TrustLoopbackForInternal` is on,
as shipped. Keep those routes local. `/mcp` is exempt from that check: its own key,
checked first, is its only credential, so an MCP client sends just the `Mcp__ApiKey`
bearer. That key is not a gateway credential and opens no other route. Account mode instead
requires its worker key on every route, `/mcp` included (a worker's MCP key is its worker key),
which gateway authentication accepts there as its only credential, and does not expose Blazor or
host administration.
Plugin `Enabled=false` skips initialization, routes and health checks, and a disabled
plugin's hosted daemon or container never starts, whatever its `DaemonAutoStart`,
`ContainerAutoStart`, or `AutoStart` flag says. The test runner reports a disabled
plugin's tests other than Unit tests as skipped.

For the Dell deployment, the host runs on `http://127.0.0.1:5234`; ZeroRouter
forwards authenticated `/mcp` requests and keeps the remaining host routes local.

## Local assistant integration

See [component ownership and deployment boundaries](docs/COMPONENT_OWNERSHIP.md)
for the remote agent request path and responsibilities shared with ZeroRouter,
Ollama, Open WebUI and KanbanFlow.

Reasoning workflow triggers, call budgets and evaluation gates: [Reasoning workflows](docs/REASONING_WORKFLOWS.md).

Job discovery defaults, intentional alternatives and result deduplication: [Job adapters](docs/JOB_ADAPTERS.md).

Pinned Dell candidate configuration, remote verification and activation gates: [Dell agent release](docs/DELL_AGENT_RELEASE.md).
