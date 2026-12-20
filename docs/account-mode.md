# Account workers and the shared web interface

Use the account portal in [ZeroRouter](https://github.com/joelfuller2016/ZeroRouter) for registration, sign-in, the owner account dropdown, and the web interface for both applications. This host is the private backend for that portal. Both repositories' `codex/account-databases` changes are required.

The portal creates a separate `toolgateway.sqlite` for every account and starts a separate ToolGateway process for it. Each process has its own EF Core database, singleton caches, data-protection key ring, and private HTTP access key. There is no request header, query parameter, or UI circuit that changes its database. The portal authorizes the account before forwarding a request; regular accounts can only select themselves. Only the pre-created owner's browser session can select another account.

## Build and integration

```powershell
dotnet publish src\ToolGateway.Host\ToolGateway.Host.csproj -c Release -o artifacts\account-host
$env:TOOLGATEWAY_ASSEMBLY = (Resolve-Path artifacts\account-host\ToolGateway.Host.dll).Path
python tests\test_account_mode.py
```

Set that same absolute DLL path as `TOOLGATEWAY_ASSEMBLY` when starting the ZeroRouter portal. Its [account setup guide](https://github.com/joelfuller2016/ZeroRouter/blob/codex/account-databases/docs/account-portal.md) contains owner setup, HTTPS configuration, and end-to-end tests. Do not publish the worker ports themselves.

The portal supplies these private process variables; public callers must never choose them:

| Variable | Meaning |
| --- | --- |
| `TOOLGATEWAY_ACCOUNT_ID` | Canonical account UUID |
| `TOOLGATEWAY_ACCOUNT_DIRECTORY` | Absolute private directory whose final component is that UUID |
| `TOOLGATEWAY_ACCOUNT_KEY` | Random per-process key, at least 32 characters, written as an RFC 6750 bearer token: `A-Z`, `a-z`, `0-9` and `-._~+/`, then optional `=` padding |

All three are required together. Invalid or partial configuration fails startup. With none set, the existing single-user host behavior remains available. Account mode overrides inherited app settings and binds an ephemeral port on `127.0.0.1`. Readiness is reported as `ACCOUNT_READY {"accountId":"...","port":12345}`; no access key is logged. Every HTTP route requires that worker's private bearer key, including health and MCP. Requests with another account's key return 401. Gateway authentication (the host's `Auth` settings, described in the app documentation) stays on in every worker as a second check of the same key: a worker inherits no API keys or OAuth settings and trusts no loopback caller, so its worker key, accepted as the account portal, is the only credential either check accepts. On `/mcp`, which gateway authorization exempts, the MCP key check is that second check: a worker's `Mcp:ApiKey` is its worker key.

## Account-mode capabilities

The portal supports plugin discovery and instructions, account settings, saved connection configurations, and the three read-only MCP tools (`gateway_status`, `gateway_plugins`, `gateway_instructions`). Settings and connections are persisted only in the selected account's database. Setting keys and connection names must stay addressable through the worker's route filter. A name that contains `/`, `\`, `%`, `?`, `#`, a space or a control character (the portal forwards decoded paths), that is `.` or `..`, or that is longer than 4,096 bytes once URL-encoded, is rejected with 400 when saved, and so is the setting key `categories` in any letter case, which is a route of its own. Connection names are matched ignoring letter case, so a second spelling of a saved name (`work` beside `Work`) is rejected too, and a delete in any letter case removes the saved connection. A database the worker opens, such as one copied in by the portal's owner import, must follow the same rules: otherwise the worker refuses to start and reports how many names break which rule, never the names themselves. Rename or delete those rows with the single-user host or a SQLite tool, then start the worker again.

Account mode disables plugin startup, hosted daemons, host shutdown callbacks, host file scanning, program execution, updates, test runners, proxy forwarding, and Blazor circuits. Saved connections are forced to `Enabled=false`, and connections already stored in the database, as after an owner import, are disabled when the worker opens it. Only `/health/live` is allowed: `/health`, `/health/ready` and `/health/plugins` would run host dependency probes in legacy mode and are denied. Those probes are also omitted from account-mode service registration. Category-filtered instructions are allowed for `Setup`, `Usage`, `Configuration`, `Troubleshooting`, and `Api`. The original Blazor components have broad host access through injected services, so their UI is not part of the public account surface. A new explicit route must be reviewed and allowed at both the portal and the worker before it is reachable.

These are application access controls, not an operating-system sandbox. The service identity and host administrators remain trusted. Running arbitrary tools for unrelated public users requires separate OS identities or containers/VMs, restricted mounts, and network policies before those tools can be exposed. Protect the parent account directory and backups with OS permissions; never serve SQLite files, logs, or data-protection keys over HTTP.

The independent Python test starts two real published hosts, checks authentication and forbidden routes, writes different values to both databases concurrently, rejects inherited host configuration, checks that saved names can be read and deleted again, opens a seeded database as an owner import would, calls MCP, and verifies persistence after restart. ZeroRouter additionally tests account login, owner selection, CSRF, API-key ownership/revocation, and browser switching.
