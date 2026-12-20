using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;
using ToolGateway.Plugins.SelfImprover;
using ToolGateway.Plugins.ToolAgent;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Runs <see cref="McpResearchSourceRetriever"/> through a real MCP client and the shared <see cref="ToolRegistry"/>
/// against an MCP server the test starts on 127.0.0.1, whose fetch tool returns canned content for test URLs
/// (nothing is fetched). A result that holds only placeholders for omitted non-text content is a failed retrieval.
/// </summary>
public sealed class ResearchSourceRetrievalTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-source-retrieval";
    public string PluginName => "self-improver";
    public string Description => "Fetch results with no text from the source are failed retrievals, not evidence";
    public TestCategory Category => TestCategory.Integration;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>());
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddMcpServer()
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools([McpServerTool.Create((string url, int max_length) => CannedFetch(url),
                new McpServerToolCreateOptions { Name = "fetch", Description = "Returns canned content for test URLs" })]);
        await using var app = builder.Build();
        app.MapMcp("/mcp");
        await app.StartAsync(ct);
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            await using var registry = new ToolRegistry(Options.Create(new ToolAgentConfig
            {
                McpServers = [new McpServerConfig { Name = "fetch", Transport = McpTransportKind.Http, Url = $"{address}/mcp" }]
            }), NullLoggerFactory.Instance);
            var agent = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
            await agent.InitializeAsync(new ToolAgentConfig(), ct);
            var retriever = new McpResearchSourceRetriever(registry, agent,
                Options.Create(new SelfImproverConfig { MaxResearchSources = 8 }));

            // Content null means the retrieval must fail; otherwise the document must hold that text.
            var cases = new (string Url, string? Content)[]
            {
                ("https://example.test/text", "Measured value: 42"),
                ("https://example.test/mixed", "Caption: measured value 42"),
                ("https://example.test/structured", """{"value":42}"""),
                ("https://example.test/image", null),
                ("https://example.test/audio", null),
                ("https://example.test/image-and-audio", null),
                ("https://example.test/blank", null),
                ("https://example.test/error", null)
            };
            var documents = await retriever.RetrieveAsync(cases.Select(c => c.Url).ToList(), ct);
            if (documents.Count != cases.Length)
                errors.Add($"Expected {cases.Length} documents, got {documents.Count}");

            foreach (var (url, content) in cases)
            {
                var document = documents.FirstOrDefault(d => d.Url == url);
                if (document is null)
                    errors.Add($"{url}: no document returned");
                else if (content is null && (document.Error is null || document.Content is not null))
                    errors.Add($"{url}: counted as evidence ('{document.Content}') instead of a failed retrieval");
                else if (content is not null && (document.Error is not null || document.Content?.Contains(content, StringComparison.Ordinal) != true))
                    errors.Add($"{url}: expected evidence containing '{content}', got error={document.Error} content='{document.Content}'");
            }
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
        }

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Only fetch results with source text count as retrieved evidence" : string.Join("; ", errors),
            sw.Elapsed, null);
    }

    private static CallToolResult CannedFetch(string url) => url switch
    {
        "https://example.test/text" => new() { Content = [new TextContentBlock { Text = "Measured value: 42" }] },
        "https://example.test/mixed" => new() { Content = [new TextContentBlock { Text = "Caption: measured value 42" }, Image()] },
        "https://example.test/structured" => new()
        {
            Content = [],
            StructuredContent = JsonSerializer.Deserialize<JsonElement>("""{"value":42}""")
        },
        "https://example.test/image" => new() { Content = [Image()] },
        "https://example.test/audio" => new() { Content = [Audio()] },
        "https://example.test/image-and-audio" => new() { Content = [Image(), Audio()] },
        "https://example.test/blank" => new() { Content = [new TextContentBlock { Text = "   " }] },
        _ => new() { IsError = true, Content = [new TextContentBlock { Text = "upstream refused the request" }] }
    };

    private static ImageContentBlock Image() => new() { Data = "iVBORw0KGgo="u8.ToArray(), MimeType = "image/png" };

    private static AudioContentBlock Audio() => new() { Data = "UklGRg=="u8.ToArray(), MimeType = "audio/wav" };
}
