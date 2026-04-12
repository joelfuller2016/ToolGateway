using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.RxResume.Models;

/// <summary>
/// View and download statistics for a resume.
/// </summary>
public sealed class ResumeStatistics
{
    [JsonPropertyName("isPublic")]
    public bool IsPublic { get; set; }

    [JsonPropertyName("views")]
    public int Views { get; set; }

    [JsonPropertyName("downloads")]
    public int Downloads { get; set; }

    [JsonPropertyName("lastViewedAt")]
    public string? LastViewedAt { get; set; }

    [JsonPropertyName("lastDownloadedAt")]
    public string? LastDownloadedAt { get; set; }
}
