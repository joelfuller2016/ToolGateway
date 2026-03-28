namespace ToolGateway.Plugins.ResumeMatcherAI.Models;

/// <summary>
/// Request to score a resume against a job description.
/// </summary>
/// <param name="ResumeText">The full text of the resume to evaluate.</param>
/// <param name="JobDescription">The full text of the target job description.</param>
/// <param name="Model">Optional model override. When null, uses the configured default.</param>
public sealed record ScoreRequest(string ResumeText, string JobDescription, string? Model);
