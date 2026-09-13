using Microsoft.Extensions.Options;

namespace ToolGateway.Host.Security;

/// <summary>
/// Logs the effective authentication posture at startup so risky settings are visible in logs.
/// </summary>
internal sealed class GatewayAuthStartupReporter : IHostedService
{
    private readonly IOptionsMonitor<GatewayAuthOptions> _options;
    private readonly ILogger<GatewayAuthStartupReporter> _logger;

    public GatewayAuthStartupReporter(
        IOptionsMonitor<GatewayAuthOptions> options,
        ILogger<GatewayAuthStartupReporter> logger)
    {
        _options = options;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;

        if (!options.Enabled)
        {
            _logger.LogWarning(
                "Authentication is DISABLED (Auth:Enabled=false). Every endpoint is open; do not expose this host beyond localhost.");
            return Task.CompletedTask;
        }

        _logger.LogInformation(
            "Authentication enabled: {KeyCount} active API key(s); OAuth JWT {JwtState}",
            options.ApiKeys.Count(k => k.Enabled),
            string.IsNullOrWhiteSpace(options.Jwt?.Authority) ? "disabled" : "enabled");

        if (options.TrustLoopbackForInternal)
        {
            _logger.LogWarning(
                "Auth:TrustLoopbackForInternal is enabled: unauthenticated direct local callers can use internal " +
                "endpoints (/api, /proxy, /health, dashboard). Never publish those paths through a reverse proxy or " +
                "tunnel, and set it to false on exposed deployments.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
