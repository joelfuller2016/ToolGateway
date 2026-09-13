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
`Mcp__ApiKey` to a random secret of at least 32 non-whitespace characters to enable it, and send that value in an
`Authorization: Bearer ...` header. No MCP endpoint is mapped when the key is
unset. Use HTTPS for remote connections, bind the host to loopback, and publish
only `/mcp` through an authenticated reverse proxy such as ZeroRouter.

The MCP endpoint exposes three read-only tools:

| Tool | Result |
| --- | --- |
| `gateway_status` | Service status, UTC time, registered plugin count |
| `gateway_plugins` | Plugin metadata and actual lifecycle status |
| `gateway_instructions` | Instructions for one registered plugin |

Registration does not mean a plugin is installed or enabled. These tools do not
execute plugin operations. Each additional operation needs an explicit MCP
adapter and its plugin's dependencies and configuration.

In legacy local mode, the Blazor UI and administrative REST routes have no inbound login.
Keep those routes local; `Mcp__ApiKey` protects only MCP in that mode. Account mode instead
requires its worker key on every route and does not expose Blazor or host administration.
Plugin `Enabled=false` skips initialization, but plugins with independent
hosted daemons or containers also require their `DaemonAutoStart`,
`ContainerAutoStart`, or `AutoStart` flags to be disabled when staging an idle host.

For the Dell deployment, the host runs on `http://127.0.0.1:5234`; ZeroRouter
forwards authenticated `/mcp` requests and keeps the remaining host routes local.
