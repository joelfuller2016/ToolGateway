# Self-Improver Overhaul Plan

**Date:** 2026-04-11
**Author:** Planning session with user
**Version:** v2 (addendum at Section 12 supersedes conflicting parts of v1 below after multi-agent gap analysis and ai-counsel deliberation)
**Scope:** Full overhaul of `ToolGateway.Plugins.SelfImprover` — backend + UI — to fix functional bugs, instrument execution at sub-function granularity, and give humans and AIs live visibility into what the Self-Improver is doing, what issues it finds, and how it's trying to fix them.

> **Read Section 12 first.** It locks in architectural decisions and corrects convention mismatches discovered after v1 was written. Sections 1–11 still describe the shape of the overhaul but the implementation details in the phases are superseded by v2 where conflicts exist.

---

## 1. Summary

The Self-Improver plugin is a .NET 10 Blazor Server + Minimal API plugin that wraps ZeroRouter (OpenAI-compatible) in a self-improvement loop: refine, reflect, evaluate, learn, recall, research, chat, evolve prompts, and an autonomous "auto-improve" cycle. The backend has 20+ REST endpoints and 9 service methods; the UI has 5 Blazor pages.

**The user's report** is that it "doesn't work or isn't visual enough." Deep discovery confirmed **all four categories** are true simultaneously:
1. **Functional bugs** — several pages have mismatched status strings, disabled features, and fragile JSON parsing that throws unhandled on weak free-tier models.
2. **No visibility** — every service method is blackbox fire-and-get-result; only the final `ProcessLog` row is written, discarding 3–20× sub-step detail per call.
3. **Sparse UI** — pages render static tables with no live updates and no way to see what the agent is currently thinking about.
4. **Orphan features** — `POST /api/self-improver/auto-improve` (the flagship autonomous loop) has **zero UI trigger** anywhere. `EvolvePrompt`, `Reflect`, `Research`, `Recall`, `Evaluate` endpoints similarly have no UI entry point.

The overhaul replaces the fire-and-get-result model with a **Run / RunStep / SignalR hub** architecture so that every sub-function is explicitly persisted, streamed live to the UI token-by-token, and exported in structured JSON for AI self-consumption. It also fixes the confirmed bugs, wires orphan features into new pages, and establishes the first test suite for the plugin (no tests exist today).

The overhaul is phased so the flagship autonomous loop can be triggered, watched live, and audited after-the-fact by both humans and other AI agents.

---

## 2. Target State

When the overhaul is complete:

1. **Every service operation is a `Run`** persisted to the DB with a stable `run_id`.
2. **Every sub-function inside an operation is a `RunStep`** persisted to the DB with input, output, model, duration, status, and optional parent step (tree structure).
3. **All 9 service operations emit live SignalR events** — `run_started`, `run_step_started`, `run_step_token` (token-by-token), `run_step_completed`, `run_completed`, `run_failed`, `run_cancelled`.
4. **A Live Run View page** (`/self-improver/runs/{id}`) shows the current run as a live-updating tree with streaming tokens, highlighted failures, and a cancel button.
5. **An Auto-Improve launcher page** (`/self-improver/auto-improve`) starts the flagship loop and redirects into the Live Run View.
6. **A Run History page** (`/self-improver/runs`) lists past runs with filters and deep links into replay.
7. **A Bugs page** (`/self-improver/bugs`) surfaces the Self-Improver's *own* failure modes: runs with failed steps, JSON parse errors, timeouts, empty responses, orphaned runs. This is the "meta-observability" requirement.
8. **Structured log export** — every run is exportable as `log.json` (for AI self-consumption) and `log.md` (for humans or less structured AI ingestion).
9. **All known bugs are fixed and have regression tests.**
10. **A test project exists** with xUnit unit tests, WebApplicationFactory integration tests, bUnit component tests, and Playwright E2E tests. Coverage is thorough across service methods, endpoints, and pages.
11. **Documentation is current** — CLAUDE.md for the plugin and the Runs subsystem, README updated with new architecture, migration notes for existing data.

---

## 3. Requirements (confirmed in interview)

### Functional
- Full overhaul of SelfImprover plugin backend + 5 Blazor pages.
- Review every function and every page; document findings.
- Self-Improver drives itself autonomously; picks models via ZeroRouter; must work even with weak models by breaking work into tiny sub-functions.
- Every sub-step visible in real time to the user.
- Every sub-step recorded in sufficient detail that another AI can read the log and understand what happened.

### Visibility (primary goal)
- **What** the SI is reviewing.
- **What** issues it found.
- **What** plan it has to fix them.
- **How** it's progressing through that plan.
- **Why** each step succeeded or failed.
- **Meta** — visibility of the SI's *own* bugs (failed runs, parse errors, silent failures).

### Technical
- Atomic unit = **sub-function level**. Each of the 9 top-level service methods decomposes into ~3–15 sub-steps (e.g., `find issue → describe issue → propose fix → verify fix`).
- Live stream mechanism = **SignalR token streaming** (Blazor Server has SignalR natively).
- Log format = **both JSON and rendered markdown**. JSON is the source of truth in DB; markdown is rendered for display and for AI consumption.
- Testing depth = **thorough** — unit, integration, bUnit component, Playwright E2E, reproducibility tests.

### Constraints
- No cost panel / latency ledger (explicitly out of scope).
- Cost / token / model-selection visibility is NOT a priority.
- Don't modify ZeroRouter itself.
- Don't modify other ToolGateway plugins.
- Don't rebuild the ToolGateway shared infrastructure (DbContext, PluginBase, DI conventions) — extend, don't rewrite.
- Keep existing data; all new tables must be additive with EF migrations.

### Explicitly out of scope
- ZeroRouter internal changes (providers, routing, crypto).
- Other plugins (AiCounsel, JobSpy, ResumeMatcher, etc.).
- Authentication / multi-tenancy on runs.
- OpenTelemetry exporter (JSON logs are enough for now).
- Cost dashboards.

---

## 4. Discovery Findings

### 4.1 Backend architecture summary
- **Plugin project:** `ToolGateway.Plugins.SelfImprover`, 11 C# files, ~2000 LOC.
- **Plugin entry point:** `SelfImproverPlugin : PluginBase<SelfImproverConfig>` with `RegisterRoutes` defining 20+ endpoints.
- **Core service:** `SelfImproverService` with 9 async methods.
- **Data interface:** `ISelfImproverDataService` with ~20 methods, implemented in `ToolGateway.Host.Services.SelfImproverDataService` using `IDbContextFactory<ToolGatewayDbContext>` for short-lived contexts.
- **DI:** `SelfImproverPlugin`, `SelfImproverService`, and `SelfImproverDataService` are all registered as **Singleton** in `Program.cs` lines 162–164.
- **AI backend:** ZeroRouter via single instance `HttpClient` on the service (OK for Singleton lifetime).
- **Entities on the DbContext:** `ProcessLogs`, `Reflections`, `Skills`, `PromptVersions`, `ImprovementPlans`, `ResearchResults`, `MemoryEntries` — 7 tables. **No Runs or RunSteps tables exist.**
- **Config cache:** `_runtimeSettings` is an instance-field `Dictionary<string,string>` refreshed every 30s from the DB. Not thread-safe — relies on the 30s TTL to make races cosmetic, but concurrent first-time loads can duplicate DB hits.

### 4.2 The 9 service methods
1. `RefineAsync` — generate → critique → improve loop, max 3 iterations, early-exit on score threshold. Calls `RecallAsync` internally with swallowed errors. Only `CritiqueOutputAsync` has a JSON fallback.
2. `ReflectAsync` — single JSON call; `JsonSerializer.Deserialize` throws on bad JSON.
3. `EvaluateAsync` — single JSON call; same throw pattern.
4. `LearnAsync` — extract skill (success path) or generate reflection (failure path) via JSON call; same throw pattern.
5. `RecallAsync` — pure DB reads + string concat, no AI call. Stable.
6. `ResearchAsync` — cache lookup → ZeroRouter call → persist. Relatively stable.
7. `ChatAsync` / `ChatStreamAsync` — simple passthrough; `ChatStreamAsync` already emits SSE from ZeroRouter.
8. `EvolvePromptAsync` — generates N variants, evaluates each against test cases (~15+ calls), ranks, persists. Same JSON fragility as Reflect/Evaluate.
9. `AutoImproveAsync` — **the flagship**. Per cycle: ANALYZE → REFLECT → PLAN → EXECUTE → VERIFY. ~15–20 sequential AI calls per cycle × N cycles. Single `ProcessLog` entry written at the very end. JSON fragility compounds — one bad response kills the cycle.

### 4.3 UI pages and their state
- **SelfImproverChat** (`/self-improver`) — chat with model picker and message list. Streaming checkbox is **explicitly disabled** with label "Streaming not yet supported in Blazor Server" (file: `SelfImproverChat.razor:49`). No live progress even on non-chat operations.
- **SelfImproverPlans** (`/self-improver/plans`) — list / create / update plans. **Status string inconsistency bug**: filter dropdown and count use `in_progress` (underscore); button onclick handlers write and check `in-progress` (hyphen). New plans default to `pending` but "Approve/Reject" UI branches check for `proposed`.
- **SelfImproverSkills** (`/self-improver/skills`) — list / create skills. Depends on `/api/self-improver/skills` GET which depends on data layer. Will be empty until Learn/AutoImprove actually succeed.
- **SelfImproverLogs** (`/self-improver/logs`) — tabular view of `ProcessLogs`. Will be sparse because each method writes only one row. Drill-down shows the truncated (500 char) summaries.
- **SelfImproverSettings** (`/self-improver/settings`) — writes key-value settings to DB. Low-priority; user said they use it once.

### 4.4 Critical bugs inventory (with file:line evidence)

| # | File | Line | Bug | User-visible symptom |
|---|---|---|---|---|
| B1 | `SelfImproverChat.razor` | 49 | Streaming checkbox `disabled` with comment "Streaming not yet supported in Blazor Server" | Chat feels dead; no live tokens even though backend supports SSE |
| B2 | `SelfImproverPlans.razor` | 37, 116 | Filter options use `"in_progress"` | Active filter hides plans that were "Started" |
| B3 | `SelfImproverPlans.razor` | 224, 228 | Button handlers use `"in-progress"` (hyphen) | Clicking Start writes a hyphen; plan disappears from Active filter |
| B4 | `SelfImproverPlans.razor` | 217 | Checks `is "proposed"` but CreatePlan default is `"pending"` | Approve/Reject buttons never appear for new plans |
| B5 | `SelfImproverService.cs` | ~197 (ReflectAsync) | `JsonSerializer.Deserialize<JsonElement>(raw)` with no try/catch | 422 unhandled throw on any weak model returning junk JSON |
| B6 | `SelfImproverService.cs` | ~246 (EvaluateAsync) | Same | Same |
| B7 | `SelfImproverService.cs` | ~299 (LearnAsync) | Same | Same — and Skills page stays empty as a consequence |
| B8 | `SelfImproverService.cs` | ~640 (EvolvePromptAsync) | Same | Evolve never completes successfully on free models |
| B9 | `SelfImproverService.cs` | ~798 (AutoImproveAsync) | Same | Entire auto-improve cycle dies on any one bad JSON |
| B10 | `SelfImproverService.cs` | ~109 (RefineAsync) | `catch { /* non-critical */ }` swallows recall errors | User can't tell recall happened or failed |
| B11 | `SelfImproverService.cs` | ~1121 (LogErrorAsync) | Data-layer failures swallowed as warnings | Logs page shows nothing when DB write fails |
| B12 | `SelfImproverService.cs` | ~1086 | `throw new InvalidOperationException("ZeroRouter returned an empty response")` | No retry on empty responses from flaky free models |
| B13 | `SelfImproverService.cs` | ~53–68 | `_runtimeSettings` cache not thread-safe | Duplicate DB hits under concurrent load; cosmetic only |
| B14 | `SelfImproverPlugin.cs` | — | `POST /api/self-improver/auto-improve` has no UI trigger | Flagship feature unreachable from the app |
| B15 | `SelfImproverService.cs` | all 9 methods | Single `ProcessLog` row per top-level call | Sub-step detail is thrown away — "black box" feel |
| B16 | `Program.cs` | 163 | `SelfImproverService` registered Singleton with mutable instance state but `_httpClient.Timeout` is set once | Config-change to `TimeoutSeconds` at runtime doesn't take effect without restart |

### 4.5 Gap inventory (what's missing entirely)
- **No Run concept** — no runs table, no run_id, no step hierarchy, no replay.
- **No progress stream** — no SignalR hub, no `IProgress<T>` injection, no event bus.
- **No AutoImprove UI trigger** — B14 above.
- **No Run history** — `ProcessLog` is tabular and lossy; you can see an operation happened but not reconstruct it.
- **No JSON log export** — only `/logs` DTOs, no `runs/{id}/log.json` tree for AI self-consumption.
- **No cancellation UI** — long-running ops (EvolvePrompt, AutoImprove) can't be cancelled from Blazor.
- **No bugs view** — the SI has no page for seeing its own failure modes.
- **Zero tests** — no unit, integration, bUnit, or E2E. No `ToolGateway.Plugins.SelfImprover.Tests/` project exists. No `*SelfImprover*` files under any `Tests/` directory.
- **No HealthCheck** — `IsZeroRouterAvailableAsync` exists but is not wired into the ToolGateway health check pipeline like other plugins (AiCounsel, FlareSolverr, etc.).

### 4.6 Testing framework used elsewhere
Other plugins (AiCounsel, FlareSolverr, JobSpy, OpenCli, etc.) have conventions:
- Each has a `Tests/` subdirectory co-located with the plugin source.
- Each has a `HealthChecks/` directory with `IHealthCheck` implementations.
- The pattern is consistent — follow it for SelfImprover.

---

## 5. Architecture Design

### 5.1 Run / RunStep data model
Two new entities added to `ToolGateway.Host.Data` and registered on `ToolGatewayDbContext`:

**`RunEntity`** — one row per top-level operation.
- `Id` (string, guid): globally unique run identifier.
- `Operation` (string): "refine" | "reflect" | "evaluate" | "learn" | "recall" | "research" | "chat" | "evolve-prompt" | "auto-improve".
- `Status` (string): "pending" | "running" | "completed" | "failed" | "cancelled".
- `StartedAt`, `CompletedAt` (DateTime / DateTime?).
- `InputJson` (string): serialized request payload.
- `OutputJson` (string?): serialized final response, if any.
- `ErrorJson` (string?): serialized error + stack trace.
- `AppName`, `TaskType` (string?): passthrough from request.
- `TotalTokens`, `TotalDurationMs` (int): rollups.
- `StepCount` (int): denormalized count for fast queries.

**`RunStepEntity`** — many rows per run, tree-structured.
- `Id` (string, guid).
- `RunId` (FK to RunEntity.Id).
- `ParentStepId` (string?): self-ref for nested steps.
- `Sequence` (int): ordinal within parent.
- `StepType` (string): "plan" | "ai_call" | "critique" | "generate" | "persist" | "fetch" | "analyze" | "reflect" | "verify" | "execute".
- `Name` (string): human-readable label, e.g. "critique iteration 2".
- `Status` (string): same enum as Run.
- `StartedAt`, `CompletedAt` (DateTime / DateTime?).
- `InputJson`, `OutputJson`, `ErrorJson` (string?).
- `Model` (string?): model used for this step, if any.
- `TokensIn`, `TokensOut`, `DurationMs` (int).
- `MetadataJson` (string?): freeform.

Indexes: `(RunId, Sequence)` for step listing, `(RunId, ParentStepId)` for tree traversal, `(Status, StartedAt DESC)` for "recent runs" queries, `(Operation, StartedAt DESC)` for filtering history.

### 5.2 `IRunContext` abstraction
Injected per-call into service methods. Responsibilities:
- Holds the current `RunId`.
- Exposes `BeginStepAsync(stepType, name, input) → IAsyncDisposable` — creates a `RunStep` row, emits SignalR `run_step_started` event, returns a disposable that marks the step completed (or failed on exception) on Dispose.
- Exposes `EmitTokenAsync(delta)` — emits SignalR `run_step_token` event during streaming AI calls. No DB writes on hot path.
- Exposes `SetStepOutputAsync(output)` — writes the output onto the current step before disposal.
- Carries a `CancellationToken` linked to both the HTTP request CT and a global "cancel run" token for the hub.
- Nested `using` blocks create nested steps via `ParentStepId`.

Implementation: `RunContext` class in the plugin project, instantiated per-run by a new `IRunStore` (see below).

### 5.3 `IRunStore` — persistence and read API
New interface/class in the plugin.
- `CreateRunAsync(operation, input, ct) → RunEntity` — writes a row, returns the entity.
- `GetRunAsync(id, ct) → RunDto` — for reads.
- `GetRunStepsAsync(runId, ct) → List<RunStepDto>` — tree or flat list.
- `GetRecentRunsAsync(filter, ct) → List<RunSummaryDto>` — for history page.
- `GetFailedRunsAsync(...) → List<RunSummaryDto>` — for bugs page.
- `CancelRunAsync(id, ct)` — sets cancellation flag that the hub watches.
- Data-layer writes go through `IDbContextFactory<ToolGatewayDbContext>` (same pattern as `SelfImproverDataService`).

### 5.4 SignalR hub
New hub `SelfImproverHub : Hub` mapped at `/hubs/self-improver`. Clients connect and subscribe to a run via `SubscribeToRunAsync(runId)`. Server-side, the run is published to a group named `"run:{runId}"`.

**Events pushed to clients:**
- `run_started(RunDto)` — run row created.
- `run_step_started(RunStepDto)` — step row created.
- `run_step_token(runId, stepId, delta)` — streaming token.
- `run_step_completed(RunStepDto)` — step row finalized.
- `run_completed(RunDto)` — run row finalized.
- `run_failed(runId, error)` — run row failed.
- `run_cancelled(runId)` — run row cancelled.

**Client-to-server methods:**
- `SubscribeToRunAsync(runId)` — join group.
- `UnsubscribeAsync(runId)` — leave group.
- `CancelRunAsync(runId)` — sets cancellation flag.

### 5.5 Streaming AI calls
A new helper `CallZeroRouterStreamAsync` in the service returns `IAsyncEnumerable<string>` by consuming ZeroRouter's SSE stream directly (ZeroRouter is OpenAI-compatible and supports `stream=true`). Each yielded token is passed to `ctx.EmitTokenAsync(delta)` to reach SignalR.

Existing non-streaming methods can stay as-is for JSON-mode calls (where response_format = json_object makes streaming impractical).

### 5.6 Endpoint pattern change
Currently endpoints do the work inline and return the result. The new pattern for long-running operations:
1. Endpoint validates input, creates a `Run` row via `IRunStore`, returns `{ run_id }` immediately with 202 Accepted.
2. A background `Task.Run` kicks off the service method with a `RunContext` scoped to the new run.
3. The client subscribes to the hub group `run:{runId}` and watches progress.
4. When done, the run row has its final output/error and the hub receives `run_completed` / `run_failed`.
5. For synchronous endpoints (chat, recall, small ones) — keep the inline pattern but still wrap in a Run for audit.

A fire-and-wait client can also call `GET /api/self-improver/runs/{id}` after a delay to get the final result without using the hub.

---

## 6. Phased Plan

Each phase is self-contained, has explicit test deliverables, and ends in a green build. Phases are ordered so the triage fixes are first (you can use the existing UI sooner) and the new infrastructure comes after.

### Phase 0 — Review Report (deliverable only, no code)
**Purpose:** Produce the human-readable review doc the user asked for.

**Create:**
- `ToolGateway/src/ToolGateway.Plugins.SelfImprover/docs/REVIEW-2026-04-11.md` — function-by-function inventory of all 9 service methods, all 5 pages, all 15+ bugs from section 4.4, all gaps from section 4.5. Includes mermaid sequence diagrams for the complex flows (`RefineAsync`, `AutoImproveAsync`).

**Acceptance:** User reads the doc and confirms the findings match their experience.

**Documentation:**
- Human docs: The review doc itself is the deliverable.
- CLAUDE.md: Not updated yet (no code changes).

---

### Phase 1 — Test Foundation
**Purpose:** Establish the test harness so every subsequent phase has a safety net.

**Create:**
- New project `ToolGateway.Plugins.SelfImprover.Tests` (xUnit) under `ToolGateway/src/ToolGateway.Plugins.SelfImprover/Tests/` — matches other plugin conventions.
  - Adds packages: `xunit`, `Microsoft.NET.Test.Sdk`, `FluentAssertions`, `Microsoft.AspNetCore.Mvc.Testing`, `Microsoft.EntityFrameworkCore.InMemory` (or SQLite in-memory), `Moq`.
- A `SelfImproverTestFixture` that boots a minimal `WebApplicationFactory<Program>` with an in-memory ToolGatewayDbContext and a mock HttpMessageHandler for ZeroRouter.
- Smoke tests — one per service method and one per page — that exercise the happy path against the test fixture.
- Optional at this phase: extend the existing Playwright test project (`tests/` inside `ToolGateway.Host`) with a skipped stub for each page route.

**Modify:**
- `ToolGateway.slnx` — add the new test project.

**Acceptance:**
- `dotnet test ToolGateway/ToolGateway.slnx` includes the new project and passes.
- All smoke tests green.
- Test execution time < 30s.

**Documentation:**
- CLAUDE.md: Create `ToolGateway/src/ToolGateway.Plugins.SelfImprover/Tests/CLAUDE.md` via `claudemd-writer` skill — describes the fixture pattern and naming conventions for the suite.
- Human docs: Add a `Running Tests` section to the plugin README.

---

### Phase 2 — Triage: Fix Known Bugs
**Purpose:** Make the current UX work as-designed before we add new UX.

**Fix B1 (Chat streaming disabled):**
- Modify `SelfImproverChat.razor`: remove the `disabled` attribute on the streaming checkbox; remove the "not yet supported" tooltip. Wire the streaming toggle to call `/api/self-improver/chat` with `Stream=true` and render tokens as they arrive via `IAsyncEnumerable` (interim — this will be rebuilt in Phase 6 for full SignalR coverage). Follow the existing SSE passthrough pattern that already exists in the endpoint.
- Test: bUnit component test asserting the streaming path renders incremental updates when given a fake SSE stream.

**Fix B2, B3, B4 (Plans status string inconsistency):**
- Create a `PlanStatuses` constants class in the plugin (`ToolGateway.Plugins.SelfImprover/Models/PlanStatuses.cs`). Values: `Pending`, `Proposed`, `Approved`, `Active`, `InProgress`, `Completed`, `Rejected`. Each is the canonical string used everywhere.
- Modify `SelfImproverPlans.razor` to use these constants instead of literal strings.
- Modify `CreatePlanAsync` / `UpdatePlanAsync` in the service to normalize status strings against this list.
- Add DB migration: if you want to keep existing data, normalize existing plans' status values via a one-shot SQL script run during app startup the first time.
- Test: integration test that creates a plan, starts it, verifies it stays visible under the "Active" filter.

**Fix B5–B9 (JSON fragility in Reflect/Evaluate/Learn/EvolvePrompt/AutoImprove):**
- Extract a `TryParseJsonOrFallbackAsync<T>` helper in `SelfImproverService` that wraps `JsonSerializer.Deserialize<JsonElement>(raw, ...)` in try/catch, logs the warning, and returns a fallback shape. Follow the pattern already in `CritiqueOutputAsync`.
- Apply the helper to every method that currently calls `JsonSerializer.Deserialize` directly on AI output.
- For AutoImprove specifically, each phase (ANALYZE / REFLECT / PLAN / EXECUTE / VERIFY) must degrade gracefully: if the analyze step returns unparseable JSON, the cycle should record the failure, optionally retry with a simpler prompt, and continue to the next cycle rather than throwing out of the whole loop.
- Test: unit test each method with a mock HttpHandler that returns junk text instead of JSON; assert the method returns a sentinel fallback instead of throwing.

**Fix B10 (RefineAsync silent recall):**
- Change the swallowed `catch` to log a warning AND persist the swallow to ProcessLogs so the user can see recall was attempted and failed.
- Test: integration test with a failing data layer; assert a log row exists with operation "recall-failed" or similar.

**Fix B11 (Data layer silent failures):**
- `LogErrorAsync` is the last line of defense and catching failures there is correct (avoid infinite recursion), but we can surface data-layer failures through an `IHealthCheck` that the existing ToolGateway health pipeline consumes.
- Create `SelfImproverDataHealthCheck` under `ToolGateway.Plugins.SelfImprover/HealthChecks/` — mirrors `AiCounselHealthCheck` pattern.
- Register in DI alongside other health checks.
- Test: integration test that breaks the DB connection and asserts `/health` reports the SI data layer as degraded.

**Fix B12 (Empty response throw):**
- Wrap `CallZeroRouterCoreAsync` in a Polly v8 resilience pipeline with retry (3 attempts, exponential backoff) for empty responses and transient HTTP failures. Follow `dotnet-skills:http-client-resilience` guidance.
- Retry budget must fit under `TimeoutSeconds` config.
- Test: unit test with a mock HttpHandler that returns empty on first 2 attempts then valid on the 3rd; assert the call succeeds.

**Fix B13 (Settings cache race):**
- Replace the instance-field cache with `SemaphoreSlim`-protected access, OR use `IMemoryCache` from `Microsoft.Extensions.Caching.Memory` which is already available.
- Test: concurrency test spawning 20 parallel calls to `GetSettingAsync`; assert only one DB round-trip occurs.

**Fix B16 (HttpClient.Timeout set once in ctor):**
- Move timeout into per-call `CancellationTokenSource.CreateLinkedTokenSource` with `config.TimeoutSeconds` so changes apply without restart.
- Test: integration test that saves a new timeout to DB and asserts the next call honors it.

**Acceptance:**
- All 16 bugs have a regression test that was red before the fix and green after.
- Manual QA: the 5 existing pages still work, chat streams live, plans can transition statuses, Reflect/Evaluate/Learn/Evolve succeed against a stubbed weak-model that returns junk.

**Documentation:**
- CLAUDE.md: Update `ToolGateway/src/ToolGateway.Plugins.SelfImprover/CLAUDE.md` (or create it) with the new patterns (`PlanStatuses` constants, `TryParseJsonOrFallbackAsync`, `PollyResilience` pipeline) via `claudemd-writer`.
- Human docs: Update `README.md` to remove the outdated "streaming not supported" mention.

---

### Phase 3 — Run / RunStep Data Model
**Purpose:** Introduce the core primitive so that subsequent phases have something to populate.

**Create:**
- `ToolGateway.Host/Data/RunEntity.cs` — schema from section 5.1.
- `ToolGateway.Host/Data/RunStepEntity.cs` — schema from section 5.1.
- `ToolGateway.Plugins.SelfImprover/Models/RunDto.cs`, `RunStepDto.cs`, `RunSummaryDto.cs`, `RunFilter.cs` records.
- `ToolGateway.Plugins.SelfImprover/IRunContext.cs` — interface from section 5.2.
- `ToolGateway.Plugins.SelfImprover/RunContext.cs` — default implementation that writes to DB and publishes to the hub (the hub is a forward reference; for now use a simple `IProgress<RunStepDto>` and wire SignalR in Phase 5).
- `ToolGateway.Plugins.SelfImprover/IRunStore.cs` — read/write API from section 5.3.
- `ToolGateway.Host/Services/RunStore.cs` — EF Core impl following the `SelfImproverDataService` pattern.

**Modify:**
- `ToolGateway.Host/Data/ToolGatewayDbContext.cs` — add `DbSet<RunEntity> Runs` and `DbSet<RunStepEntity> RunSteps`, with indexes from section 5.1.
- `Program.cs` — register `IRunStore` as Singleton.

**Generate:**
- EF Core migration `AddRunsAndRunSteps` via `dotnet ef migrations add` targeting `ToolGatewayDbContext`. Migration must be additive; no existing data touched.

**Acceptance:**
- Migration applies cleanly to a fresh DB and to a copy of the production DB.
- `IRunStore` CRUD round-trips correctly (new unit tests in the test project).
- `RunContext.BeginStepAsync` persists a step, and on Dispose updates the completed timestamp and status.

**Documentation:**
- CLAUDE.md: Update `ToolGateway.Host/Data/CLAUDE.md` (create if missing) to describe the two new entities.
- CLAUDE.md: Create `ToolGateway.Plugins.SelfImprover/Runs/CLAUDE.md` describing the Run/Step abstraction.
- Human docs: Add a "Runs and Steps" section to the plugin README.

---

### Phase 4 — Instrument the 9 Service Methods
**Purpose:** Make every sub-function of every service method explicit, persisted, and streamable.

**Modify `SelfImproverService.cs`** to decompose each method into sub-steps wrapped in `ctx.BeginStepAsync`. The decomposition per method:

- **RefineAsync** →
  1. `recall` (call RecallAsync under a child step, not swallowed)
  2. `generate` (initial output) — streaming
  3. `critique-1` (CritiqueOutputAsync)
  4. For each iteration 2..N: `improve-N` (streaming), `critique-N`
  5. `persist-log`
  6. `finalize` (pick best iteration)

- **ReflectAsync** →
  1. `prepare-prompt`
  2. `generate-reflection` (streaming)
  3. `parse-json` (with fallback)
  4. `persist-reflection`
  5. `persist-log`

- **EvaluateAsync** →
  1. `prepare-prompt`
  2. `score-output` (streaming if free-form, non-streaming for JSON mode)
  3. `parse-json`
  4. `persist-log`

- **LearnAsync** →
  1. `decide-path` (success vs failure)
  2. On success: `extract-skill`, `persist-skill`
  3. On failure: `generate-reflection` (if none provided), `persist-reflection`
  4. `persist-log`

- **RecallAsync** →
  1. `fetch-reflections`
  2. `fetch-skills`
  3. `fetch-active-prompt`
  4. `build-context`
  5. `persist-log`

- **ResearchAsync** →
  1. `cache-lookup`
  2. If miss: `generate-research` (streaming), `persist-research`
  3. `persist-log`

- **ChatAsync / ChatStreamAsync** →
  1. `prepare-messages`
  2. `chat-completion` (streaming when requested; token events flow through ctx)
  3. `persist-log`

- **EvolvePromptAsync** →
  1. `generate-variants`
  2. For each variant: `evaluate-variant-V` (containing per-case sub-steps `test-case-V-C`, `score-case-V-C`)
  3. `rank-candidates`
  4. `persist-prompt-version`
  5. `set-active` (if beats current)
  6. `persist-log`

- **AutoImproveAsync** →
  1. For each cycle:
     - `analyze-logs` (with parse fallback)
     - For each issue: `reflect-issue` (as a child step)
     - For each issue: `plan-issue`
     - `execute-top` (learn + memorize)
     - `verify-cycle` (with parse fallback)
  2. `summarize-run`

**Modify endpoints in `SelfImproverPlugin.RegisterRoutes`:**
- Each long-running endpoint now creates a `Run` via `IRunStore.CreateRunAsync`, kicks off the service method in a background task with the new `RunContext`, and immediately returns `{ run_id, status: "pending" }` with 202 Accepted.
- Keep a synchronous "wait for result" query parameter `?wait=true` for backward compat with existing API consumers — it polls the run until completion then returns the final body.
- Add new endpoints: `GET /api/self-improver/runs`, `GET /api/self-improver/runs/{id}`, `GET /api/self-improver/runs/{id}/steps`, `POST /api/self-improver/runs/{id}/cancel`.

**Acceptance:**
- Unit tests for each of the 9 methods confirming the exact sub-step sequence is emitted (using a test-double `IRunContext` that records calls).
- Integration test running `auto-improve` in memory against a stub ZeroRouter; asserts ~15–20 RunStep rows created with correct hierarchy and statuses.
- `ProcessLogs` still written at the top level for backward compat with the existing Logs page.

**Documentation:**
- CLAUDE.md: Update `ToolGateway.Plugins.SelfImprover/CLAUDE.md` with the sub-step naming scheme so future additions stay consistent.
- Human docs: Update plugin README to document the new endpoints (`/runs`, `/runs/{id}`, `/runs/{id}/cancel`).

---

### Phase 5 — SignalR Hub and Token Streaming
**Purpose:** Make everything live.

**Create:**
- `ToolGateway.Host/Hubs/SelfImproverHub.cs` — hub from section 5.4. Uses Groups for per-run subscription.
- `ToolGateway.Plugins.SelfImprover/SelfImproverEventPublisher.cs` — IHubContext wrapper that `RunContext` calls to push events. Abstracted so unit tests can swap it out.
- `CallZeroRouterStreamAsync` — new method on `SelfImproverService` returning `IAsyncEnumerable<string>` by parsing ZeroRouter's SSE output line-by-line.

**Modify:**
- `Program.cs` — register SignalR services (`AddSignalR()`), map the hub at `/hubs/self-improver` after `app.Build()`.
- `RunContext` — replace the `IProgress<T>` placeholder from Phase 3 with the real `SelfImproverEventPublisher`.
- Service methods that call AI — use `CallZeroRouterStreamAsync` wherever tokens can be streamed (Refine generate/improve, Research, Chat, AutoImprove analyze/reflect/verify). For JSON-mode calls that need response_format, keep the non-streaming path.

**Acceptance:**
- Integration test: Blazor Server test client subscribes to the hub, fires a Refine run, and asserts it receives at least `run_started`, ≥ 5 `run_step_started` events, multiple `run_step_token` events, and `run_completed`.
- Cancellation test: client calls `CancelRunAsync(id)`, service method honors the cancellation within 1s.
- No breaking change to existing endpoints for consumers that don't subscribe to the hub — they still get the final result on the response body.

**Documentation:**
- CLAUDE.md: Create `ToolGateway.Host/Hubs/CLAUDE.md` describing hub conventions and group naming.
- Human docs: README section "Subscribing to live runs" with example TypeScript client snippet (don't include .NET code — plan rule).

---

### Phase 6 — Live Run View Page
**Purpose:** Give humans the primary visibility deliverable.

**Create:**
- `ToolGateway.Host/Components/Pages/SelfImproverRunView.razor` at route `/self-improver/runs/{Id}`. Interactive Server. Subscribes to the hub for the given run_id, renders a live tree.
- `ToolGateway.Host/Components/Pages/Parts/RunStepNode.razor` — recursive component rendering a step with: icon by status, name, duration, model, expandable input/output, nested children. Token output area that appends during streaming.
- `ToolGateway.Host/Components/Pages/Parts/RunStatusBadge.razor` — reusable badge for statuses (pending / running / completed / failed / cancelled).

**Modify:**
- `SelfImproverChat.razor` — after submitting a chat, redirect to `/self-improver/runs/{newRunId}` OR render the RunStepNode component inline. (Recommended: render inline so chat feels integrated, not a context-switch.)
- `NavMenu.razor` — add "SI Runs" link pointing to `/self-improver/runs` (the history page comes in Phase 7).

**Acceptance:**
- Manual: start a run from Chat, watch the tree populate in real time, see tokens stream into the current step.
- bUnit: component test that feeds fake `run_step_started` / `run_step_token` / `run_step_completed` events and asserts the DOM updates.
- Playwright E2E: starts a refine run via the UI, waits for completion, asserts all expected step names appear.
- Cancel button aborts a running run within 2 seconds.
- Reconnection test: if the Blazor circuit disconnects and reconnects mid-run, the page catches up from DB + new hub events.

**Documentation:**
- CLAUDE.md: Create `ToolGateway.Host/Components/Pages/Parts/CLAUDE.md` describing the recursive step tree pattern.
- Human docs: Update README with a screenshot (later) + "Live Run View" section.

---

### Phase 7 — Auto-Improve Launcher + Run History
**Purpose:** Wire the flagship orphan feature + discoverability.

**Create:**
- `ToolGateway.Host/Components/Pages/SelfImproverAutoImprove.razor` at `/self-improver/auto-improve`. Form with `MaxCycles` and `FocusArea` inputs. On submit: POST `/api/self-improver/auto-improve`, get back `run_id`, navigate to `/self-improver/runs/{runId}` for the Live Run View.
- `ToolGateway.Host/Components/Pages/SelfImproverRuns.razor` at `/self-improver/runs`. Table of recent runs with filters (operation, status, date range, app name). Each row links to the Live Run View. Also supports "replay" — same Live Run View works for completed runs by reading from DB instead of hub.

**Modify:**
- `NavMenu.razor` — add "SI Auto-Improve" and "SI Runs" links under the existing Self-Improver section.
- `SelfImproverRunView.razor` — when the target run is already complete, load all steps from `IRunStore.GetRunStepsAsync` and render statically (still using the same tree component).

**Acceptance:**
- Playwright E2E: launches auto-improve with MaxCycles=1, waits for it to finish (with a stubbed ZeroRouter for test speed), asserts at least one ANALYZE → PLAN → EXECUTE → VERIFY sequence rendered.
- Playwright E2E: visits `/self-improver/runs`, filters by operation=auto-improve, clicks the newest row, sees the replay.

**Documentation:**
- CLAUDE.md: Update the plugin CLAUDE.md with the two new routes.
- Human docs: README "Auto-Improve" section explaining cycles and focus areas.

---

### Phase 8 — JSON / Markdown Log Export
**Purpose:** Make runs consumable by other AIs for meta-reflection.

**Create:**
- `GET /api/self-improver/runs/{id}/log.json` — returns the full run tree as structured JSON with a stable schema versioned via a `schema_version` top-level field. The schema is the source of truth; document it in `docs/RUN-LOG-SCHEMA.md`.
- `GET /api/self-improver/runs/{id}/log.md` — returns rendered markdown with sections per step, code fences for input/output, status icons. Readable by both humans and AIs.
- `RunLogRenderer` service in `ToolGateway.Plugins.SelfImprover/Services/RunLogRenderer.cs` — pure transformation, no DB.

**Modify:**
- `SelfImproverRunView.razor` — add "Export JSON" and "Export Markdown" buttons that download the current run's log.

**Acceptance:**
- Unit test: `RunLogRenderer` produces stable output for a fixed input (snapshot test via Verify.Xunit).
- Integration test: run a refine operation end-to-end, download log.json, parse it, assert the schema matches.
- Integration test: same for log.md, assert it contains every step name and no truncation.
- Round-trip test: start a fresh SelfImprover instance, feed it the exported log.json as a Recall input, verify it can reason about the past run.

**Documentation:**
- Human docs: Create `docs/RUN-LOG-SCHEMA.md` — the authoritative log schema.
- CLAUDE.md: Update the plugin CLAUDE.md with a "Self-Consumption" section describing how the SI can read its own logs.

---

### Phase 9 — Bugs Page (Meta-Observability)
**Purpose:** Surface the Self-Improver's *own* failure modes — the user's specific meta-visibility ask.

**Create:**
- `ToolGateway.Host/Components/Pages/SelfImproverBugs.razor` at `/self-improver/bugs`. Shows aggregated views:
  - **Failed runs** (last 50) — click through to Live Run View with the failing step highlighted.
  - **Stuck runs** — runs in `"running"` state for > 10 minutes (likely orphaned).
  - **JSON parse failures** — steps whose `ErrorJson` contains parse errors, grouped by method.
  - **Empty response failures** — steps that hit the empty-response retry path in Phase 2.
  - **Timeout failures** — steps that hit the CT timeout.
- `ToolGateway.Plugins.SelfImprover/Services/BugAggregator.cs` — pure queries against `IRunStore` producing the aggregated DTOs.

**Modify:**
- `NavMenu.razor` — add "SI Bugs" link.
- Tiny dashboard widget on the existing Home page showing "N stuck runs" / "N failed runs today" as a system-health indicator.

**Acceptance:**
- Deliberately break one method (e.g., simulate a ZeroRouter 500), run it, verify the failure shows up on the Bugs page within 5 seconds.
- Playwright E2E: the bugs page loads, filters work, click-through lands on the right run with the right step expanded.

**Documentation:**
- CLAUDE.md: Update plugin CLAUDE.md with the Bug taxonomy and how to extend the aggregator.
- Human docs: README section "Monitoring the Self-Improver's Own Health".

---

### Phase 10 — Documentation + Final Polish
**Purpose:** Ensure future work can continue without re-discovering what we learned.

**Create / Update:**
- `ToolGateway.Plugins.SelfImprover/CLAUDE.md` — full plugin agent-facing documentation via `claudemd-writer` skill. Covers: architecture, Run/Step abstraction, sub-step naming conventions, streaming patterns, JSON fallback pattern, health check pattern, test fixture.
- `ToolGateway.Plugins.SelfImprover/README.md` — overhaul all sections: architecture diagram, run concepts, endpoint list, new pages, live view usage, auto-improve usage, log export, bugs page.
- `ToolGateway/docs/MIGRATION-runs.md` — operators guide for applying the new migration to existing installs.
- `ToolGateway.slnx` — confirm all new projects are included.

**Acceptance:**
- Fresh developer clones, reads CLAUDE.md + README.md, runs `dotnet test`, starts the app, fires auto-improve, and understands what they're looking at within 15 minutes.

**Documentation:**
- This whole phase IS documentation.

---

## 7. Integration Plan

**How everything wires up after all phases:**

1. **DI (`Program.cs`):**
   - `AddSignalR()` — new
   - `IRunStore` → `RunStore` (Singleton) — new
   - Existing `SelfImproverService` / `SelfImproverPlugin` / `ISelfImproverDataService` — unchanged except `SelfImproverService` now takes `IRunStore` and `SelfImproverEventPublisher` as ctor deps
   - New health check registration for `SelfImproverDataHealthCheck`
2. **Route registration (`Program.cs` after `app.Build()`):**
   - `app.MapHub<SelfImproverHub>("/hubs/self-improver")` — new
   - Existing plugin route registration unchanged
3. **DbContext:** two new DbSets (`Runs`, `RunSteps`), indexed.
4. **NavMenu:** adds 4 new links under the Self-Improver section (SI Runs, SI Auto-Improve, SI Bugs — SI Chat / Plans / Skills / Logs / Settings stay).
5. **Service method call flow (new):**
   1. HTTP endpoint validates input.
   2. `IRunStore.CreateRunAsync(operation, input)` creates a Run row.
   3. Endpoint returns `{ run_id }` + 202 Accepted.
   4. Background task creates a `RunContext(runId, publisher, cancellationToken)` and calls the service method.
   5. Service method wraps each sub-operation in `await using ctx.BeginStepAsync(...)`.
   6. Each step: persists to DB, publishes SignalR event, optionally streams tokens.
   7. On completion/failure/cancel, the Run row is finalized and a terminal event is published.
6. **UI call flow (new):**
   1. User clicks "Start Refine" on a page.
   2. Page POSTs to endpoint, gets `run_id`.
   3. Page navigates to `/self-improver/runs/{run_id}` (or renders Live Run View inline).
   4. Page's `OnInitializedAsync` connects to the hub, subscribes to the run group, and reads any historical steps from `IRunStore` (for reconnection).
   5. SignalR events drive UI updates via `InvokeAsync(StateHasChanged)`.
   6. User can click "Cancel" → hub receives `CancelRunAsync(id)` → service method's CT fires.

**Nothing is orphaned.** Every new service, entity, page, endpoint, and hub has a concrete consumer.

---

## 8. Testing Strategy (Thorough)

Per phase, tests are explicit. The overall matrix:

| Layer | Tests | Framework | Phase added |
|---|---|---|---|
| Service methods (unit) | 1 happy + 3 edge per method × 9 methods = 36 tests | xUnit + Moq + FluentAssertions | Phase 1 smoke, 2 regression, 4 sub-step emission |
| Data layer (unit) | CRUD for Runs/RunSteps/existing | xUnit + EF InMemory or SQLite in-memory | Phase 3 |
| Endpoints (integration) | Each of the 20+ endpoints × (happy + validation error + ZeroRouter error + 503) | `WebApplicationFactory<Program>` + mock HttpMessageHandler | Phase 1 smoke, 2 regression, 4 run-creation, 5 hub events |
| Hub (integration) | Subscribe / event propagation / cancellation / reconnect | SignalR test client | Phase 5 |
| Blazor pages (component) | Each page renders correctly with happy / empty / error states; key interactions work | bUnit | Phase 2 for chat streaming, 6 for Run View, 7 for Auto-Improve + Runs, 9 for Bugs |
| End-to-end | Full user journey: start refine from chat → watch live → export log; start auto-improve → cycle completes → replay; cause a bug → see it on Bugs page | Playwright against the running host | Phase 2 smoke, 6/7/8/9 per-page |
| Snapshot (log rendering) | Run log JSON and markdown stable against fixtures | Verify.Xunit | Phase 8 |
| Reproducibility | Same input + same seed → same run tree | Custom xUnit | Phase 8 |
| Concurrency | Settings cache under parallel load; hub under multiple subscribers | xUnit with parallel test traits | Phase 2 (settings), 5 (hub) |
| Health checks | `IHealthCheck` returns correct status under healthy / degraded / unhealthy scenarios | xUnit | Phase 2 |

**Coverage target:** aim for 80%+ line coverage across the plugin, service, data layer, and new components. Measured via Coverlet (see `dotnet-skills:crap-analysis`).

---

## 9. Risks and Assumptions

### Risks
- **Free models are unreliable** — JSON fallback helps but some operations (Evaluate, Reflect) depend on structured output. Mitigation: each fallback path must produce a sensible default that the rest of the pipeline can consume without crashing.
- **Token streaming from free models may be flaky** — some providers chunk poorly. Mitigation: `CallZeroRouterStreamAsync` falls back to the non-streaming path if the stream errors mid-way, logs it as a step warning, and emits the full response as a single token event.
- **Blazor Server circuits disconnect** — mid-run the user's page could drop. Mitigation: runs are entirely server-side; reconnect reads the Run + Steps from DB and resumes hub subscription.
- **DB size growth** — each run adds many rows. Mitigation: add a retention setting (`RunRetentionDays`, default 30) and a background cleanup job (Phase 10 optional). Or document as a known follow-up.
- **Migration against existing data** — existing `ProcessLogs` / `Reflections` / `Skills` etc. are unchanged; the migration is strictly additive (new tables, new columns never mutating old).
- **Singleton `SelfImproverService` holds per-run state via `RunContext`** — but `RunContext` is per-call, not stored on the service. The service stays stateless with respect to runs. Confirm no static state bleeds between runs.

### Assumptions
- ZeroRouter supports `stream=true` on `/v1/chat/completions`. Verified by existing `ChatStreamAsync` implementation.
- `IDbContextFactory<ToolGatewayDbContext>` is registered and usable. Verified in `SelfImproverDataService` ctor.
- The ToolGateway host is the single process — no horizontal scaling (no need for Redis-backed SignalR backplane).
- The user is OK with EF migrations being run on app startup (standard ToolGateway pattern — confirm by checking Program.cs startup flow).
- No existing production run data to preserve — Runs and RunSteps are new concepts.

---

## 10. Phase Completeness Checklist

Cross-check against Section 2 "Target State":
- [x] Every operation is a Run → Phase 3 creates, Phase 4 writes, Phase 6–7 reads
- [x] Every sub-function is a RunStep → Phase 3 schema, Phase 4 instruments
- [x] Live SignalR events → Phase 5
- [x] Live Run View page → Phase 6
- [x] Auto-Improve launcher page → Phase 7
- [x] Run History page → Phase 7
- [x] Bugs page → Phase 9
- [x] JSON + markdown log export → Phase 8
- [x] All known bugs fixed + regression tested → Phase 2
- [x] Test project + thorough coverage → Phase 1 (foundation), then each phase adds its own
- [x] Documentation (CLAUDE.md + README) → each phase has a Documentation block, Phase 10 finalizes

Every item in the Target State has a corresponding phase and step. No orphaned requirements.

---

## 11. Open Questions

Items I'd like the user to confirm before implementation starts:

1. **Singleton vs Scoped service lifetime:** `SelfImproverService` is currently Singleton. With the new `RunContext` flowing per-call, that's fine. But should `RunStore` be Singleton (current plan) or Scoped? Singleton is simpler; Scoped would isolate per-request but adds DI overhead. **Recommendation: Singleton.**
2. **Retention policy for Runs:** default 30 days? 7? Never (let it grow)? **Recommendation: 30 days configurable via `RunRetentionDays`, background cleanup added in Phase 10.**
3. **Backward compat for API consumers:** the change from "synchronous endpoint returns result" to "endpoint returns run_id + 202" is a breaking change for any external consumer. Should we keep the old synchronous behavior behind `?wait=true` for compat? **Recommendation: yes, keep `?wait=true` for 1 release, then deprecate.**
4. **Schema evolution:** the plan treats the RunStep schema as stable. If future sub-steps need new fields, we should version via `metadata_json`. Confirm that's acceptable vs. adding typed columns later.
5. **Who owns the "bugs" definition on the Bugs page?** My plan hardcodes: failed runs, stuck runs, JSON parse failures, empty responses, timeouts. Is that the right starting set?

---

## 12. v2 Addendum — Locked Decisions After Gap Analysis + AI Counsel

**Context:** Between v1 and v2, four parallel `Explore` gap-analysis agents and one `ai-counsel` multi-model deliberation ran against the codebase. The agents surfaced ~70 additional findings and the ai-counsel round reversed its own Round-1 recommendation after examining the actual code. This section locks in the decisions that conflict with v1 and adds the newly discovered bugs to the triage list.

### 12.1 Architectural Decisions (LOCKED)

**Instrumentation pattern: Option A — IRunContext with `BeginStep` + optional `parentContext` (not Option D — Pipeline).**

- **Why**: `AutoImproveAsync` has nested loops (`for cycle { foreach issue in issues.Where(priority=="high") }`), conditional branching, per-iteration error recovery (`try/catch/continue`), and recursive calls into other service methods (`ReflectAsync`, `LearnAsync`). Forcing this into a linear pipeline adds accidental complexity greater than the signature overhead it avoids. The ai-counsel Round-1 vote for Option D at 0.92 confidence was reversed to Option A at 0.88 confidence in Round 2 after reading the code.
- **Shape**:
  - Every public service method gains `IRunContext? parentContext = null` as an optional parameter.
  - The method begins with `await using var run = await _runFactory.BeginRunAsync("operation-name", request, parentContext, ct);`.
  - Each sub-operation wraps in `await using var step = run.BeginStep("step-name", input);` where the `using` scope handles persistence + SignalR emission on Dispose.
  - Nested scopes create nested steps automatically via an internal step stack in `RunContext`.
  - Recursive calls (e.g., `AutoImproveAsync` calling `ReflectAsync`) pass the current `run` as `parentContext` so the step tree nests correctly.
  - Control flow (loops, conditionals, try-catch) stays native C#. No DSL, no pipeline builder, no AsyncLocal magic.
- **SOLID compliance**: `IRunContext` is the ONE abstraction the service depends on for instrumentation. `SelfImproverService` still does its domain work; `RunContext` handles persistence + SignalR; neither knows about the other's internals. DIP satisfied.
- **LLM followability**: Adding a new sub-step is one line (`await using var step = run.BeginStep("name", input);`). This is the minimum possible friction for a future LLM extending the code.

**Service lifetime: Everything Singleton.**
- `IRunContextFactory` (Singleton) — stateless factory that produces per-operation `RunContext` instances.
- `IRunContext` — per-operation instance, not registered in DI; created by factory, disposed at operation end. State flows through this object, not through services.
- `IRunStore` (Singleton) — reads/writes run + step rows via `IDbContextFactory<ToolGatewayDbContext>` following the existing `SelfImproverDataService` pattern.
- `ISelfImproverEventPublisher` (Singleton) — wraps `IHubContext<SelfImproverHub>`; abstracted so tests can swap it.
- Sub-services (see 12.3 below) — all Singleton.
- **No Scoped lifetimes anywhere.** This matches the project-wide convention (Agent 3 verified: all plugins register Singleton in Program.cs before `Build()`).

### 12.2 Convention Corrections (LOCKED — v1 was wrong in 4 places)

**Correction #1: No xUnit test project.** The project uses a **custom `IPluginTest<TPlugin>` framework**. Tests are sealed classes implementing the interface, auto-discovered by `TestDiscoveryService` via reflection, executed via `/api/tests` HTTP endpoint. No xUnit, no bUnit, no Moq, no `WebApplicationFactory`. Tests use **real dependencies** (actual HTTP, actual DB, actual processes) — no mocks, no fixtures. Test count benchmarks from other plugins: AiCounsel has 8, JobSpy has 10.

- **v1 Phase 1 superseded**: Instead of creating `ToolGateway.Plugins.SelfImprover.Tests` as an xUnit project, create a `Tests/` subdirectory inside the existing `ToolGateway.Plugins.SelfImprover/` project. Each test is a sealed class in that folder implementing `IPluginTest<SelfImproverPlugin>`. Properties: `TestName` (kebab-case), `Description`, `Category` (`Unit`/`Integration`/`Performance`), `PluginName = "self-improver"`. Method: `RunAsync(CancellationToken ct) → Task<TestResult>`. Returns `TestResult { Success, TestName, PluginName, Category, Message, Duration, Details? }`.
- **Test count target**: 30+ tests covering all 9 methods (happy + fail + edge per method), the Run/Step persistence layer, the hub event publisher, and one integration test per page. Thorough means "comparable-to-or-exceeds AiCounsel's 8" — scale target is 30+ for a plugin this large.
- **E2E**: Playwright is not used in the project. Manual HTTP integration tests running against the live app via `IPluginTest` are the E2E mechanism. Skip Playwright entirely.
- **bUnit**: not used in the project. Component tests are out. UI testing is manual + integration HTTP tests.

**Correction #2: No EF Core migrations.** The project uses **raw SQL `CREATE TABLE IF NOT EXISTS` in `Program.cs` startup seeding** (confirmed at `Program.cs` lines 210-308). Entities are still defined in `ToolGateway.Host/Data/` and registered on `ToolGatewayDbContext` via Fluent API in `OnModelCreating`, but schema creation is idempotent raw SQL, not `dotnet ef migrations add`.

- **v1 Phase 3 superseded**: Add `RunEntity` and `RunStepEntity` C# classes. Register on `ToolGatewayDbContext` via Fluent API. Configure indexes in `OnModelCreating`. Add raw SQL `CREATE TABLE IF NOT EXISTS` blocks in `Program.cs` at the existing seeding section. `CREATE INDEX IF NOT EXISTS` for each index. Runs on every startup, fully idempotent.

**Correction #3: No Polly resilience pipeline.** The project does not use Polly anywhere. Raw `try/catch` with explicit timeouts is the convention.

- **v1 Phase 2 B12 superseded**: Instead of adding a Polly pipeline, implement a small in-line retry loop inside `CallZeroRouterCoreAsync` — attempt up to 3 times with a simple exponential backoff (200ms, 400ms, 800ms), catching `HttpRequestException` and empty-response `InvalidOperationException`. No external dependency.

**Correction #4: `SelfImproverService` uses `new HttpClient()` — violates project's `IHttpClientFactory` convention.** Program.cs lines 80-85 register `IHttpClientFactory` with a named `"ToolGateway"` client. Plugins like `DaemonManager.cs:71` and `JobSpyDaemon.cs:72` also incorrectly use `new HttpClient()` — but for SelfImprover we fix it.

- **Addition to v1 Phase 2**: Modify `SelfImproverService` constructor to accept `IHttpClientFactory` and create the ZeroRouter client via `httpClientFactory.CreateClient("zerorouter")`. Register the named client in `Program.cs` with base address from `SelfImproverConfig.ZeroRouterUrl` and `TimeoutSeconds`. Same pattern for the new `CallZeroRouterStreamAsync`. This also fixes B16 (timeout not refreshable) because factory-created clients inherit timeout from the registration, and we can re-register lazily via Options-change notification.

### 12.3 SOLID Decomposition of `SelfImproverService` (LOCKED)

Agent 2 flagged the 1184-line monolith as a severe SRP violation. v1 did not plan decomposition. v2 adds it.

**Decompose into 8 sub-services + 1 facade + 1 ZeroRouter client abstraction:**

1. `IZeroRouterClient` / `ZeroRouterClient` — owns the HttpClient. Methods: `SendAsync(system, user, model, ct)`, `SendJsonAsync(system, user, model, ct)`, `SendStreamAsync(system, user, model, ct) → IAsyncEnumerable<string>`, `IsHealthyAsync(ct)`. One responsibility: talk to ZeroRouter. Includes the 3-attempt retry from 12.2 Correction #3.
2. `IRefineService` / `RefineService` — owns `RefineAsync`.
3. `IReflectService` / `ReflectService` — owns `ReflectAsync`.
4. `IEvaluateService` / `EvaluateService` — owns `EvaluateAsync`.
5. `ILearnService` / `LearnService` — owns `LearnAsync`.
6. `IRecallService` / `RecallService` — owns `RecallAsync`.
7. `IResearchService` / `ResearchService` — owns `ResearchAsync`.
8. `IChatService` / `ChatService` — owns `ChatAsync` + `ChatStreamAsync`.
9. `IEvolvePromptService` / `EvolvePromptService` — owns `EvolvePromptAsync`.
10. `IAutoImproveService` / `AutoImproveService` — owns `AutoImproveAsync`. Injects `IRefineService`, `IReflectService`, `ILearnService`, etc. as deps. The 8 services above are its collaborators; their recursive calls become `_reflectService.ReflectAsync(..., currentRun, ct)` with the parent context.
11. `SelfImproverService` (kept) — becomes a thin facade that delegates to the 9 services above. Existing `Plugin.cs` route registrations call the facade, so the external API surface is unchanged. Each facade method is a 2-line passthrough.

**Each service takes `IRunContext? parentContext = null` on every public method.** Each service gets its own `ILogger<T>`, its own DI dependencies, and is independently testable via `IPluginTest<>`.

**`ISelfImproverDataService` also decomposes** (Interface Segregation):
- `IProcessLogRepository`, `IReflectionRepository`, `ISkillRepository`, `IPromptVersionRepository`, `IPlanRepository`, `IResearchRepository`, `IMemoryRepository`, `ISettingsRepository`, `IStatsRepository` — 9 small repos. The existing `SelfImproverDataService` becomes a facade that implements all 9 interfaces for backward compat, or is deleted if nothing depends on it.
- **Actually, keep `ISelfImproverDataService` as a tagging interface** that inherits from all 9 repos. Existing code keeps working; new code depends on the narrow interface it needs.

### 12.4 Additional Bugs to Fix in Phase 2 Triage (LOCKED)

These 20 bugs were discovered by the gap-analysis agents and were NOT in v1's Phase 2 triage. They must be added:

| # | File:Line | Severity | Bug | Source |
|---|---|---|---|---|
| B17 | `SelfImproverDataService.cs:53-87` (GetLogsAsync) | MEDIUM | `taskType` parameter is accepted but **never used** in the query. Ghost filter. | Agent 2 B007 |
| B18 | `SelfImproverService.cs:128-132` (RefineAsync improve prompt) | HIGH | Prompt injection: `{request.Input}` and `{currentOutput}` embedded unescaped. Malicious input can override system instructions. | Agent 2 B001 |
| B19 | `SelfImproverService.cs:479-480` (ResearchAsync query prompt) | MEDIUM | Prompt injection: `{request.Query}` embedded unescaped. | Agent 2 B002 |
| B20 | `SelfImproverService.cs:632-634` (EvolvePromptAsync variant gen) | MEDIUM | Prompt injection: test case inputs embedded unescaped. | Agent 2 B003 |
| B21 | `SelfImproverDataService.cs:305-316` (SetActivePromptAsync) | MEDIUM | Race condition: queries siblings then deactivates without transaction. Concurrent request can leave multiple active or none active. | Agent 2 B005 |
| B22 | `SelfImproverDataService.cs:469-495` (SaveMemoryAsync) | MEDIUM | Upsert is not atomic — FirstOrDefaultAsync check followed by Add/Update without transaction. Concurrent writes can lose updates. | Agent 2 B006 |
| B23 | `PromptVersionEntity.cs:11` | LOW | `ParentId` self-FK has no constraint or navigation property. Orphan parent references possible. | Agent 2 B012 |
| B24 | `SelfImproverConfig.cs:79` | MEDIUM | `TimeoutSeconds` not validated — 0 gives 10-second timeout, negative gives garbage. | Agent 2 B025 |
| B25 | `SelfImproverConfig.cs:74` | MEDIUM | `ResearchCacheTTLHours` not validated. | Agent 2 B026 |
| B26 | `SelfImproverConfig.cs:44` | MEDIUM | `ScoreThreshold` (expected 0-100) not bounds-checked — > 100 breaks the refine loop. | Agent 2 B027 |
| B27 | `SelfImproverDataService.cs:388-389` (UpdatePlanAsync) | MEDIUM | Silently returns if plan not found — caller cannot tell update failed. | Agent 2 B031 |
| B28 | `SelfImproverDataService.cs:207-208` (IncrementSkillUsageAsync) | MEDIUM | Silently returns if skill not found. | Agent 2 B032 |
| B29 | `ToolGatewayDbContext.cs` (ProcessLogs indexes) | LOW | Missing composite index `(Operation, AppName)` for the dominant query pattern. | Agent 2 B035 |
| B30 | `SelfImproverInstructions.cs` | LOW | `/api/self-improver/auto-improve` endpoint is not documented in `GetApiInstructions()`. | Agent 2 B037 |
| B31 | `SelfImproverLogs.razor:246` | **CRITICAL** | Pagination total count is a heuristic guess (`offset + count + (full? pageSize : 0)`). Page numbers lie. | Agent 1 B1 |
| B32 | `SelfImproverSkills.razor:301-316, 379-410` | HIGH | `EditSkill()` and `DeleteSkillAsync()` methods exist but are never wired to UI. Dead code that promises functionality. | Agent 1 B2, H5 |
| B33 | All 5 pages | HIGH | No `CancellationToken` threading through HTTP calls; no `IAsyncDisposable`. If user navigates mid-request, the orphan task tries to update a disposed circuit and crashes it. | Agent 1 CS1, H7 |
| B34 | `SelfImproverPlans.razor` (stale state) | HIGH | `_expandedPlanId` survives filter changes; can stick UI in expanded state for a plan that no longer exists in the filtered list. | Agent 1 H3 |
| B35 | `SelfImproverSettings.razor:283-294` | HIGH | No URL validation — garbage input saved silently, then opaque "connection failed" error. | Agent 1 H4 |
| B36 | `SelfImproverChat.razor:207-210` | MEDIUM | Hardcoded `http://localhost:5256` fallback when settings load fails. Silently mis-targets ZeroRouter in non-default installs. | Agent 1 M7 |
| B37 | `SelfImproverService.cs:42` | MEDIUM | Uses `new HttpClient()` instead of `IHttpClientFactory` — violates project convention and blocks runtime timeout refresh. | Agent 4 |
| B38 | `SelfImproverLogs.razor:275-281` (ClearFilters) | MEDIUM | `_ = ResetAndLoadAsync()` fire-and-forget discard — exceptions silently swallowed. | Agent 1 H6 |

Bugs **rejected as false positives after verification**:
- Agent 1 H2 (XSS in Chat `@msg.Content`) — Blazor `@` auto-escapes strings by default. Only dangerous if `MarkupString` is used, which the code does not. Verified by reading the render logic.
- Agent 2 B021/B022/B023 — agent changed their own assessment within the same report. Skip.

### 12.5 Open Questions from v1 — RESOLVED

1. **Singleton vs Scoped:** Singleton for everything. Locked.
2. **Run retention:** 30 days default, configurable via `RunRetentionDays`. Cleanup via a new `RunCleanupDaemon : BackgroundService` following the existing daemon pattern (Agent 4: daemon pattern is project-standard). NOT an out-of-process cleanup; a simple `PeriodicTimer(1h).TickAsync` loop that runs raw SQL `DELETE FROM RunSteps WHERE CreatedAt < X; DELETE FROM Runs WHERE CreatedAt < X`.
3. **API backward compat:** Keep `?wait=true` query parameter on long-running endpoints for one release (polls the run status internally before returning). Deprecate after. Locked.
4. **Schema evolution:** `MetadataJson` column is the escape hatch for new fields. Locked.
5. **Bugs page taxonomy:** Start with failed runs, stuck runs (> 10 min running), JSON parse failures, empty responses, timeouts. Add `GetLogsAsync` ghost-filter detection (query runs where `taskType` was supplied but not applied) as a meta-check once B17 is fixed. Locked.

### 12.6 Phase Plan Adjustments (LOCKED v2 supersedes v1)

**Phase 0 — Review Report**: Unchanged from v1. Write `REVIEW-2026-04-11.md` using findings from this document as source material.

**Phase 1 — Test Foundation** (**REWRITTEN from v1**):
- Create `ToolGateway.Plugins.SelfImprover/Tests/` subdirectory (NOT a separate project).
- Add 3 smoke `IPluginTest<SelfImproverPlugin>` implementations (e.g., `HealthCheckTest`, `RunStoreSmokeTest`, `InstrumentationSmokeTest`) to verify the test auto-discovery pipeline finds them via `/api/tests`.
- Verify `TestDiscoveryService` picks up the new tests and they execute via the HTTP endpoint.
- No xUnit, no bUnit, no Playwright, no WebApplicationFactory, no Moq. Tests hit real DB (in-process), real ZeroRouter via a `FakeZeroRouterHandler` registered in Test-mode DI, real services.
- **Acceptance**: `curl http://localhost:5234/api/tests?plugin=self-improver` returns the 3 smoke tests passing.

**Phase 2 — Triage: Fix Known Bugs** (**EXPANDED from v1**):
- All 16 original bugs PLUS the 22 new bugs B17-B38 above = **38 regression tests to write**.
- Each test is an `IPluginTest<SelfImproverPlugin>` with a reproducing scenario.
- Fix `IHttpClientFactory` migration for `SelfImproverService` in this phase (B37).
- Fix config validation (B24-B26) via `IValidateOptions<SelfImproverConfig>`.
- Prompt injection mitigation (B18-B20): wrap user inputs in clear delimiters (e.g., `"<<USER INPUT>>\n{input}\n<<END USER INPUT>>"`) and instruct the system prompt to ignore instructions within those markers. Not perfect against determined adversaries but defense-in-depth.

**Phase 3 — Run / RunStep Data Model** (**REWRITTEN from v1**):
- Define `RunEntity` and `RunStepEntity` C# classes in `ToolGateway.Host/Data/`.
- Register on `ToolGatewayDbContext` via Fluent API in `OnModelCreating` (indexes, constraints).
- Add raw SQL `CREATE TABLE IF NOT EXISTS` blocks in `Program.cs` seeding section (NOT `dotnet ef migrations add`).
- Add `CREATE INDEX IF NOT EXISTS` for composite indexes: `(RunId, Sequence)`, `(Status, StartedAt)`, `(Operation, StartedAt DESC)`.
- Implement `IRunStore`, `RunStore`, `IRunContextFactory`, `RunContextFactory`, `IRunContext`, `RunContext`, `StepScope` following Option A pattern.
- Acceptance: `IPluginTest` verifies a round-trip create-run / create-step / read-run / read-step-tree.

**Phase 4 — Instrument via SOLID Decomposition + IRunContext** (**REWRITTEN from v1**):
- Decompose `SelfImproverService` into the 8 sub-services + facade per Section 12.3.
- Each sub-service takes `IRunContext? parentContext = null` on every public method.
- Wrap each sub-operation in `await using var step = run.BeginStep("name", input);`.
- For `AutoImproveAsync`, inject the other 8 sub-services; nested calls pass the current run as parent.
- Decompose `ISelfImproverDataService` into 9 narrow repository interfaces (keep the big interface as a tagging marker inheriting all 9 for backward compat).
- Acceptance: `IPluginTest` for each sub-service verifies the expected step names are emitted in order.

**Phase 5 — SignalR Hub + Token Streaming** (minor adjustments from v1):
- `AddSignalR()` in Program.cs; hub at `/hubs/self-improver`.
- `IZeroRouterClient.SendStreamAsync` uses `HttpCompletionOption.ResponseHeadersRead` + manual SSE line parsing (following the existing `ChatStreamAsync` pattern at `SelfImproverService.cs:577-600`).
- Each token delta flows through `run.EmitTokenAsync(delta)` into the current step's output field AND the hub.
- Background execution uses `Task.Run` initially; graduate to a `Channel<WorkItem>` queue + `BackgroundService` consumer in Phase 10 if needed (Agent 4 confirmed no existing in-process job queue).

**Phase 6 — Live Run View Page**: Unchanged except —
- No bUnit tests. Component testing is `IPluginTest<>` integration tests that hit the rendered page via `HttpClient.GetAsync` and grep the HTML for expected substrings. Crude but matches project conventions.
- Add `CancellationTokenSource` + `IAsyncDisposable` on the page (fixes B33).

**Phase 7 — AutoImprove Launcher + Run History**: Unchanged.

**Phase 8 — JSON/Markdown Log Export**: Unchanged.

**Phase 9 — Bugs Page (Meta-Observability)**: Unchanged, plus add a "ghost filters" panel (runs where a filter parameter was passed but silently ignored — currently just `GetLogsAsync`'s `taskType`, but designed to be extended).

**Phase 10 — Documentation + Final Polish**:
- Add `RunCleanupDaemon : BackgroundService` (follows `DaemonManager`/`JobSpyDaemon` pattern) — registered as Singleton + HostedService in Program.cs. Runs `DELETE FROM Runs WHERE CreatedAt < NOW() - RunRetentionDays` hourly.
- Migration guide for operators.
- Updated plugin README + CLAUDE.md + `RUN-LOG-SCHEMA.md`.

### 12.7 Key Files Referenced for Reuse Patterns

| Pattern | Reference file | Use for |
|---|---|---|
| Background daemon lifecycle | `ToolGateway/src/ToolGateway.Plugins.JobSpy/JobSpyDaemon.cs` | `RunCleanupDaemon` in Phase 10 |
| `IPluginTest<TPlugin>` shape | `ToolGateway/src/ToolGateway.Plugins.AiCounsel/Tests/ConfigValidTest.cs` | Every new test in Phase 1 and beyond |
| `IPluginHealthCheck<TPlugin>` shape | `ToolGateway/src/ToolGateway.Plugins.ResumeMatcherAI/HealthChecks/ZeroRouterConnectivityCheck.cs` | `SelfImproverHealthCheck` (currently missing entirely) |
| `IAsyncEnumerable<T>` streaming | `ToolGateway/src/ToolGateway.Host/Services/TestRunnerService.cs` | Token stream from ZeroRouter SSE |
| SSE passthrough HTTP streaming | `ToolGateway/src/ToolGateway.Plugins.SelfImprover/SelfImproverService.cs:577-600` | Extend for token capture into `RunContext` |
| Raw-SQL schema seeding | `ToolGateway/src/ToolGateway.Host/Program.cs:210-308` | `CREATE TABLE IF NOT EXISTS` for Runs/RunSteps in Phase 3 |
| DbContext Fluent API indexes | `ToolGateway/src/ToolGateway.Host/Data/ToolGatewayDbContext.cs` (OnModelCreating) | Register Run/RunStep entities |
| Health check registration | `ToolGateway/src/ToolGateway.Host/Program.cs:191-202` | Wire `SelfImproverHealthCheck` |
| HttpClientFactory named client | `ToolGateway/src/ToolGateway.Host/Program.cs:80-85` | `zerorouter` named client for SelfImproverService |
| NavMenu section header | `ToolGateway/src/ToolGateway.Host/Components/Layout/NavMenu.razor:71-73` | Extend Self-Improver section with new nav items |

### 12.8 What v2 Commits To (Summary)

1. **Architecture: Option A (IRunContext with BeginStep + parentContext)** — control flow stays native C#, nesting works via optional parent parameter, one place owns instrumentation.
2. **SOLID: 8 sub-services + facade + 9 narrow repositories** — monolith gone, each service has one reason to change.
3. **Test framework: custom `IPluginTest<>`** matching project convention — not xUnit.
4. **Migrations: raw SQL `CREATE TABLE IF NOT EXISTS` in Program.cs** — not `dotnet ef migrations`.
5. **Resilience: inline 3-attempt retry in `ZeroRouterClient`** — not Polly.
6. **HttpClient: `IHttpClientFactory` with named `"zerorouter"` client** — fixes long-standing convention violation.
7. **38 bugs fixed with regression tests in Phase 2** — including 22 new ones found by gap analysis.
8. **RunCleanupDaemon as `BackgroundService`** for retention — follows existing daemon pattern.
9. **No Polly, no bUnit, no Playwright, no Moq, no WebApplicationFactory, no OpenTelemetry, no Serilog** — none are used in the project and we're not introducing them.
10. **SignalR is new** — add `AddSignalR()` + `SelfImproverHub` in Phase 5; no existing hubs to integrate with.
