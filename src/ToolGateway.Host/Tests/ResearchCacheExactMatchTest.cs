using System.Diagnostics;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Data;
using ToolGateway.Host.Services;
using ToolGateway.Plugins.SelfImprover;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Host.Tests;

/// <summary>
/// A model-summary request reuses its unexpired exact cache entry even when newer entries whose queries only contain
/// the same text outnumber the lookup limit, and never serves those other entries. Uses the real
/// <see cref="SelfImproverDataService"/> on an isolated in-memory SQLite database and an inference stand-in on 127.0.0.1.
/// </summary>
public sealed class ResearchCacheExactMatchTest : IPluginTest<SelfImproverPlugin>
{
    public string TestName => "research-cache-exact-match";
    public string PluginName => "self-improver";
    public string Description => "An exact cached summary is found even behind five newer entries that only contain the query";
    public TestCategory Category => TestCategory.Integration;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        void Check(bool value, string message) { if (!value) errors.Add(message); }

        // Isolated database: the gateway's own database is not touched.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var factory = new InMemoryResearchDbFactory(new DbContextOptionsBuilder<ToolGatewayDbContext>().UseSqlite(connection).Options);
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync(ct);
            var now = DateTime.UtcNow;
            db.ResearchResults.Add(Entry("Kubernetes autoscaling", "model_summary", "Exact cached summary", now.AddHours(-2), now.AddHours(22)));
            for (var i = 1; i <= 5; i++)
                db.ResearchResults.Add(Entry($"Kubernetes autoscaling part {i}", "model_summary", $"Unrelated summary {i}", now.AddMinutes(-i), now.AddHours(23)));
            // The same query from another source, and an expired generated entry: neither may be served.
            db.ResearchResults.Add(Entry("Kubernetes autoscaling", "web", "Other source", now, now.AddHours(23)));
            db.ResearchResults.Add(Entry("Kubernetes autoscaling", "model_summary", "Expired summary", now.AddDays(-2), now.AddHours(-1)));
            await db.SaveChangesAsync(ct);
        }

        // Inference stand-in: counts calls, so a cache miss shows without any real model.
        var calls = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>());
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapPost("/v1/chat/completions", () =>
        {
            Interlocked.Increment(ref calls);
            return Results.Text("""{"choices":[{"message":{"content":"Fresh summary"}}],"usage":{"total_tokens":5}}""", "application/json");
        });
        await app.StartAsync(ct);
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var service = new SelfImproverService(NullLogger<SelfImproverService>.Instance,
                Options.Create(new SelfImproverConfig { Enabled = true, ZeroRouterUrl = address }), new SelfImproverDataService(factory));

            var hit = await service.ResearchAsync(new ResearchRequest("kubernetes Autoscaling", null), ct);
            Check(hit.FromCache && calls == 0 && await CountAsync(factory, ct) == 8,
                $"The exact cached entry behind five newer partial matches was missed (fromCache={hit.FromCache}, inference calls={calls})");
            Check(!hit.FromCache || hit.Results.Count == 1 && hit.Results[0].ResultSummary == "Exact cached summary" && hit.Summary == "Exact cached summary",
                $"The cache served other entries: [{string.Join(" | ", hit.Results.Select(r => r.ResultSummary))}]");

            // Text that only appears inside cached queries is not an exact match: it is generated and cached.
            var callsBefore = calls;
            var stored = await CountAsync(factory, ct);
            var partial = await service.ResearchAsync(new ResearchRequest("Kubernetes", null), ct);
            Check(!partial.FromCache && partial.Summary == "Fresh summary" && calls == callsBefore + 1 && await CountAsync(factory, ct) == stored + 1,
                $"A query that only partially matches was served from the cache, or not generated and cached (fromCache={partial.FromCache})");
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
        }

        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Exact cached summaries are found before the lookup limit applies" : string.Join("; ", errors),
            sw.Elapsed, null);
    }

    private static ResearchResultEntity Entry(string query, string source, string summary, DateTime created, DateTime expires) =>
        new() { Query = query, Source = source, ResultSummary = summary, Relevance = 1.0, CreatedAt = created, ExpiresAt = expires };

    private static async Task<int> CountAsync(IDbContextFactory<ToolGatewayDbContext> factory, CancellationToken ct)
    {
        await using var db = factory.CreateDbContext();
        return await db.ResearchResults.CountAsync(ct);
    }
}

/// <summary>Creates contexts over one open in-memory SQLite connection, for tests only.</summary>
internal sealed class InMemoryResearchDbFactory(DbContextOptions<ToolGatewayDbContext> options) : IDbContextFactory<ToolGatewayDbContext>
{
    public ToolGatewayDbContext CreateDbContext() => new(options);
}
