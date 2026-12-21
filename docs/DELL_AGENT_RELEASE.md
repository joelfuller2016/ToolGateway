# Dell remote agent candidate

The existing public `https://joels-dell7720.tail85d2f2.ts.net:8443/v1` endpoint is
ZeroRouter inference. It forwards tool calls for a client to execute. This release
adds an independently staged ToolGateway candidate that owns the complete
model → MCP tool → model loop. Its availability in Git is not a deployment claim.

The candidate listens on `127.0.0.1:5235`, calls ZeroRouter on `127.0.0.1:3000/v1`,
and uses the existing local ToolGateway MCP on `127.0.0.1:5234/mcp`. Raw Ollama
remains on `127.0.0.1:11434`. The local router model catalog checked on 2026-09-13
advertises `gpt-oss:20b` and `qwen3.6:35b`; candidate clients select `dell-gpt-oss`
or `dell-qwen`. Embedding selection is disabled to avoid an extra model load.

Only the three existing read-only gateway MCP tools are configured initially.
They establish a real tool loop; they do not provide web research or file editing.
Add needed tools using the [shared catalog](TOOL_CATALOG.md) after validating each
adapter and dependency. Optional plugins and independent startup flags stay disabled.

## Stage and validate a revision

From a clean checkout, use a full 40-character commit SHA and a **new** output
directory outside Git. Untracked files count as changes whatever
`status.showUntrackedFiles` says, because the SDK would compile them. The helper builds
from a `git archive` snapshot of that commit in a temporary folder and reads the
configuration template from it, so ignored files (a source file under a nested `bin/`
is still compiled by the SDK) and edits made while it runs cannot enter the build; the
snapshot is deleted afterwards. It restores the snapshot's NuGet packages before it
creates the output directory, so a failed restore leaves nothing behind. It then
restricts that directory's access and fills two folders inside it. `release` holds the
published binaries, the staged settings (no credentials) and `release.json`, which
records the revision and the SHA-256 of every file in `release`; a copy of `release`
carries no secrets. `runtime` is the host's content root: `credentials.json` (the
router token, the gateway MCP token and the candidate's own MCP key), `client-key.txt`
(the chat-only client key to hand over; delete it once it is delivered) and, after a
run, the SQLite database and `candidate.log`. The helper never starts a server or
changes Funnel/boot tasks. If publishing fails, read `release\publish.log`, then delete
the output directory or choose another new one before retrying. Keep `runtime` with
its restricted permissions, and never copy it into a repository or a public report.

```powershell
$taskRevision = (git rev-parse HEAD).Trim()
$taskRelease = "C:\Users\joelf\LocalAI\remote-access-private\agent-candidate-$($taskRevision.Substring(0,8))"
python scripts/stage_dell_agent.py --revision $taskRevision --output $taskRelease --router-token-file C:\Users\joelf\LocalAI\remote-access-private\zerorouter-api-token.txt --gateway-secrets-file C:\Users\joelf\LocalAI\remote-access-private\routing-secrets.json
python scripts/run_dell_agent.py $taskRelease --check
```

For an approved candidate run, `python scripts/run_dell_agent.py $taskRelease`
verifies the release, removes inherited listener, environment, `Auth`, `Mcp`,
`Plugins`, `Proxy`, `Kestrel` and `Database` overrides in every form .NET reads (`Section:Key`,
`Section__Key`, or either with a `DOTNET_` or `ASPNETCORE_` prefix), removes the Heystack
hub's `HEYSTACK_DATA_DIR` (it and `Database:Path` would each move the database out of
`runtime`), and starts that isolated host in the foreground, with `runtime` as its content root and
`release\wwwroot` as its web root. Before each start it copies the verified settings to
`runtime\appsettings.json` and passes the credentials as environment variables, which
outrank the settings files and, unlike arguments, are not visible to other users.
Ctrl+C stops the owned candidate. The log and the SQLite database stay in `runtime`.
This is not a boot task.

Both the run and `--check` first compare every file in `release` with `release.json`,
and a missing, extra or changed file stops the launcher before anything starts.
`runtime` must hold `credentials.json` with exactly the staged keys, none empty;
`client-key.txt` is not needed. The manifest must cover `ToolGateway.Host.dll` and
`appsettings.json`; without the staged file the host would fall back to code defaults
that enable OpenCli with a checkout in the user's profile. Neither folder may contain
an `appsettings.*.json` file, which the host would layer over the staged settings. The
listener is the hashed `Urls` value, which must be on `http://127.0.0.1` and a port
staging allows (1024-65535, none of 3000, 5123, 5234, 8080 or 11434); `release.json`
may only repeat it. The staged configuration may define no Kestrel settings in any key
form, because Kestrel endpoints replace `--urls`, and no `Database` settings, which
staging drops from the template.
As defense in depth, the launch also passes the isolation settings as command-line
configuration, which outranks every file and environment variable: the listener,
`Database:Path` set to `runtime\toolgateway.db`,
`Enabled` of each staged plugin (only ToolAgent on), each plugin's own start switch
(`DaemonAutoStart` for OpenCli and JobSpy, `AutoStart` for FlareSolverr,
`ContainerAutoStart` for JobOps and RxResume; only switches a plugin has, because
ToolAgent fails on unknown settings), the staged `Auth` profile, and an empty
`Auth:Jwt:Authority`, which keeps JWT bearer off.

In another terminal, first check authentication/models without generating:

```powershell
python scripts/verify_remote_agent.py --base-url http://127.0.0.1:5235/v1 --token-file "$taskRelease\runtime\client-key.txt"
```

Check active Ollama requests and context before scheduling generation. Add `--generate`
to execute two real tool loops, one JSON and one SSE; add `--model dell-qwen` to select
Qwen. The verifier requires a successful tool trace, at least two inference calls and
a nonempty final answer from the requested model: both the JSON and SSE responses must
name that model, carry exactly one choice (index 0) and finish with `stop`, so a
generation cut off by its length limit or a content filter fails. Trace fields must have the agent's types (an integer inference
count, string tool names and boolean error flags), and executed tools must have valid
gateway tool names before they are counted or reported. It rejects missing/wrong
tokens, malformed/truncated SSE, a model list, completion or stream chunk that carries
an `error` (a failed model list also stops generation), and results that only describe
a tool without executing it. Each response must use the media type that was asked for:
`application/json` for `/models` and the JSON completion, `text/event-stream` for the
streaming call (parameters such as `charset` are allowed). SSE must arrive as
complete `data:` events separated by blank lines and end with exactly one `[DONE]`;
keep-alive comments are allowed. Every chunk must carry the same completion `id` and
exactly one choice, index 0, whose `delta` is an object with text or no `content`, and
only the final chunk may carry the finish reason, so an answer is never assembled from
different completions or choices or from malformed deltas. Redirects are
disabled.
Optional `--report <new-file>` writes token-free status, timing and tool names, and
`uses_https` from the base URL's parsed scheme (so `HTTPS://` counts); it does not log
prompts, outputs or tool arguments. The verifier creates that file before its
first request, so an existing file or a missing folder stops it at once instead of
after the generations, and it prints the result before writing the report. A connection or HTTP protocol failure, such
as a chunked response cut off mid-chunk or a body shorter than its `Content-Length`,
still prints and writes a failure report that names only the error type. Default socket timeout is 960 seconds;
the agent has a 900-second total deadline and 600 seconds per completion.

## Public activation and rollback gate

Activation is a separate operational step after reviewing the PR stack. Do not replace
the existing 443 WebUI route, 8443 router route or 10000 Kanban route. A candidate route
can use a dedicated `/agent` path on the existing 8443 Funnel listener. The locally
installed Tailscale CLI supports `--set-path`; confirm its path stripping and inspect
the saved routing configuration before applying it. The proposed client base is
`https://joels-dell7720.tail85d2f2.ts.net:8443/agent/v1`; it is **not yet verified live**.

Before activation, record existing Funnel settings and the candidate revision, check
the chosen port, and verify the new process uses only its candidate content root.
Keep `Auth:Enabled=true` and `TrustLoopbackForInternal=false` behind the public proxy.
The client key has only `chat`; it must fail on administration and direct tool APIs.
Do not publish an admin credential, raw Ollama, or the original ToolGateway dashboard.

After activation, run the verifier from another PC against the HTTPS base with
`--generate` for each exposed model, then verify client disconnect, error behavior,
and that existing browser/router/Kanban routes still work. Record the revision,
effective configuration, public test report, first-load vs warm timings and startup
arrangement. Local tests and prior client-orchestrated Qwen/MCP checks do not replace
this public acceptance test. A supervised run is not evidence of boot availability.

Rollback removes only the new `/agent` routing entry, stops the owned candidate and
restores its saved route/task settings. Existing services remain the rollback path;
do not reset all Funnel routes or overwrite their installation directories. Keep the
candidate files for inspection. The Dell's unsupported Windows 11 23H2 status remains
a separate long-term public-server readiness issue.
