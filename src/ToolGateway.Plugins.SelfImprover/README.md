# Self-Improver AI -- ToolGateway Plugin

A self-improving AI system that runs as a ToolGateway plugin. Uses ZeroRouter (178+ free AI models) as its brain. Provides self-refinement loops, failure reflection, skill accumulation, prompt evolution, research capabilities, and persistent memory -- all accessible via REST API and a built-in chat UI.

**Version:** 1.0.0
**Runtime:** .NET 10 (Blazor Server + Minimal API)
**Database:** SQLite via EF Core
**AI Backend:** ZeroRouter (OpenAI-compatible, `http://localhost:5256`)

---

## Table of Contents

- [Overview](#overview)
- [Architecture](#architecture)
- [How It Works](#how-it-works)
  - [Self-Refine Loop](#self-refine-loop)
  - [Reflexion Memory](#reflexion-memory)
  - [Skill Library](#skill-library)
  - [Prompt Evolution (OPRO-style)](#prompt-evolution-opro-style)
  - [Research Engine](#research-engine)
  - [Memory System](#memory-system)
  - [Improvement Plans](#improvement-plans)
  - [Process Logging](#process-logging)
- [Getting Started](#getting-started)
  - [Prerequisites](#prerequisites)
  - [Configuration](#configuration)
  - [Starting](#starting)
- [API Reference](#api-reference)
- [UI Pages](#ui-pages)
- [Database Schema](#database-schema)
- [Design Decisions](#design-decisions)
- [Self-Improvement Patterns Reference](#self-improvement-patterns-reference)
- [Troubleshooting](#troubleshooting)
- [Future Enhancements](#future-enhancements)

---

## Overview

The Self-Improver AI plugin brings autonomous learning capabilities to ToolGateway. Instead of treating AI as a stateless request-response system, it wraps every interaction in feedback loops that allow the system to:

- **Refine** outputs through iterative critique-and-improve cycles
- **Reflect** on failures to avoid repeating the same mistakes
- **Learn** reusable skills from successful task completions
- **Evolve** prompts using optimization techniques inspired by research
- **Research** topics and cache findings for future reference
- **Remember** facts, patterns, and insights across sessions

All AI inference is routed through ZeroRouter, which provides access to 178+ free models from providers like NVIDIA NIM, Groq, Cerebras, and others. The plugin never calls paid APIs directly.

---

## Architecture

```
+------------------------------------------------------------------+
|                        ToolGateway Host                          |
|  (.NET 10 / Blazor Server / port 5234)                           |
|                                                                  |
|  +------------------+    +-----------------------------------+   |
|  |  Blazor UI Pages |    |  SelfImproverPlugin               |   |
|  |                  |    |  (PluginBase<SelfImproverConfig>)  |   |
|  |  /self-improver  |    |                                   |   |
|  |  /settings       |--->|  RegisterRoutes()                 |   |
|  |  /logs           |    |  /api/self-improver/*             |   |
|  |  /plans          |    +-----------|------------------------+   |
|  |  /skills         |                |                           |
|  +------------------+                v                           |
|                          +-----------------------+               |
|                          |  SelfImproverService  |               |
|                          |                       |               |
|                          |  RefineAsync()        |               |
|                          |  ReflectAsync()       |               |
|                          |  EvaluateAsync()      |               |
|                          |  LearnAsync()         |               |
|                          |  RecallAsync()        |               |
|                          |  ResearchAsync()      |               |
|                          |  ChatAsync()          |               |
|                          |  EvolvePromptAsync()  |               |
|                          +-----|------------|-----+               |
|                                |            |                    |
|                    +-----------+    +-------+--------+           |
|                    v                v                |           |
|  +---------------------------+  +-----------------+ |           |
|  | ISelfImproverDataService  |  |   HttpClient    | |           |
|  | (SelfImproverDataService) |  | -> ZeroRouter   | |           |
|  +------------|--^-----------+  +----|------------+ |           |
|               v  |                   |              |           |
|  +------------------+     +----------v-----------+  |           |
|  |  SQLite Database  |     |     ZeroRouter      |  |           |
|  |  (EF Core)        |     |  localhost:5256     |  |           |
|  |                   |     |  178+ free models   |  |           |
|  |  ProcessLogs      |     |  /v1/chat/complete  |  |           |
|  |  Reflections      |     +---------------------+  |           |
|  |  Skills           |                               |           |
|  |  PromptVersions   |                               |           |
|  |  ImprovementPlans |                               |           |
|  |  ResearchResults  |                               |           |
|  |  MemoryEntries    |                               |           |
|  +-------------------+                               |           |
+------------------------------------------------------------------+
```

### How It Fits Into ToolGateway

ToolGateway is a plugin-based gateway that hosts multiple services (job scrapers, resume matchers, AI counsel, etc.) behind a unified API and UI. The Self-Improver plugin follows the same `PluginBase<TConfig>` pattern as all other plugins:

- **Registration:** Services are registered in `Program.cs` before `Build()` (DI requirement).
- **Routes:** The plugin registers all `/api/self-improver/*` endpoints via `RegisterRoutes()`.
- **UI:** Blazor Server pages are co-hosted in the `ToolGateway.Host` project under `/self-improver/*`.
- **Data:** Entities are managed through the shared `ToolGatewayDbContext` with the `ISelfImproverDataService` abstraction.
- **Config:** Settings live in `appsettings.json` under `Plugins:SelfImprover` and are hot-editable via the settings UI.

### Connection to ZeroRouter

All AI inference flows through a single `HttpClient` pointed at ZeroRouter's OpenAI-compatible API:

- **Endpoint:** `POST /v1/chat/completions`
- **Model selection:** `"auto"` lets ZeroRouter pick the best available model; or specify a model ID directly.
- **JSON mode:** Internal calls (refine, evaluate, reflect, learn, evolve) request `response_format: { type: "json_object" }` to get structured output.
- **Chat passthrough:** The `/api/self-improver/chat` endpoint forwards messages directly, supporting both synchronous and SSE streaming responses.

---

## How It Works

### Self-Refine Loop

The self-refine loop implements an iterative generate-critique-improve cycle based on the Self-Refine pattern (Madaan et al., 2023).

**Flow:**

```
Input -> [Generate Initial Output]
              |
              v
         [Critique & Score] <---+
              |                 |
         score >= threshold?    |
              |                 |
         NO: [Improve based     |
              on critique] -----+
              |
         YES: Return best output
```

**How it works:**

1. **Generate:** The system produces an initial response to the user's input.
2. **Critique:** A separate AI call scores the output 0-100 against the specified criteria (or defaults: "quality, accuracy, completeness, clarity") and writes a detailed critique.
3. **Improve:** If the score is below the threshold, the system feeds back the original input, current output, and critique to produce an improved version.
4. **Iterate:** Steps 2-3 repeat until the score meets the threshold or max iterations are exhausted.
5. **Select Best:** The iteration with the highest score is returned, along with the full iteration history.

**Key configuration:**

| Setting | Effect |
|---------|--------|
| `MaxRefineIterations` | Maximum critique-improve cycles (default: 3) |
| `ScoreThreshold` | Score at which to stop early (default: 80) |

**Example request:**

```json
POST /api/self-improver/refine
{
  "input": "Write a Python function that sorts a list of dictionaries by a key",
  "criteria": "correctness, readability, efficiency",
  "maxIterations": 3,
  "model": "auto"
}
```

**Example response:**

```json
{
  "output": "def sort_dicts(items, key, reverse=False):\n    ...",
  "score": 87.0,
  "iterations": 2,
  "finalCritique": "Good implementation with type hints and error handling...",
  "history": [
    {
      "iteration": 1,
      "output": "def sort_dicts(lst, k):\n    return sorted(lst, key=lambda x: x[k])",
      "critique": "Missing error handling, no type hints, no docstring...",
      "score": 62.0
    },
    {
      "iteration": 2,
      "output": "def sort_dicts(items, key, reverse=False):\n    ...",
      "critique": "Good implementation with type hints and error handling...",
      "score": 87.0
    }
  ]
}
```

### Reflexion Memory

The reflexion system implements verbal self-reflection on failures, inspired by the Reflexion pattern (Shinn et al., 2023). When something goes wrong, the system analyzes what happened and stores the insight for future reference.

**Flow:**

```
Failure Event -> [Analyze root cause]
                      |
                      v
                [Generate structured reflection]
                      |
                      v
                [Store in Reflections table]
                      |
                      v
                [Available via /recall for future tasks]
```

**What gets stored:**

- **Reflection text:** A detailed analysis of what went wrong
- **Root cause:** The identified underlying issue
- **Suggested fix:** What to do differently next time
- **App name + task type:** Tags for filtering (e.g., "job-scraper" / "parsing")
- **Context:** The surrounding circumstances of the failure

**How reflections are recalled:**

When a new task begins, calling `/recall` with the same `appName` and `taskType` retrieves the most recent reflections for that combination. This gives the system memory of past mistakes before attempting similar work.

### Skill Library

The skill library accumulates reusable solutions extracted from successful task completions. This follows the Skill Library pattern from Voyager (Wang et al., 2023).

**How skills are created:**

1. A task completes successfully.
2. The `/learn` endpoint is called with `success: true`.
3. The AI analyzes the input-output pair and extracts a reusable skill: a name, description, and prompt template.
4. The skill is saved with the original input/output as example data.

**How skills are matched:**

Skills are stored with `appName` and `taskType` tags. When `/recall` is called, skills matching the same app+task pair are returned, giving the system access to proven approaches.

**Success/fail tracking:**

Each skill tracks `successCount` and `failCount`. When a skill is used and the outcome is known, `IncrementSkillUsageAsync()` updates the tally. This allows the system to prioritize reliable skills over untested ones.

**Example: Creating a skill manually:**

```json
POST /api/self-improver/skills
{
  "appName": "resume-matcher",
  "taskType": "scoring",
  "skillName": "keyword-extraction-scoring",
  "description": "Extract keywords from job description and score resume match",
  "promptTemplate": "Given this job description: {job}\n\nExtract the top 10 keywords...",
  "exampleInput": "Job: Senior Python Developer...",
  "exampleOutput": "Keywords: Python, Django, REST API..."
}
```

### Prompt Evolution (OPRO-style)

The prompt evolution system uses techniques inspired by OPRO (Yang et al., 2023) to optimize prompts through a generate-evaluate-select loop.

**Flow:**

```
Current Prompt + Test Cases
         |
         v
[Generate N variant prompts] (N=3)
         |
         v
[Evaluate each variant against all test cases]
         |
         v
[Score and rank candidates]
         |
         v
[Save best as new PromptVersion]
         |
         v
[Set as active if it beats current active prompt]
```

**How it works in detail:**

1. **Variant generation:** The AI generates 3 variant prompts using different strategies (more specific instructions, chain-of-thought, few-shot examples, structured output).
2. **Baseline inclusion:** The original prompt is included as a baseline candidate (index 0).
3. **Evaluation:** Each candidate prompt is run against every test case. The output is scored 0-100, and scores are averaged.
4. **Selection:** The highest-scoring candidate is saved as a new `PromptVersion`.
5. **Activation:** If the best candidate outperforms the current active prompt for that app+task pair, it becomes the new active prompt.

**Generations and parent chains:**

Each prompt version has a `generation` number and optional `parentId`. This creates a lineage chain showing how prompts evolved over time. Generation 1 is the first version; each evolution increments the generation.

**Example:**

```json
POST /api/self-improver/prompts/evolve
{
  "appName": "resume-matcher",
  "taskType": "scoring",
  "currentPrompt": "Score this resume against the job description on a scale of 0-100.",
  "testCases": [
    {
      "input": "Resume: 5 years Python, Django. Job: Senior Python Developer",
      "expectedOutput": "Score: 75+"
    },
    {
      "input": "Resume: Java Spring Boot. Job: Python Developer",
      "expectedOutput": "Score: 30-"
    }
  ],
  "metric": "accuracy and reasoning quality"
}
```

**Response:**

```json
{
  "promptVersionId": 7,
  "bestPrompt": "You are an expert recruiter. Analyze the resume against the job description...",
  "bestScore": 82.5,
  "generation": 3,
  "candidates": [
    { "promptText": "You are an expert recruiter...", "score": 82.5, "rationale": "Added role-playing and structured analysis" },
    { "promptText": "Score this resume...", "score": 71.0, "rationale": "Original prompt (baseline)" },
    { "promptText": "Step by step, compare...", "score": 78.0, "rationale": "Chain-of-thought approach" },
    { "promptText": "Given these examples...", "score": 75.5, "rationale": "Few-shot with examples" }
  ]
}
```

### Research Engine

The research engine uses ZeroRouter to answer knowledge queries, with a caching layer to avoid redundant AI calls.

**Flow:**

```
Query -> [Check cache for matching results]
              |
         Found? -> Return cached results (fromCache: true)
              |
         Not found -> [Call ZeroRouter for research summary]
                            |
                            v
                       [Cache result with TTL]
                            |
                            v
                       Return fresh results (fromCache: false)
```

**Cache behavior:**

- Results are cached in the `ResearchResults` table.
- Cache entries expire after `ResearchCacheTTLHours` (default: 24 hours).
- Cache lookup uses the query text to find matching entries.
- The `Relevance` field (0.0-1.0) indicates how closely the result matches the query.

**Feature flag:** Research can be disabled entirely by setting `EnableResearch: false`. When disabled, the endpoint returns immediately with a message indicating research is turned off.

**Future expansion:** The research engine is designed to support pluggable sources (web search APIs, GitHub, MCP servers). Currently, all research flows through ZeroRouter's general knowledge. The `Sources` field in the request is a placeholder for future source routing.

### Memory System

The memory system provides persistent key-value storage with categorization, confidence scoring, and access tracking.

**Structure:**

Each memory entry has:

| Field | Purpose |
|-------|---------|
| `category` | Grouping (e.g., "fact", "preference", "pattern", "insight") |
| `key` | Unique identifier within the category |
| `value` | The stored information |
| `confidence` | 0.0-1.0 confidence score |
| `source` | Where the information came from |
| `accessCount` | How many times this entry has been read |
| `lastAccessed` | When it was last retrieved |

**Upsert behavior:** Saving a memory entry with an existing `category + key` combination updates the existing entry rather than creating a duplicate.

**Feature flag:** Memory can be disabled via `EnableMemory: false` in configuration.

**Example:**

```json
POST /api/self-improver/memory
{
  "category": "pattern",
  "key": "salary-parsing-regex",
  "value": "Use regex \\$[\\d,]+(?:k|K)?(?:\\s*[-/]\\s*\\$[\\d,]+(?:k|K)?)? for US salary formats",
  "confidence": 0.9,
  "source": "learned from job-scraper parsing failures"
}
```

### Improvement Plans

Improvement plans are a structured way to track proposed enhancements to the system or its associated apps.

**Status lifecycle:**

```
proposed -> approved -> in-progress -> completed
    |                                      ^
    +-> rejected                           |
                                    (CompletedAt set)
```

**Fields:**

| Field | Values / Purpose |
|-------|------------------|
| `category` | "performance", "quality", "reliability", "feature" |
| `priority` | "P0" (critical), "P1" (high), "P2" (medium), "P3" (low) |
| `status` | "proposed", "approved", "in-progress", "completed", "rejected" |
| `suggestedActions` | JSON array of action items |
| `sourceAnalysis` | What analysis led to this plan |
| `impact` | Expected impact description |

### Process Logging

Every operation the Self-Improver performs is logged to the `ProcessLogs` table. This provides a complete audit trail of all AI interactions.

**What gets logged:**

| Field | Description |
|-------|-------------|
| `operation` | The operation type: "refine", "reflect", "evaluate", "research", "chat", "learn-success", "learn-failure", "recall", "evolve-prompt" |
| `appName` | The application context (nullable) |
| `taskType` | The task type context (nullable) |
| `inputSummary` | Truncated input (max 500 chars) |
| `outputSummary` | Truncated output (max 500 chars) |
| `durationMs` | Wall-clock execution time |
| `tokensUsed` | Estimated or actual token count |
| `modelUsed` | The AI model that handled the request |
| `score` | Quality score if applicable |
| `success` | Whether the operation succeeded |
| `errorMessage` | Error details on failure |
| `metadataJson` | Extra context as JSON (e.g., "iterations=3") |

**Error logging:** When any operation fails, the error is logged to the same table with `success: false` and the exception message. This logging is fire-and-forget -- it never masks the original exception.

**Retention:** Logs older than `LogRetentionDays` (default: 30) are eligible for cleanup.

---

## Getting Started

### Prerequisites

1. **ToolGateway Host** running on .NET 10 (default port: 5234)
2. **ZeroRouter** running and accessible (default: `http://localhost:5256`)
3. At least one AI provider configured in ZeroRouter

Verify ZeroRouter is running:

```bash
curl http://localhost:5256/health
```

### Configuration

All settings live in `appsettings.json` under `Plugins:SelfImprover`:

```json
{
  "Plugins": {
    "SelfImprover": {
      "Enabled": true,
      "ZeroRouterUrl": "http://localhost:5256",
      "DefaultModel": "auto",
      "MaxRefineIterations": 3,
      "ScoreThreshold": 80,
      "Temperature": 0.7,
      "MaxTokens": 4096,
      "EnableResearch": true,
      "EnableMemory": true,
      "LogRetentionDays": 30,
      "ResearchCacheTTLHours": 24,
      "TimeoutSeconds": 120
    }
  }
}
```

**Settings reference:**

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Enabled` | bool | `true` | Enable or disable the entire plugin |
| `ZeroRouterUrl` | string | `http://localhost:5256` | Base URL of the ZeroRouter API |
| `DefaultModel` | string | `auto` | Default model for completions. `"auto"` lets ZeroRouter pick the best available model |
| `MaxRefineIterations` | int | `3` | Maximum number of critique-improve cycles in the refine loop (1-10) |
| `ScoreThreshold` | int | `80` | Quality score (0-100) at which the refine loop stops early |
| `Temperature` | double | `0.7` | Sampling temperature for AI completions (0.0-2.0). Lower = more deterministic |
| `MaxTokens` | int | `4096` | Maximum tokens per AI completion response (100-32000) |
| `EnableResearch` | bool | `true` | Enable the research endpoint and caching |
| `EnableMemory` | bool | `true` | Enable the persistent memory subsystem |
| `LogRetentionDays` | int | `30` | Number of days to retain process logs before cleanup (1-365) |
| `ResearchCacheTTLHours` | int | `24` | Hours before cached research results expire (1-168) |
| `TimeoutSeconds` | int | `120` | Maximum seconds to wait for a ZeroRouter completion (10-300) |

Settings can also be changed at runtime through the Settings UI or the Settings API. Runtime changes are persisted to the database and survive restarts.

### Starting

1. **ToolGateway auto-loads the plugin on startup.** No manual registration is needed -- the plugin is discovered and initialized by the `PluginManager`.

2. **Navigate to the chat UI:**
   ```
   http://localhost:5234/self-improver
   ```

3. **Configure settings (optional):**
   ```
   http://localhost:5234/self-improver/settings
   ```

4. **Verify the connection** by checking the status endpoint:
   ```bash
   curl http://localhost:5234/api/self-improver/status
   ```

   A healthy response looks like:
   ```json
   {
     "zeroRouterAvailable": true,
     "zeroRouterUrl": "http://localhost:5256",
     "defaultModel": "auto",
     "maxRefineIterations": 3,
     "scoreThreshold": 80,
     "temperature": 0.7,
     "maxTokens": 4096,
     "enableResearch": true,
     "enableMemory": true,
     "stats": {
       "totalLogs": 142,
       "totalReflections": 8,
       "totalSkills": 12,
       "totalPrompts": 5,
       "totalPlans": 3,
       "totalResearch": 17,
       "totalMemory": 24,
       "avgScore": 74.6,
       "successRate": 91
     }
   }
   ```

---

## API Reference

Base URL: `http://localhost:5234/api/self-improver`

All endpoints return JSON. Error responses follow the pattern `{ "error": "message" }`.

### POST /refine

Self-refine loop: generate, critique, and iteratively improve output.

**Request:**

```json
{
  "input": "Write a Python function that sorts a list of dictionaries by a key",
  "criteria": "correctness, readability, efficiency",
  "model": "auto",
  "maxIterations": 3
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `input` | string | Yes | The task or prompt to refine |
| `criteria` | string | No | Evaluation criteria (default: "quality, accuracy, completeness, clarity") |
| `model` | string | No | Model override (default: config `DefaultModel`) |
| `maxIterations` | int | No | Max iterations override (default: config `MaxRefineIterations`) |

**Response (200):**

```json
{
  "output": "def sort_dicts(items, key, reverse=False): ...",
  "score": 87.0,
  "iterations": 2,
  "finalCritique": "Good implementation...",
  "history": [
    { "iteration": 1, "output": "...", "critique": "...", "score": 62.0 },
    { "iteration": 2, "output": "...", "critique": "...", "score": 87.0 }
  ]
}
```

**Status codes:** `200` Success, `400` Missing input, `422` Invalid operation, `503` ZeroRouter unavailable

---

### POST /reflect

Generate a self-reflection on a failure with root cause analysis.

**Request:**

```json
{
  "appName": "job-scraper",
  "taskType": "parsing",
  "error": "Failed to extract salary from job posting HTML",
  "context": "The salary was in a non-standard format: $50k-70k"
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `appName` | string | No | Application context for filtering |
| `taskType` | string | No | Task type context for filtering |
| `error` | string | Yes | Description of the failure |
| `context` | string | No | Additional context about the failure |

**Response (200):**

```json
{
  "reflectionId": 15,
  "reflection": "The salary extraction failed because the parser expected a standard format ($X,XXX) but encountered an abbreviated format ($50k-70k)...",
  "suggestedFix": "Add regex patterns for abbreviated salary formats: $XXk, $XXK, $XX,XXXk...",
  "rootCause": "Insufficient salary format coverage in the parsing regex"
}
```

**Status codes:** `200` Success, `400` Missing error, `422` Invalid operation, `503` ZeroRouter unavailable

---

### GET /reflections

List reflections with optional filters.

**Query parameters:**

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `appName` | string | null | Filter by application name |
| `taskType` | string | null | Filter by task type |
| `limit` | int | 50 | Maximum results to return |

**Response (200):**

```json
[
  {
    "id": 15,
    "appName": "job-scraper",
    "taskType": "parsing",
    "reflectionText": "The salary extraction failed because...",
    "contextSummary": "The salary was in a non-standard format...",
    "outcome": "failure",
    "createdAt": "2026-03-31T14:22:00Z"
  }
]
```

---

### POST /evaluate

Score output against criteria on a 0-100 scale with explanation.

**Request:**

```json
{
  "output": "def hello():\n    print('Hello, World!')",
  "criteria": "code quality, error handling, documentation",
  "model": "auto"
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `output` | string | Yes | The output to evaluate |
| `criteria` | string | Yes | Evaluation criteria |
| `model` | string | No | Model override |

**Response (200):**

```json
{
  "score": 45.0,
  "explanation": "The function works but lacks documentation and error handling...",
  "strengths": "Simple, readable implementation",
  "weaknesses": "No docstring, no type hints, no error handling"
}
```

**Status codes:** `200` Success, `400` Missing output or criteria, `422` Invalid operation, `503` ZeroRouter unavailable

---

### POST /learn

Store a lesson from a success (extracts skill) or failure (generates reflection).

**Request:**

```json
{
  "appName": "resume-matcher",
  "taskType": "scoring",
  "input": "Score this resume against the job description...",
  "output": "Score: 85, matching keywords: Python, Django, REST API...",
  "success": true,
  "reflection": null
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `appName` | string | No | Application context |
| `taskType` | string | No | Task type context |
| `input` | string | Yes | The task input |
| `output` | string | Yes | The task output |
| `success` | bool | Yes | Whether the task succeeded |
| `reflection` | string | No | Pre-written reflection text (failure only; if null, one is generated) |

**Response (200):**

```json
{
  "stored": true,
  "summary": "Extracted skill (id=8) from successful task",
  "skillId": 8,
  "reflectionId": null
}
```

---

### POST /recall

Retrieve relevant context (reflections, skills, active prompt) for an upcoming task.

**Request:**

```json
{
  "appName": "job-scraper",
  "taskType": "parsing",
  "context": "About to parse salary data from Indeed job postings"
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `appName` | string | No | Application to recall context for |
| `taskType` | string | No | Task type to recall context for |
| `context` | string | No | Description of the upcoming task |

**Response (200):**

```json
{
  "reflections": [
    {
      "id": 15,
      "appName": "job-scraper",
      "taskType": "parsing",
      "reflectionText": "The salary extraction failed because...",
      "contextSummary": "...",
      "outcome": "failure",
      "createdAt": "2026-03-31T14:22:00Z"
    }
  ],
  "skills": [
    {
      "id": 4,
      "appName": "job-scraper",
      "taskType": "parsing",
      "skillName": "salary-format-parser",
      "description": "Parse multiple salary formats from job postings",
      "promptTemplate": "Given this job posting HTML...",
      "exampleInput": "...",
      "exampleOutput": "...",
      "successCount": 12,
      "failCount": 1,
      "lastUsed": "2026-03-30T10:00:00Z",
      "createdAt": "2026-03-25T08:00:00Z"
    }
  ],
  "activePrompt": {
    "id": 3,
    "appName": "job-scraper",
    "taskType": "parsing",
    "promptText": "You are a job posting parser. Extract structured data...",
    "score": 84.0,
    "evaluationCount": 6,
    "parentId": 2,
    "generation": 3,
    "isActive": true,
    "createdAt": "2026-03-28T12:00:00Z"
  },
  "contextSummary": "## Past Reflections\n- [failure] The salary extraction failed...\n\n## Available Skills\n- salary-format-parser: Parse multiple salary formats...\n\n## Active Prompt\nYou are a job posting parser..."
}
```

---

### POST /research

Research a topic using AI with caching for repeat queries.

**Request:**

```json
{
  "query": "Best practices for parsing job posting salary ranges across international formats",
  "sources": ["web", "technical documentation"]
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `query` | string | Yes | The research question |
| `sources` | string[] | No | Preferred source perspectives (currently informational only) |

**Response (200):**

```json
{
  "query": "Best practices for parsing job posting salary ranges...",
  "summary": "When parsing salary ranges from job postings, consider these key formats...",
  "results": [
    {
      "id": 23,
      "query": "Best practices for parsing job posting salary ranges...",
      "source": "zerorouter",
      "resultSummary": "When parsing salary ranges from job postings...",
      "relevance": 1.0,
      "createdAt": "2026-03-31T15:00:00Z"
    }
  ],
  "fromCache": false
}
```

---

### POST /chat

Chat completion via ZeroRouter with optional SSE streaming.

**Request:**

```json
{
  "messages": [
    { "role": "system", "content": "You are a helpful assistant." },
    { "role": "user", "content": "Explain the OPRO optimization technique." }
  ],
  "model": "auto",
  "stream": false
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `messages` | ChatMessage[] | Yes | Conversation messages (at least one) |
| `model` | string | No | Model override |
| `stream` | bool | No | Enable SSE streaming (default: false) |

**Non-streaming response (200):**

```json
{
  "content": "OPRO (Optimization by PROmpting) is a technique...",
  "model": "nvidia/llama-3.1-nemotron-70b-instruct",
  "tokensUsed": 342
}
```

**Streaming response:** When `stream: true`, the response is an SSE stream (`text/event-stream`) passed through directly from ZeroRouter. Each event contains a partial completion delta in the standard OpenAI streaming format.

---

### GET /skills

List learned skills with optional filters.

**Query parameters:**

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `appName` | string | null | Filter by application name |
| `taskType` | string | null | Filter by task type |
| `limit` | int | 50 | Maximum results to return |

**Response (200):**

```json
[
  {
    "id": 4,
    "appName": "job-scraper",
    "taskType": "parsing",
    "skillName": "salary-format-parser",
    "description": "Parse multiple salary formats from job postings",
    "promptTemplate": "Given this job posting HTML, extract the salary...",
    "exampleInput": "<div class='salary'>$50k-70k</div>",
    "exampleOutput": "{ \"min\": 50000, \"max\": 70000, \"currency\": \"USD\" }",
    "successCount": 12,
    "failCount": 1,
    "lastUsed": "2026-03-30T10:00:00Z",
    "createdAt": "2026-03-25T08:00:00Z"
  }
]
```

---

### POST /skills

Create a reusable skill with a prompt template and examples.

**Request:**

```json
{
  "appName": "resume-matcher",
  "taskType": "scoring",
  "skillName": "keyword-extraction-scoring",
  "description": "Extract keywords from job description and score resume match",
  "promptTemplate": "Given this job description: {job}\n\nExtract the top 10 keywords and score the resume.",
  "exampleInput": "Job: Senior Python Developer at Acme Corp...",
  "exampleOutput": "Keywords: Python, Django, REST API... Score: 78"
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `appName` | string | No | Application context |
| `taskType` | string | No | Task type context |
| `skillName` | string | Yes | Name for the skill |
| `description` | string | No | Human-readable description |
| `promptTemplate` | string | Yes | The reusable prompt template |
| `exampleInput` | string | No | Example input demonstrating usage |
| `exampleOutput` | string | No | Example output demonstrating expected result |

**Response (201):**

```json
{
  "id": 9
}
```

---

### GET /prompts

List prompt versions with optional filters.

**Query parameters:**

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `appName` | string | null | Filter by application name |
| `taskType` | string | null | Filter by task type |
| `limit` | int | 50 | Maximum results to return |

**Response (200):**

```json
[
  {
    "id": 7,
    "appName": "resume-matcher",
    "taskType": "scoring",
    "promptText": "You are an expert recruiter. Analyze the resume...",
    "score": 82.5,
    "evaluationCount": 2,
    "parentId": 5,
    "generation": 3,
    "isActive": true,
    "createdAt": "2026-03-31T12:00:00Z"
  }
]
```

---

### POST /prompts/evolve

OPRO-style prompt evolution: generate variants, evaluate against test cases, keep the best.

**Request:**

```json
{
  "appName": "resume-matcher",
  "taskType": "scoring",
  "currentPrompt": "Score this resume against the job description on a scale of 0-100.",
  "testCases": [
    {
      "input": "Resume: 5 years Python, Django. Job: Senior Python Developer",
      "expectedOutput": "Score: 75+"
    },
    {
      "input": "Resume: Java Spring Boot. Job: Python Developer",
      "expectedOutput": "Score: 30-"
    }
  ],
  "metric": "accuracy and reasoning quality"
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `appName` | string | No | Application context |
| `taskType` | string | No | Task type context |
| `currentPrompt` | string | Yes | The current prompt to improve |
| `testCases` | TestCase[] | Yes | At least one test case for evaluation |
| `metric` | string | No | Optimization metric (default: "accuracy and quality") |

**TestCase:**

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `input` | string | Yes | Test input |
| `expectedOutput` | string | No | Expected output for scoring |

**Response (200):**

```json
{
  "promptVersionId": 7,
  "bestPrompt": "You are an expert recruiter...",
  "bestScore": 82.5,
  "generation": 3,
  "candidates": [
    { "promptText": "You are an expert recruiter...", "score": 82.5, "rationale": "Added role-playing" },
    { "promptText": "Step by step...", "score": 78.0, "rationale": "Chain-of-thought" },
    { "promptText": "Given examples...", "score": 75.5, "rationale": "Few-shot" },
    { "promptText": "Score this resume...", "score": 71.0, "rationale": "Original prompt (baseline)" }
  ]
}
```

---

### GET /plans

List improvement plans with optional filters.

**Query parameters:**

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `status` | string | null | Filter by status ("proposed", "approved", "in-progress", "completed", "rejected") |
| `priority` | string | null | Filter by priority ("P0", "P1", "P2", "P3") |
| `limit` | int | 50 | Maximum results to return |

**Response (200):**

```json
[
  {
    "id": 1,
    "title": "Improve salary parsing coverage",
    "description": "Add support for international salary formats...",
    "category": "quality",
    "priority": "P1",
    "status": "in-progress",
    "sourceAnalysis": "Analysis of 50 parsing failures showed 30% were salary format issues",
    "suggestedActionsJson": "[\"Add regex for EUR formats\",\"Add regex for GBP formats\"]",
    "impact": "Reduce parsing failures by ~30%",
    "createdAt": "2026-03-28T10:00:00Z",
    "updatedAt": "2026-03-30T14:00:00Z",
    "completedAt": null
  }
]
```

---

### POST /plans

Create an improvement plan.

**Request:**

```json
{
  "title": "Improve salary parsing coverage",
  "description": "Add support for international salary formats (EUR, GBP, abbreviated)",
  "category": "quality",
  "priority": "P1",
  "suggestedActions": [
    "Add regex patterns for EUR salary formats",
    "Add regex patterns for GBP salary formats",
    "Add support for abbreviated formats ($50k, 50K)"
  ]
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `title` | string | Yes | Plan title |
| `description` | string | No | Detailed description |
| `category` | string | No | Category: "performance", "quality", "reliability", "feature" (default: "general") |
| `priority` | string | No | Priority: "P0", "P1", "P2", "P3" (default: "medium") |
| `suggestedActions` | string[] | No | List of suggested action items |

**Response (201):**

```json
{
  "id": 4
}
```

---

### PUT /plans/{id}

Update an improvement plan's status, priority, or description.

**Request:**

```json
{
  "status": "completed",
  "priority": null,
  "description": null
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `status` | string | No | New status |
| `priority` | string | No | New priority |
| `description` | string | No | Updated description |

At least one field must be provided.

**Response:** `204 No Content`

---

### GET /logs

Query process logs with optional filters and pagination.

**Query parameters:**

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `operation` | string | null | Filter by operation type ("refine", "reflect", "evaluate", "chat", etc.) |
| `appName` | string | null | Filter by application name |
| `limit` | int | 100 | Maximum results to return |
| `offset` | int | 0 | Number of results to skip (for pagination) |

**Response (200):**

```json
[
  {
    "id": 142,
    "timestamp": "2026-03-31T15:30:00Z",
    "operation": "refine",
    "appName": null,
    "taskType": null,
    "inputSummary": "Write a Python function that sorts...",
    "outputSummary": "def sort_dicts(items, key, reverse=False)...",
    "durationMs": 8432,
    "tokensUsed": 1250,
    "modelUsed": "auto",
    "score": 87.0,
    "success": true,
    "errorMessage": null
  }
]
```

---

### GET /memory

Query memory entries with optional filters.

**Query parameters:**

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `category` | string | null | Filter by category ("fact", "preference", "pattern", "insight") |
| `key` | string | null | Filter by key |
| `limit` | int | 100 | Maximum results to return |

**Response (200):**

```json
[
  {
    "id": 5,
    "category": "pattern",
    "key": "salary-parsing-regex",
    "value": "Use regex for US salary formats...",
    "confidence": 0.9,
    "source": "learned from job-scraper parsing failures",
    "createdAt": "2026-03-30T08:00:00Z",
    "accessCount": 7
  }
]
```

---

### POST /memory

Store a memory entry with category, key, value, and confidence.

**Request:**

```json
{
  "category": "fact",
  "key": "zerorouter-model-count",
  "value": "ZeroRouter provides access to 178+ free AI models",
  "confidence": 1.0,
  "source": "system-info"
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `category` | string | Yes | Memory category |
| `key` | string | Yes | Unique key within category |
| `value` | string | Yes | The information to store |
| `confidence` | double | No | Confidence score 0.0-1.0 (default: 1.0) |
| `source` | string | No | Where this information came from |

**Response (201):**

```json
{
  "category": "fact",
  "key": "zerorouter-model-count"
}
```

---

### GET /settings

Get all plugin settings as JSON key-value pairs.

**Response (200):**

```json
{
  "SelfImprover:ZeroRouterUrl": "http://localhost:5256",
  "SelfImprover:DefaultModel": "auto",
  "SelfImprover:MaxRefineIterations": "3",
  "SelfImprover:ScoreThreshold": "80",
  "SelfImprover:Temperature": "0.7",
  "SelfImprover:MaxTokens": "4096",
  "SelfImprover:EnableResearch": "true",
  "SelfImprover:EnableMemory": "true",
  "SelfImprover:LogRetentionDays": "30",
  "SelfImprover:ResearchCacheTTLHours": "24",
  "SelfImprover:TimeoutSeconds": "120"
}
```

---

### PUT /settings

Update plugin settings from a key-value dictionary.

**Request:**

```json
{
  "SelfImprover:MaxRefineIterations": "5",
  "SelfImprover:ScoreThreshold": "85"
}
```

**Response:** `204 No Content`

---

### GET /status

Health check with ZeroRouter connectivity, configuration, and aggregate statistics.

**Response (200):**

```json
{
  "zeroRouterAvailable": true,
  "zeroRouterUrl": "http://localhost:5256",
  "defaultModel": "auto",
  "maxRefineIterations": 3,
  "scoreThreshold": 80,
  "temperature": 0.7,
  "maxTokens": 4096,
  "enableResearch": true,
  "enableMemory": true,
  "stats": {
    "totalLogs": 142,
    "totalReflections": 8,
    "totalSkills": 12,
    "totalPrompts": 5,
    "totalPlans": 3,
    "totalResearch": 17,
    "totalMemory": 24,
    "avgScore": 74.6,
    "successRate": 91
  }
}
```

---

## UI Pages

The Self-Improver plugin includes five Blazor Server pages, all rendered within the ToolGateway host layout.

### /self-improver -- Chat Interface

The primary interaction surface. Features:

- **Model selector:** Dropdown populated from ZeroRouter's `/v1/models` endpoint with a reload button.
- **Streaming toggle:** Checkbox for SSE streaming (currently disabled in Blazor Server).
- **Chat messages:** User messages styled on the right, assistant responses on the left, with timestamps, model name, latency, and token count metadata.
- **Typing indicator:** Animated dots while waiting for a response.
- **Keyboard shortcut:** Enter to send, Shift+Enter for newline.
- **Clear button:** Resets the conversation.

### /self-improver/settings -- Configuration

Live configuration editor. Features:

- **ZeroRouter connection test:** One-click connectivity check with latency display.
- **All settings:** Two-column form with all configuration options, validation, and range clamping.
- **Save/Reset:** Persists settings to the database; Reset reloads from database.

### /self-improver/logs -- Process Log Viewer

Browse and filter the complete audit trail of all AI operations.

### /self-improver/plans -- Improvement Plans Dashboard

View, create, and update improvement plans with status tracking.

### /self-improver/skills -- Skills Library Browser

Browse accumulated skills with app/task filtering and usage statistics.

---

## Database Schema

All tables are managed by EF Core and stored in the shared ToolGateway SQLite database.

### ProcessLogs

| Column | Type | Nullable | Description |
|--------|------|----------|-------------|
| `Id` | long (PK) | No | Auto-increment primary key |
| `Timestamp` | DateTime | No | When the operation occurred (UTC) |
| `Operation` | string | No | Operation type (refine, reflect, evaluate, research, chat, learn-success, learn-failure, recall, evolve-prompt) |
| `AppName` | string | Yes | Application context |
| `TaskType` | string | Yes | Task type context |
| `InputSummary` | string | Yes | Truncated input (max 500 chars) |
| `OutputSummary` | string | Yes | Truncated output (max 500 chars) |
| `DurationMs` | int | No | Execution time in milliseconds |
| `TokensUsed` | int | No | Estimated or actual token count |
| `ModelUsed` | string | Yes | AI model that handled the request |
| `Score` | double | Yes | Quality score if applicable |
| `Success` | bool | No | Whether the operation succeeded |
| `ErrorMessage` | string | Yes | Error details on failure |
| `MetadataJson` | string | Yes | Extra context as JSON |

**Indexes:** `Timestamp`, `Operation`, `AppName`

### Reflections

| Column | Type | Nullable | Description |
|--------|------|----------|-------------|
| `Id` | int (PK) | No | Auto-increment primary key |
| `AppName` | string | Yes | Application context |
| `TaskType` | string | Yes | Task type context |
| `ReflectionText` | string | No | The full reflection analysis |
| `ContextSummary` | string | Yes | Context of the failure |
| `Outcome` | string | No | Outcome category: "improved", "unchanged", "worse", "unknown" |
| `CreatedAt` | DateTime | No | Creation timestamp (UTC) |

**Indexes:** Composite on `(AppName, TaskType)`

### Skills

| Column | Type | Nullable | Description |
|--------|------|----------|-------------|
| `Id` | int (PK) | No | Auto-increment primary key |
| `AppName` | string | Yes | Application context |
| `TaskType` | string | Yes | Task type context |
| `SkillName` | string | No | Human-readable skill name |
| `Description` | string | Yes | Skill description |
| `PromptTemplate` | string | No | The reusable prompt template |
| `ExampleInput` | string | Yes | Example input demonstrating usage |
| `ExampleOutput` | string | Yes | Example expected output |
| `SuccessCount` | int | No | Times used successfully |
| `FailCount` | int | No | Times used unsuccessfully |
| `LastUsed` | DateTime | Yes | Last time the skill was used |
| `CreatedAt` | DateTime | No | Creation timestamp (UTC) |

**Indexes:** Composite on `(AppName, TaskType)`, `SkillName`

### PromptVersions

| Column | Type | Nullable | Description |
|--------|------|----------|-------------|
| `Id` | int (PK) | No | Auto-increment primary key |
| `AppName` | string | Yes | Application context |
| `TaskType` | string | Yes | Task type context |
| `PromptText` | string | No | The full prompt text |
| `Score` | double | No | Evaluation score (0-100) |
| `EvaluationCount` | int | No | How many times this prompt has been evaluated |
| `ParentId` | int | Yes | Self-referencing FK to the parent prompt version |
| `Generation` | int | No | Evolution generation number (starts at 1) |
| `IsActive` | bool | No | Whether this is the active prompt for its app+task pair |
| `CreatedAt` | DateTime | No | Creation timestamp (UTC) |

**Indexes:** Composite on `(AppName, TaskType)`, descending on `Score`

### ImprovementPlans

| Column | Type | Nullable | Description |
|--------|------|----------|-------------|
| `Id` | int (PK) | No | Auto-increment primary key |
| `Title` | string | No | Plan title |
| `Description` | string | Yes | Detailed description |
| `Category` | string | No | Category: "performance", "quality", "reliability", "feature" |
| `Priority` | string | No | Priority: "P0", "P1", "P2", "P3" |
| `Status` | string | No | Status: "proposed", "approved", "in-progress", "completed", "rejected" |
| `SourceAnalysis` | string | Yes | What analysis led to this plan |
| `SuggestedActionsJson` | string | Yes | JSON array of action items |
| `Impact` | string | Yes | Expected impact description |
| `CreatedAt` | DateTime | No | Creation timestamp (UTC) |
| `UpdatedAt` | DateTime | No | Last update timestamp (UTC) |
| `CompletedAt` | DateTime | Yes | Completion timestamp (UTC) |

**Indexes:** `Status`, `Priority`

### ResearchResults

| Column | Type | Nullable | Description |
|--------|------|----------|-------------|
| `Id` | int (PK) | No | Auto-increment primary key |
| `Query` | string | No | The research query |
| `Source` | string | No | Source type: "web", "github", "mcp", "zerorouter" |
| `ResultSummary` | string | Yes | Summary of findings |
| `RawDataJson` | string | Yes | Raw response data as JSON |
| `Relevance` | double | No | Relevance score (0.0-1.0) |
| `CreatedAt` | DateTime | No | Creation timestamp (UTC) |
| `ExpiresAt` | DateTime | Yes | Cache expiration timestamp (UTC) |

**Indexes:** `Query`, `Source`

### MemoryEntries

| Column | Type | Nullable | Description |
|--------|------|----------|-------------|
| `Id` | int (PK) | No | Auto-increment primary key |
| `Category` | string | No | Memory category: "fact", "preference", "pattern", "insight" |
| `Key` | string | No | Unique key within category |
| `Value` | string | No | The stored information |
| `Confidence` | double | No | Confidence score (0.0-1.0, default: 1.0) |
| `Source` | string | Yes | Where this information came from |
| `CreatedAt` | DateTime | No | Creation timestamp (UTC) |
| `LastAccessed` | DateTime | No | Last access timestamp (UTC) |
| `AccessCount` | int | No | Number of times accessed |

**Indexes:** Composite on `(Category, Key)`

---

## Design Decisions

### 1. No Authentication or Encryption

The Self-Improver runs on localhost as part of a personal development workstation. Authentication and TLS were intentionally omitted to keep the system simple and reduce friction. All endpoints are accessible without tokens or credentials.

### 2. SQLite via EF Core

ToolGateway uses SQLite for all persistence. The Self-Improver follows the same pattern, adding its tables to the shared `ToolGatewayDbContext`. This keeps deployment simple (no external database) and consistent with the rest of the gateway.

### 3. ZeroRouter for All AI Inference

Rather than calling model providers directly, all AI requests go through ZeroRouter. This provides:

- Access to 178+ free models without managing individual API keys
- Automatic model selection when using `"auto"` mode
- Centralized rate limiting and failover
- A single configuration point (`ZeroRouterUrl`)

### 4. Everything Logged for Full Audit Trail

Every AI operation records its inputs, outputs, duration, token usage, model, score, and success/failure status. This serves two purposes: debugging (understanding why something failed) and analytics (tracking improvement over time via the success rate and average score).

### 5. Blazor Server for UI (No Separate SPA)

The UI pages are Blazor Server components hosted inside the existing ToolGateway application. This avoids the complexity of a separate frontend build process, shares the same authentication context (none, in this case), and allows direct DI access to services.

---

## Self-Improvement Patterns Reference

The Self-Improver implements techniques from four research papers and systems:

### Self-Refine (Madaan et al., 2023)

**Paper:** "Self-Refine: Iterative Refinement with Self-Feedback"
**Link:** https://arxiv.org/abs/2303.17651

The core idea: an LLM generates output, then critiques its own output, then uses the critique to produce an improved version. This loop repeats until quality is satisfactory. The Self-Improver's `/refine` endpoint implements this pattern with configurable iteration limits and score thresholds.

### Reflexion (Shinn et al., 2023)

**Paper:** "Reflexion: Language Agents with Verbal Reinforcement Learning"
**Link:** https://arxiv.org/abs/2303.11366

Reflexion uses verbal self-reflection as a form of reinforcement learning. When an agent fails, it generates a natural language reflection analyzing what went wrong and how to improve. These reflections are stored and provided as context for future attempts. The Self-Improver's `/reflect` and `/recall` endpoints implement this pattern.

### OPRO (Yang et al., 2023)

**Paper:** "Large Language Models as Optimizers"
**Link:** https://arxiv.org/abs/2309.03409

OPRO (Optimization by PROmpting) uses LLMs to optimize prompts by generating variants and evaluating them against test cases. The optimizer iteratively proposes new prompts based on past performance. The Self-Improver's `/prompts/evolve` endpoint implements a simplified version: generate N variants, evaluate against test cases, keep the best.

### Skill Library (Voyager Pattern)

**System:** Voyager (Wang et al., 2023)
**Paper:** "Voyager: An Open-Ended Embodied Agent with Large Language Models"
**Link:** https://arxiv.org/abs/2305.16291

Voyager introduced the concept of a skill library where successful solutions are stored as reusable code and retrieved for future similar tasks. The Self-Improver's `/skills` and `/learn` endpoints implement this pattern: successful task completions are analyzed to extract reusable prompt templates with examples, tagged by app and task type for retrieval.

---

## Troubleshooting

### ZeroRouter Not Reachable

If `/api/self-improver/status` shows `zeroRouterAvailable: false`:

1. Verify ZeroRouter is running: `curl http://localhost:5256/health`
2. Check the configured `ZeroRouterUrl` matches the actual ZeroRouter address.
3. Check Windows Firewall is not blocking the port.
4. Review ZeroRouter logs for provider connection errors.

### Refine Loop Not Improving

If the refine loop score does not improve across iterations:

1. Provide more specific criteria in the refine request.
2. Increase `MaxRefineIterations` to allow more attempts.
3. Lower the `ScoreThreshold` if the task is inherently difficult.
4. Try a different model (some models are better at self-critique).
5. Check the `history` array in the response for score progression patterns.

### Timeout Issues

For complex operations that cause timeouts:

1. Increase `TimeoutSeconds` in configuration (default: 120).
2. Use a faster model for iterative operations like refine (which makes multiple AI calls).
3. Reduce `MaxRefineIterations` for time-sensitive operations.
4. For prompt evolution, reduce the number of test cases (each candidate is evaluated against every test case).

### Empty or Low-Quality Responses

If responses are empty or low quality:

1. Check ZeroRouter model availability -- some free models may be temporarily offline.
2. Try a specific model instead of `"auto"` to rule out model selection issues.
3. Lower the `Temperature` for more deterministic output on factual tasks.
4. Increase `MaxTokens` if responses are being truncated.

---

## Future Enhancements

- **Direct web search integration:** Connect to Brave Search API or Exa for real-time research with web results instead of relying solely on model knowledge.
- **GitHub API integration:** Research code patterns, library documentation, and open-source implementations directly from GitHub repositories.
- **MCP server discovery and tool invocation:** Allow the Self-Improver to discover and use ToolGateway's connected MCP servers as tools during research and task execution.
- **Vector embeddings for semantic skill matching:** Replace keyword-based skill lookup with vector similarity search for more accurate skill retrieval across semantically related tasks.
- **Cross-app intelligence sharing:** Enable skills and reflections learned in one application context to inform behavior in related applications.
- **Automated prompt evolution scheduling:** Run prompt evolution on a schedule (e.g., nightly) using accumulated test cases from production usage.
