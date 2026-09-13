namespace ToolGateway.Contracts;

/// <summary>Retrieves evidence through the configured shared tool catalog, without model-generated references.</summary>
public interface IResearchSourceRetriever
{
    /// <summary>Retrieves each requested URL or returns a stable failure code for it; propagates caller cancellation.</summary>
    /// <param name="urls">Explicit source URLs selected by the caller.</param>
    /// <param name="ct">Cancellation for the complete retrieval operation.</param>
    Task<IReadOnlyList<RetrievedResearchDocument>> RetrieveAsync(IReadOnlyList<string> urls, CancellationToken ct);
}

/// <summary>Evidence returned by a source tool, including failed retrievals.</summary>
/// <param name="Url">The requested source URL.</param>
/// <param name="Content">Retrieved source text, or null on failure.</param>
/// <param name="RetrievedAt">Time the retrieval attempt completed.</param>
/// <param name="Error">Stable failure code, or null on success.</param>
public sealed record RetrievedResearchDocument(string Url, string? Content, DateTimeOffset RetrievedAt, string? Error);
