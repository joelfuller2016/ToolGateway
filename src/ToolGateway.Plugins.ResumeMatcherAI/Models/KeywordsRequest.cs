namespace ToolGateway.Plugins.ResumeMatcherAI.Models;

/// <summary>
/// Request to extract ATS keywords from a job description.
/// </summary>
/// <param name="JobDescription">The full text of the job description to analyze.</param>
/// <param name="Model">Optional model override. When null, uses the configured default.</param>
public sealed record KeywordsRequest(string JobDescription, string? Model);
