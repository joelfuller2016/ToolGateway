# ToolGateway

Modular local API gateway wrapping external tools behind a unified REST API with Blazor Server UI.

## Quick Start

```bash
cd src/ToolGateway.Host
dotnet run
```

Then open https://localhost:5001 in your browser.

## Local assistant integration

See [component ownership and deployment boundaries](docs/COMPONENT_OWNERSHIP.md)
for the remote agent request path and responsibilities shared with ZeroRouter,
Ollama, Open WebUI and KanbanFlow.

## MCP access

This branch adds an optional Streamable HTTP MCP endpoint at `/mcp`. Set
`Mcp__ApiKey` to a long random secret to enable it, and send that value in an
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

The existing Blazor UI and administrative REST routes have no inbound login.
Keep those routes local. `Mcp__ApiKey` protects only the MCP endpoint.
Plugin `Enabled=false` skips initialization, but plugins with independent
hosted daemons or containers also require their `DaemonAutoStart`,
`ContainerAutoStart`, or `AutoStart` flags to be disabled when staging an idle host.

For the Dell deployment, the host runs on `http://127.0.0.1:5234`; ZeroRouter
forwards authenticated `/mcp` requests and keeps the remaining host routes local.
