namespace ToolGateway.Plugins.AiCounsel.Models;

public sealed record DeliberateRequest(
    string Question,
    string? WorkingDirectory = null,
    string? Mode = "quick",
    int? Rounds = null,
    List<ParticipantDto>? Participants = null
);

public sealed record ParticipantDto(
    string Model,
    string Adapter = "zerorouter"
);
