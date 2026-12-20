using System.Diagnostics;
using ModelContextProtocol.Protocol;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Verifies tool name qualification, MCP filtering and content rendering, and configuration validation.
/// </summary>
public sealed class ToolNamingAndConfigTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "tool-naming-and-config";
    public string Description => "Checks OpenAI-safe tool names, include/exclude filters, MCP content rendering, and config validation";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => ToolAgentPlugin.PluginName;

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        // --- Naming -----------------------------------------------------------
        Check(ToolNaming.Qualify("github", "search_code") == "github__search_code", "Simple name not qualified as source__tool");

        // A name that needs sanitizing keeps its readable form plus a hash of the original, so it never equals
        // (and can never take over) the plain name of another tool.
        var sanitized = ToolNaming.Qualify("fs", "read file.v2");
        Check(sanitized.StartsWith("fs__read_file_v2_", StringComparison.Ordinal) && sanitized.Length == "fs__read_file_v2_".Length + 8 &&
              ToolNaming.IsValid(sanitized), $"Sanitized name did not get an identity hash: '{sanitized}'");
        Check(sanitized == ToolNaming.Qualify("fs", "read file.v2"), "Sanitized name is not stable");
        Check(sanitized != ToolNaming.Qualify("fs", "read.file v2"), "Two originals that sanitize alike got the same name");
        Check(ToolNaming.Qualify("fs", "read_file_v2") == "fs__read_file_v2", "An already-valid name was given a hash suffix");

        // A valid name shaped like a hashed one is hashed as well, so plain and hashed names can never meet.
        var hashedLooking = ToolNaming.Qualify("fs", "read_0b034e9d");
        Check(hashedLooking.StartsWith("fs__read_0b034e9d_", StringComparison.Ordinal) && ToolNaming.IsValid(hashedLooking),
            $"A plain name ending like a hash suffix kept its plain form: '{hashedLooking}'");
        Check(ToolNaming.Qualify("fs", "read_0B034E9D") == "fs__read_0B034E9D", "Uppercase hex (which hashes never use) was hashed");
        Check(ToolNaming.Qualify("fs", "0b034e9d") == "fs__0b034e9d", "A tool name of 8 hex digits without an underscore was hashed");

        var longName = ToolNaming.Qualify("server", new string('a', 100));
        Check(longName.Length == ToolNaming.MaxLength && ToolNaming.IsValid(longName), $"Long name not shortened to 64 valid chars ({longName.Length})");
        Check(longName == ToolNaming.Qualify("server", new string('a', 100)), "Long name shortening is not stable");
        Check(longName != ToolNaming.Qualify("server", new string('a', 99) + "b"), "Different long names collided after shortening");
        var longDotted = ToolNaming.Qualify("server", new string('a', 100) + ".x");
        Check(longDotted.Length == ToolNaming.MaxLength && ToolNaming.IsValid(longDotted) && longDotted != longName,
            $"Long sanitized name is not a distinct 64-char valid name ('{longDotted}')");

        Check(!ToolNaming.IsValid(""), "Empty name reported valid");
        Check(!ToolNaming.IsValid(new string('a', 65)), "65-char name reported valid");
        Check(!ToolNaming.IsValid("has space"), "Name with a space reported valid");

        // --- MCP filtering ----------------------------------------------------
        var all = new[] { "read", "write", "delete" };
        Check(McpToolSource.FilterToolNames(all, [], []).SetEquals(all), "Empty filters removed tools");
        Check(McpToolSource.FilterToolNames(all, ["read", "missing"], []).SetEquals(["read"]), "IncludeTools not applied");
        Check(McpToolSource.FilterToolNames(all, [], ["delete"]).SetEquals(["read", "write"]), "ExcludeTools not applied");
        Check(McpToolSource.FilterToolNames(all, ["Read"], []).Count == 0, "Filtering is not case-sensitive");

        // --- MCP content rendering -------------------------------------------
        var mixed = new CallToolResult
        {
            Content =
            [
                new TextContentBlock { Text = "line one" },
                new ImageContentBlock { Data = "iVBORw0KGgo="u8.ToArray(), MimeType = "image/png" },
                new TextContentBlock { Text = "line two" }
            ]
        };
        var rendered = McpToolSource.RenderContent(mixed);
        Check(rendered.StartsWith("line one\n[", StringComparison.Ordinal) && rendered.EndsWith("]\nline two", StringComparison.Ordinal) &&
              !rendered.Contains("iVBOR", StringComparison.Ordinal),
            $"Content blocks rendered incorrectly: '{rendered}'");

        var structuredOnly = new CallToolResult
        {
            Content = [],
            StructuredContent = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>("""{"temperature":21}""")
        };
        Check(McpToolSource.RenderContent(structuredOnly) == """{"temperature":21}""",
            $"StructuredContent fallback was not rendered: '{McpToolSource.RenderContent(structuredOnly)}'");
        Check(McpToolSource.RenderContent(new CallToolResult { Content = [] }) == string.Empty,
            "Empty result did not render an empty string");

        // Non-text blocks alone do not hide the structured result, and binary data is still never inlined.
        var temperature = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>("""{"temperature":21}""");
        var imageWithData = McpToolSource.RenderContent(new CallToolResult
        {
            Content = [new ImageContentBlock { Data = "iVBORw0KGgo="u8.ToArray(), MimeType = "image/png" }],
            StructuredContent = temperature
        });
        Check(imageWithData == "[image content omitted]\n{\"temperature\":21}",
            $"Image plus structured content lost the structured result or inlined the image: '{imageWithData}'");
        var blankWithData = McpToolSource.RenderContent(new CallToolResult
        {
            Content = [new TextContentBlock { Text = " " }],
            StructuredContent = temperature
        });
        Check(blankWithData.EndsWith("{\"temperature\":21}", StringComparison.Ordinal),
            $"Blank text hid the structured result: '{blankWithData}'");
        var textWithData = McpToolSource.RenderContent(new CallToolResult
        {
            Content = [new TextContentBlock { Text = "21 degrees" }],
            StructuredContent = temperature
        });
        Check(textWithData == "21 degrees", $"Structured content was repeated next to the text that carries it: '{textWithData}'");

        // --- Config validation ------------------------------------------------
        var valid = new ToolAgentConfig
        {
            McpServers =
            [
                new McpServerConfig { Name = "time", Command = "mcp-server-time" },
                new McpServerConfig { Name = "remote-gh", Transport = McpTransportKind.Http, Url = "https://api.githubcopilot.com/mcp/" },
                new McpServerConfig { Name = "local-v4", Transport = McpTransportKind.Http, Url = "http://127.0.0.1:8000/mcp" },
                new McpServerConfig { Name = "local-name", Transport = McpTransportKind.Http, Url = "http://localhost:8000/mcp" },
                new McpServerConfig { Name = "local-v6", Transport = McpTransportKind.Http, Url = "http://[::1]:8000/mcp" }
            ]
        };
        Check(ToolAgentConfigValidator.Validate(valid).Count == 0,
            $"Valid config reported errors: {string.Join("; ", ToolAgentConfigValidator.Validate(valid))}");

        var invalid = ToolAgentConfigValidator.Validate(new ToolAgentConfig
        {
            ToolCallTimeoutSeconds = 0,
            MaxResultChars = 10,
            HealthCheckTimeoutSeconds = 31,
            McpServers =
            [
                new McpServerConfig { Name = "dup", Command = "a" },
                new McpServerConfig { Name = "DUP", Command = "b" },
                new McpServerConfig { Name = "bad name!", Command = "c" },
                new McpServerConfig { Name = "nocmd" },
                new McpServerConfig { Name = "badurl", Transport = McpTransportKind.Http, Url = "file:///etc/passwd" },
                new McpServerConfig { Name = "both", Command = "d", IncludeTools = ["x"], ExcludeTools = ["y"] }
            ]
        });
        Check(invalid.Any(e => e.Contains("ToolCallTimeoutSeconds", StringComparison.Ordinal)), "Timeout range not validated");
        Check(invalid.Any(e => e.Contains("MaxResultChars", StringComparison.Ordinal)), "MaxResultChars range not validated");
        Check(invalid.Any(e => e.Contains("HealthCheckTimeoutSeconds 31", StringComparison.Ordinal)), "HealthCheckTimeoutSeconds upper bound not validated");
        Check(ToolAgentConfigValidator.Validate(new ToolAgentConfig { HealthCheckTimeoutSeconds = 0 })
                .Any(e => e.Contains("HealthCheckTimeoutSeconds 0", StringComparison.Ordinal)),
            "HealthCheckTimeoutSeconds lower bound not validated");
        Check(invalid.Any(e => e.Contains("duplicate server name", StringComparison.Ordinal)), "Duplicate server name not reported");
        Check(invalid.Any(e => e.Contains("'bad name!'", StringComparison.Ordinal)), "Invalid server name not reported");
        Check(invalid.Any(e => e.Contains("Command is required", StringComparison.Ordinal)), "Missing stdio command not reported");
        Check(invalid.Any(e => e.Contains("'badurl'", StringComparison.Ordinal) && e.Contains("https", StringComparison.Ordinal)),
            "Non-http URL not reported");

        var remoteHttp = ToolAgentConfigValidator.Validate(new ToolAgentConfig
        {
            McpServers =
            [
                new McpServerConfig { Name = "lan", Transport = McpTransportKind.Http, Url = "http://192.168.1.20:8000/mcp" },
                new McpServerConfig { Name = "public", Transport = McpTransportKind.Http, Url = "http://mcp.example.com/mcp" }
            ]
        });
        Check(remoteHttp.Count == 2 && remoteHttp.All(e => e.Contains("loopback", StringComparison.Ordinal)),
            $"Non-loopback http URLs were not rejected: {string.Join("; ", remoteHttp)}");
        Check(invalid.Any(e => e.Contains("not both", StringComparison.Ordinal)), "Include+Exclude conflict not reported");

        var edgeCases = ToolAgentConfigValidator.Validate(new ToolAgentConfig
        {
            McpServers =
            [
                null!,
                new McpServerConfig { Name = "bad name!", Enabled = false },
                new McpServerConfig { Name = "weird", Command = "x", Transport = (McpTransportKind)99 }
            ]
        });
        Check(edgeCases.Any(e => e.Contains("McpServers[0]: entry is empty", StringComparison.Ordinal)), "Null server entry not reported");
        Check(!edgeCases.Any(e => e.Contains("bad name!", StringComparison.Ordinal)), "A disabled server was validated");
        Check(edgeCases.Any(e => e.Contains("unsupported transport value 99", StringComparison.Ordinal)), "Undefined transport value not rejected");
        Check(edgeCases.Count == 2, $"Expected exactly 2 edge-case errors, got {edgeCases.Count}: {string.Join("; ", edgeCases)}");

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Naming, filtering, rendering, and validation behave correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
