namespace ToolGateway.Plugins.ResumeMatcherAI.Models;

/// <summary>
/// Request to improve a resume to better match a job description.
/// </summary>
/// <param name="ResumeText">The full text of the resume to improve.</param>
/// <param name="JobDescription">The full text of the target job description.</param>
/// <param name="FocusArea">Optional area to focus improvements on (e.g., "technical skills", "experience"). When null, improves all areas.</param>
/// <param name="Model">Optional model override. When null, uses the configured default.</param>
public sealed record ImproveRequest(string ResumeText, string JobDescription, string? FocusArea, string? Model);
