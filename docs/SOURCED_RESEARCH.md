# Generated summaries and retrieved research

`POST /api/self-improver/research` defaults to `mode: "model_summary"` for existing
clients. The response says `retrievalStatus: "not_requested"`, including when it
comes from the old generated-summary cache. The UI labels these records as
model-generated and does not call them fresh sources. The cache serves only an
unexpired generated summary of the same query (ASCII letters compared without
case); the database applies that filter before its result limit, so newer
entries for longer queries cannot hide it.

For source-backed work, send `mode: "sourced"` and explicit HTTP(S) source URLs:

```json
{
  "query": "What does the project documentation say about installation?",
  "mode": "sourced",
  "sources": ["https://example.com/project/install"]
}
```

`McpResearchSourceRetriever` invokes `ResearchFetchTool` (default `fetch__fetch`)
through the same ToolRegistry used by the agent. The fetch source must be ready
and configured with its network policy. A fetch that returns no text of its own,
only images, audio or other non-text blocks that the gateway renders as
`[... content omitted]` placeholders, counts as a failed retrieval. The default budget is four sources and
6000 characters per source, with hard ceilings of eight and 12000; a shortened
excerpt ends in `...` within that limit. Search should
first discover candidate URLs through the shared search tool; this endpoint
retrieves the selected documents rather than treating search snippets as evidence.

The research switch on the settings page (`SelfImprover:EnableResearch`) applies
to the next request in either mode, before any retrieval, cache read or
inference; a saved value other than `true` turns research off. Startup
configuration with `EnableResearch: false`, or with the plugin disabled
(`Enabled: false`, the default), turns it off whatever the saved switch says.
Research that is off answers with `retrievalStatus: "disabled"` and
`summaryKind: "none"`.

Returned sources have gateway-assigned IDs, the retrieved URL, retrieval time and
the exact bounded excerpt supplied to inference. Sourced requests do not reuse
generated-summary cache entries. `retrievalStatus` is `retrieved`, `partial` or
`failed`. Total retrieval failure does not call the model. If inference fails,
including an empty or malformed completion, or returns unsupported source
IDs/URLs, `summaryKind: "retrieved_excerpts"` returns the actual evidence with a
warning instead of retaining invented citations; only caller cancellation stops
the request.
Every reference in a kept summary names a retrieved source: bracketed IDs,
including grouped IDs and ranges such as `[S1, S2]` or `[S1-S3]`, parenthesized
IDs such as `(S2)`, and URLs of any scheme in any case, or `www.` addresses. A
numeric citation such as `[1]`, or a summary that cites no source ID, also falls
back to the excerpts.

Each sourced request that passes input checks records one `research` process log
entry, shown under Recent Research: duration, model and token usage, the
retrieval status, summary kind and source counts, and the model summary when it
passed the citation checks. Retrieved source text, source URLs and backend error
details stay out of it; a failure records a stable code such as
`retrieval_failed`.

Source text is supplied as untrusted data. Source references show provenance;
they do not certify every factual claim or entailment in a generated summary.
The API remains under the gateway's existing internal/admin policy. Model and
backend credentials retain their existing protected configuration boundaries.
