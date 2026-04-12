using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.RxResume.Models;

/// <summary>
/// Result from exporting a resume as PDF.
/// </summary>
public sealed class PdfExportResult
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = "";
}
