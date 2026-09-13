# Integrating the deployed MCP surface

Issue #101 combines the preserved runtime changes from `b49a7c9` with the
authentication, registry and agent stack (#97, #98, #99). The ownership decision
in #100 supplies the component boundaries.

Merge the existing stack in order, then the ownership and runtime integration
PRs. Until merged, each branch remains a candidate. Reviewed `master` is the
authoritative release source. Preserve both independent clones and all active
linked worktrees; publish an explicit full commit SHA into a new release
directory instead of replacing source directories.

The three deployed `/mcp` tools retain their names, schemas and read-only
behavior. An explicit `gateway-mcp` policy validates the existing MCP credential.
This avoids the failure caused by combining the old key-checking middleware with
the new fallback policy: a valid legacy MCP key would pass the first check and
then fail as an unrecognized gateway admin key. The MCP credential now
authenticates only that surface and cannot access admin, chat or operational
tools. It is captured at startup; rotation requires restarting the host.

The separate `/v1/tools` catalog remains the operational registry. Its tool names
use the configured server prefix; do not advertise `gateway_plugins` or
`gateway_instructions` as executable search, filesystem or memory operations.

Build and test in an isolated directory with new data and random test credentials.
Run the `gateway` suite, tool-registry and agent unit/HTTP tests, plus a real MCP
initialize/list request. The tests must check absent, wrong and correct MCP
credentials, ensure MCP credentials cannot grant admin/chat access, and retain
gateway API-key/scope checks. Live-model verification is a separate opt-in step.

For release preparation, record the full SHA and `dotnet --info`, publish into a
new directory, and retain the current `LocalAI/routing/toolgateway` release and
protected configuration. Keep the service on `127.0.0.1:5234`. Disable both plugin
initialization and hosted-daemon/container autostart when staging an idle host.
Drain active requests before a scheduled cutover. Roll back by restoring the
supervisor's previous release path and matching configuration/data backup.
