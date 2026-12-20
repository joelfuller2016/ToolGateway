# Reasoning workflows and budgets

ToolGateway owns server-side orchestration; ZeroRouter owns inference routing. An ordinary
request uses one selected workflow. Calling the agent from SelfImprover, enabling a WebUI
agent in front of the ToolGateway agent, or launching model debate automatically would add
another loop. These combinations are not the recommended configuration.

| Workflow | Purpose and explicit trigger | Default completion budget |
| --- | --- | --- |
| ToolAgent `/v1/chat/completions` | A user task requiring selected tools; omit client `tools` to let the server execute them | 6 calls, including a reserved final answer; at most 5 tool rounds |
| SelfImprover `/refine` | User requests revision against supplied quality criteria | 2 calls per iteration; default 3 iterations, bounded by the shared 8-call budget |
| `/reflect` | Record lessons from a completed task and its observed failure | One explicit reflection, not an automatic retry of the original task |
| `/evaluate` | Evaluate supplied output; external tests remain the authority for correctness | One explicit evaluation |
| `/research` | Generate a summary, or explicitly retrieve supplied URLs in `sourced` mode | One summary call; see [source provenance](SOURCED_RESEARCH.md) |
| `/evolve-prompt`, `/auto-improve` | Operator-triggered maintenance using recorded tasks and tests | Shared 8-call budget across nested operations; exhaustion returns an error, so earlier saved records may remain |
| AI Counsel `/deliberate` | User explicitly requests multiple model perspectives | Explicit participants required; max 3 rounds and 4 participants by default, 120 seconds for the whole subprocess |

`Plugins:ToolAgent:Agent:MaxModelCalls` includes all chat completions, not embedding calls.
`RequestTimeoutSeconds` (default 600, maximum 1800) covers catalog selection, tool calls
and completions together. `InferenceTimeoutSeconds` separately bounds each completion.
At most `min(MaxToolRounds, MaxModelCalls - 1)` tool rounds can run. With `MaxModelCalls` 1
no tool round can run: the request gets one completion of its own messages, without the
tool catalog, tool selection or the tool prompt. JSON deadlines return
504 with `request_timeout`; SSE deadlines send an error followed by `[DONE]`.
Client cancellation is passed to tools and inference. Client-managed passthrough requests
do not run this agent loop; their upstream timeout and client cancellation still apply.

SelfImprover uses `MaxModelCalls` (default 8, maximum 32), `RequestTimeoutSeconds`
(default 600) and per-completion `TimeoutSeconds`. Each top-level non-streaming workflow
gets an independent budget; nested reflection/refinement shares that budget. An explicit
refinement iteration count exceeding the remaining budget is rejected before inference.
Default refinement counts are capped to fit. Prompt evolution likewise asks only for the
variants (at most 3) the budget can score: one call writes them, then every candidate, the
current prompt included, takes two calls per test case. The default 8 calls allow two
variants for one test case; a run that cannot score one variant is rejected before
inference. Budget exhaustion returns 422; deadline expiration returns 504. A completion
that outlasts `TimeoutSeconds` while the deadline still has time is an upstream failure,
like an unreachable ZeroRouter: the endpoint returns 503, and optional steps such as
auto-improve's reflections continue past it. The raw `/chat` SSE passthrough is one
inference request and is not a multi-step reasoning workflow.

Configure ToolAgent `InferenceBaseUrl` and SelfImprover `ZeroRouterUrl` to the **same direct
ZeroRouter listener**, with the former including `/v1`. Supply their outbound client keys
through protected configuration (`InferenceApiKey` / `ZeroRouterApiKey`), not source files
or browser fields. Use actual advertised model IDs, not an assumed `auto` route. Do not
point SelfImprover at ToolAgent's own `/v1` endpoint.

AI Counsel is an external Python backend: its internal inference/retry count cannot be
enforced by this wrapper. Round and participant limits (hard ceilings 5 and 4) plus an
owned-process deadline of at most 600 seconds bound the wrapper. Client cancellation
terminates that request's process tree. Keep it disabled until its selected adapters,
model routes and internal retry limits have been independently verified. Its ZeroRouter
health URL alone does not configure the Python backend's inference providers.

## Evaluation before enabling extra loops

Keep SelfImprover and AI Counsel opt-in. Their live tests, which call ZeroRouter or the
Python backend, pass as skipped while the plugin is disabled. No quality or speed improvement
is asserted by the deterministic budget tests. Before changing this default, compare at least ten real
tasks, including a calculation with a known answer, code with runnable checks, a sourced
question checked against its retrieved document, and representative project work.

Run the same model, context, prompt and task input once through the normal agent and once
through the candidate workflow. Record first-load and warm runs separately; record active
queueing, total latency, completion count, token usage when available, and tool failures.
Assess correctness against tests/calculations/sources, not the model's own critique score.
Retain raw results privately and summarize pass counts and median/worst latency. Repeat
failed cases to distinguish nondeterminism from a reproducible defect. Enable an extra
loop only for the task category showing a measured benefit within an agreed latency
budget. On the Dell, allow ten minutes for cold model loading during this comparison.

This PR validates bounded execution with controlled inference. Real-model quality and
latency evaluation remains a release gate; it does not enable additional workflows.
