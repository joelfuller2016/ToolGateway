namespace ToolGateway.Plugins.AiCounsel.Models;

public sealed record DeliberateResponse(
    string Question,
    int RoundsCompleted,
    string? Status,
    string? Consensus,
    string? WinningOption,
    List<RoundResponseDto>? Responses
);

public sealed record RoundResponseDto(
    string Participant,
    string Model,
    string Response
);
