using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Runs the <c>generate-api-key</c> command in-process and checks that the printed key matches
/// the printed configuration entry, and that invalid arguments are rejected.
/// </summary>
public sealed class ApiKeyCommandTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-generate-api-key-command";
    public string Description => "Mints a key via the CLI command and validates output, hashing, expiry, and argument errors";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        Check(ApiKeyCommand.IsInvocation(["generate-api-key"]), "Command name not recognized");
        Check(!ApiKeyCommand.IsInvocation(["--urls", "http://localhost:5234"]), "Normal host args treated as the command");
        Check(!ApiKeyCommand.IsInvocation([]), "Empty args treated as the command");

        // Success path with a fixed clock
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = ApiKeyCommand.Run(
            ["generate-api-key", "--name", "workstation", "--scopes", "chat, tools.invoke,chat", "--expires-days", "30"],
            output, error, clock);

        Check(exit == 0, $"Valid invocation exited with {exit}: {error}");
        var lines = output.ToString().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var key = lines.FirstOrDefault(l => l.StartsWith(ApiKeyHasher.KeyPrefix, StringComparison.Ordinal));
        Check(key is not null, "Output did not contain a tgk_ key");

        var jsonStart = output.ToString().IndexOf('{');
        if (key is not null && jsonStart >= 0)
        {
            var entry = JsonSerializer.Deserialize<ApiKeyEntry>(output.ToString()[jsonStart..]);
            Check(entry is not null, "Printed entry is not valid ApiKeyEntry JSON");
            if (entry is not null)
            {
                Check(entry.Name == "workstation", $"Entry name was '{entry.Name}'");
                Check(ApiKeyHasher.Verify(key, entry.KeyHash), "Printed hash does not verify the printed key");
                Check(entry.Scopes.SequenceEqual(["chat", "tools.invoke"]), $"Scopes were [{string.Join(",", entry.Scopes)}]");
                Check(entry.ExpiresAt == clock.GetUtcNow().AddDays(30), $"ExpiresAt was {entry.ExpiresAt}");
                Check(GatewayAuthExtensions.Validate(new GatewayAuthOptions { ApiKeys = [entry] }).Count == 0,
                    "Printed entry fails configuration validation");
            }
        }
        else
        {
            errors.Add("Output did not contain a JSON entry");
        }

        // Failure paths
        Check(ApiKeyCommand.Run(["generate-api-key", "--scopes", "chat"], new StringWriter(), new StringWriter()) == 2,
            "Missing --name was accepted");
        Check(ApiKeyCommand.Run(["generate-api-key", "--name", "x"], new StringWriter(), new StringWriter()) == 2,
            "Missing --scopes was accepted");
        var badScopeError = new StringWriter();
        Check(ApiKeyCommand.Run(["generate-api-key", "--name", "x", "--scopes", "chat,superuser"], new StringWriter(), badScopeError) == 2,
            "Unknown scope was accepted");
        Check(badScopeError.ToString().Contains("superuser", StringComparison.Ordinal), "Unknown scope not named in error output");
        Check(ApiKeyCommand.Run(["generate-api-key", "--name", "x", "--scopes", "chat", "--expires-days", "0"], new StringWriter(), new StringWriter()) == 2,
            "--expires-days 0 was accepted");
        Check(ApiKeyCommand.Run(["generate-api-key", "--name", "x", "--scopes", "chat", "--expires-days", "-5"], new StringWriter(), new StringWriter()) == 2,
            "Negative --expires-days was accepted");

        // Expiry boundaries: 1 and 3650 are valid; 3651, non-numeric, and fractional values are not.
        foreach (var (value, expectedExit) in new[] { ("1", 0), ("3650", 0), ("3651", 2), ("abc", 2), ("1.5", 2), ("+7", 2) })
        {
            var boundaryOutput = new StringWriter();
            var actual = ApiKeyCommand.Run(
                ["generate-api-key", "--name", "x", "--scopes", "chat", "--expires-days", value],
                boundaryOutput, new StringWriter(), clock);
            Check(actual == expectedExit, $"--expires-days {value} exited {actual}, expected {expectedExit}");
            if (expectedExit == 0 && actual == 0)
            {
                var start = boundaryOutput.ToString().IndexOf('{');
                var parsed = start >= 0 ? JsonSerializer.Deserialize<ApiKeyEntry>(boundaryOutput.ToString()[start..]) : null;
                Check(parsed?.ExpiresAt == clock.GetUtcNow().AddDays(int.Parse(value)),
                    $"--expires-days {value} produced ExpiresAt {parsed?.ExpiresAt}");
            }
        }
        Check(ApiKeyCommand.Run(["generate-api-key", "--name"], new StringWriter(), new StringWriter()) == 2,
            "Dangling --name was accepted");

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "generate-api-key produces a verifiable, valid configuration entry" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
