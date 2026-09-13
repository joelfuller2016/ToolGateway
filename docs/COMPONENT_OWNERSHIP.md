# Local assistant component ownership

Decision for review issue #100, dated 2026-09-13.

## Request path

A remote OpenAI-compatible client submits a task to ToolGateway's authenticated
`/v1/chat/completions`. ToolGateway selects tools and runs the model/tool loop on
the Dell. Its inference client calls ZeroRouter's private `/v1` endpoint;
ZeroRouter selects the inference provider, including private Ollama. A client
does not need to stay open in a browser to execute tools.

The ToolGateway agent is implemented by PR #99, on the registry in #98 and
authentication in #97. These are the implementation to integrate. Additional
refinement or model debate requires an explicit request and a bounded budget.

| Capability | Authoritative component | Boundary |
| --- | --- | --- |
| Model execution and model storage | Ollama | Private `127.0.0.1:11434`; never expose raw Ollama for remote access |
| Provider selection, fallback and inference credentials | ZeroRouter | Private Dell listener `127.0.0.1:3000`; public inference uses the existing authenticated edge |
| Agent execution, tool selection and request budgets | ToolGateway ToolAgent | Authenticated `/v1/chat/completions`; all tool execution occurs on the server |
| Tool catalog and tool permissions | ToolGateway ToolRegistry | One named source per MCP server, filtered operational tools, explicit credentials |
| Browser chat and user sessions | Open WebUI | Existing login at the HTTPS site; API clients may call the agent independently |
| Project tasks, decisions and project knowledge | KanbanFlow | Its project API/MCP is authoritative; other stores hold references, not competing project records |
| User preferences | A separately scoped personal memory MCP server | No automatic copying of project decisions into personal memory |
| Reusable prompts, evaluations and learned skills | SelfImprover | Explicit opt-in workflows; reference authoritative project records when needed |
| OpenAPI bridge for browser clients | mcpo, when required by Open WebUI | A compatibility adapter, not a second agent or an independent tool catalog |

Mockup-Creator and WinAI are unused and have no role in this architecture.

## Source and deployment ownership

The GitHub repository's reviewed `master` is the eventual source of truth. Feature
branches are integration candidates until merged; a running working directory
does not become authoritative merely because it contains the deployed behavior.

| Component | Development/integration source | Existing Dell deployment/source |
| --- | --- | --- |
| ZeroRouter | `src/ZeroRouter` and isolated `source/worktrees/review-20260913-ZeroRouter` | `source/repos/ZeroRouter`, supervised by `LocalAI/start-routing-service.ps1` |
| ToolGateway | `src/ToolGateway` and isolated `source/worktrees/review-20260913-ToolGateway` | Published binaries in `LocalAI/routing/toolgateway`; runtime source in `source/repos/ToolGateway` |
| KanbanFlow | `joelfuller2016/KanbanFlow-v2`; isolated review checkout/worktree | `C:/ProgramData/LocalAI/KanbanFlow/releases/<commit>` with a separate data directory |

Relative machine paths above are under the Windows user's profile. The
`source/worktrees/*-account-databases` directories intentionally share their
respective source repository's Git history. Preserve them and their active work.
Published output, independent clones and linked worktrees have different roles;
do not delete any of them based on matching file names.

ZeroRouter runtime changes are preserved in `b070318`; ToolGateway runtime MCP
changes are preserved in `b49a7c9`. Integrate these with the existing feature PRs,
test the combined result, then prepare a release from an explicit full commit
SHA. Keep configuration, credentials and databases outside release artifacts.

## Deployment boundary

This decision does not change the live Tailscale routing. The currently verified
public inference URL is `https://joels-dell7720.tail85d2f2.ts.net:8443/v1`; it
must not be described as the deployed ToolGateway agent until an authenticated
model/tool/model request has been verified through the intended agent edge.

The running services keep their existing private listeners, authentication,
Open WebUI access and startup supervisors. A release needs an isolated build,
authentication and MCP/REST checks, a recorded prior revision, protected data
backups and a rollback procedure before a scheduled cutover. Never restart
Ollama or interrupt an active generation just to verify a PR.

Remote acceptance must record the public URL, full deployed SHA, selected model,
actual tool name and successful final response. Unauthorized requests must fail.
Allow model-load delays (up to ten minutes for the known Dell configuration);
an HTTP timeout alone does not establish a failed model or GPU.
