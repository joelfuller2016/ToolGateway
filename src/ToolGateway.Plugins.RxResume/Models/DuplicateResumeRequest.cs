using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.RxResume.Models;

/// <summary>
/// Request to duplicate an existing resume.
/// </summary>
public sealed class DuplicateResumeRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("slug")]
    public string? Slug { get; set; }

    [JsonPropertyName("tags")]
    public List<string>? Tags { get; set; }
}
