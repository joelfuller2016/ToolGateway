# Job adapter ownership

Job discovery is optional on an LLM server. JobSpy is the selected discovery adapter;
its default site is Indeed, with additional sites selected explicitly in one scrape
request. All job/resume plugins and their daemon/container startup flags ship
disabled. A disabled plugin has no routes or health checks, its daemon or container
does not start whatever its startup flag says, and the test runner reports its tests
other than Unit tests as skipped. Enable only the component needed for the requested
operation after installing and checking its dependencies.

This table records the interfaces present in this repository. A backend description
does not establish that its operations are callable through ToolGateway or MCP.

| Adapter | Distinct capability and dependencies | Gateway output and selection |
| --- | --- | --- |
| JobSpy | Multi-site discovery; Python, JobSpy and the bundled FastAPI daemon | `/api/jobspy/scrape` returns structured JSON. Default discovery provider. |
| JobFunnel | Incremental command-line searches and a master CSV; Python/package installation | Gateway provides status and instructions only. Intentional manual CSV fallback; no automatic import or second scraper call. |
| LinkedInJobsScraper | Event-based LinkedIn extraction; Python and browser dependencies documented by the adapter | Status/instructions only; external event records. Explicit fallback for a LinkedIn-specific extraction requirement. |
| LinkedInMcp | LinkedIn profile/company/job tools; separately installed Python MCP server and browser/account dependencies | Status/instructions only in this wrapper. Select through one shared ToolAgent MCP registration if its actual tools are required. |
| JobOps | Saved jobs, pipeline runs, scoring/tailoring and email tracking; Docker and configured backend services | Structured JSON REST wrapper. Selected application/job-state owner when enabled. Its whole scrape/score/tailor pipeline is an alternative to a separate JobSpy discovery run. |
| JobSync | Standalone application tracker, analytics and resume review; Node/npm and its own app dependencies | Status/instructions only. Alternative tracker, not a second synchronized application store. |
| ResumeMatcherAI | Focused resume/job comparison; configured inference route | JSON assessment. Use for an explicit comparison outside the JobOps pipeline, not as an automatic second score. |
| RxResume | Resume authoring/export; Docker compose, database and renderer dependencies | Resume API and exported documents. Selected document owner; retain one canonical resume identity. |
| LinkedInEasyApply | External browser-driven application submission; Python and account/browser configuration | Status/instructions wrapper. Disabled; there is no automatic application submission or fallback here. |

## Duplicate and repeated-operation policy

One discovery request goes to JobSpy once. A comma-separated `SiteName` list is trimmed,
normalized and deduplicated before forwarding; omitted sites use `DefaultSites`.
There is no automatic fan-out to the other adapters or retry via another application
backend. Choose an alternative explicitly after inspecting the first result.

JobSpy responses merge matching posting URLs, direct employer URLs, known LinkedIn job
IDs and differences limited to known tracking parameters. Every retained posting includes
`sources`; `duplicatesRemoved` reports the count and `totalResults` is the unique count
for that scrape. A merged posting is its first listing; an empty detail (company,
description, location, salary and so on) takes the first populated value of the listings
merged into it, and a populated value is never overwritten. Unknown query parameters and case-sensitive paths are preserved, and so
are URL fragments, which hash-routed employer sites use to name a posting (`#/posting/2`);
only an empty fragment or a text directive (`#:~:text=`) is ignored. A site root such as
an employer homepage is never a posting identity, and a direct URL that one board gives
for two different postings is a shared landing page that merges nothing in that response;
no merge joins two different postings of one board.
Listings without matching URL identities remain separate, even when title, employer and
location match. Separate vacancies with similar wording must not disappear.

Deduplication is scoped to a scrape response. It is not a persistent application ledger,
cross-session idempotency store, or a guarantee that two unrelated board URLs represent
the same vacancy. For repeated searches, retain the canonical posting identity and
application state in the selected JobOps tracker. Do not simultaneously operate JobSync
as another writer. Before retrying a pipeline or submission after a timeout, inspect the
backend's recorded run/application state; a timeout is not proof it did no work.

No new automated submission surface is introduced. Any future multi-provider import or
submission adapter must preserve source identities and add durable operation IDs at its
own write boundary before it can be enabled. Status-only wrappers are not executable
fallbacks until a tested adapter is added to the shared catalog.

The `job-deduplication` test exercises the real service serialization boundary against a
controlled daemon response, including cross-site/direct URL matches, distinct job IDs,
missing URLs, duplicate site selections and disabled-provider behavior. No external
scraping, account access or job application is needed for this test.
