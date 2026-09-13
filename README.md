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
