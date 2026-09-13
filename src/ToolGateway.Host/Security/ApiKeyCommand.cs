using System.Globalization;
using System.Text.Json;

namespace ToolGateway.Host.Security;

/// <summary>
/// Command-line helper that mints a gateway API key and prints the configuration entry for it:
/// <c>dotnet run -- generate-api-key --name my-app --scopes chat,tools.invoke [--expires-days 90]</c>.
/// </summary>
/// <remarks>
/// The plaintext key is written to the console exactly once and is never persisted; only the
/// printed hash belongs in configuration (user secrets, environment variables, or appsettings).
/// </remarks>
public static class ApiKeyCommand
{
    /// <summary>First command-line argument that selects this command.</summary>
    public const string CommandName = "generate-api-key";

    private const int MaxExpiryDays = 3650;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>True when <paramref name="args"/> invokes this command.</summary>
    public static bool IsInvocation(string[] args) =>
        args is { Length: > 0 } && string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs the command. Returns 0 on success and 2 on invalid arguments.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        string? name = null;
        string? scopesArg = null;
        string? expiresArg = null;

        for (var i = 1; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--name" when value is not null:
                    name = value; i++; break;
                case "--scopes" when value is not null:
                    scopesArg = value; i++; break;
                case "--expires-days" when value is not null:
                    expiresArg = value; i++; break;
                default:
                    return Usage(error, $"Unrecognized or incomplete argument '{args[i]}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(name))
            return Usage(error, "--name is required.");
        if (string.IsNullOrWhiteSpace(scopesArg))
            return Usage(error, "--scopes is required.");

        var scopes = scopesArg
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var unknown = scopes.Where(s => !GatewayScopes.All.Contains(s)).ToList();
        if (scopes.Count == 0 || unknown.Count > 0)
            return Usage(error, $"Unknown scope(s): {string.Join(", ", unknown)}.");

        DateTimeOffset? expiresAt = null;
        if (expiresArg is not null)
        {
            if (!int.TryParse(expiresArg, NumberStyles.None, CultureInfo.InvariantCulture, out var days) ||
                days is < 1 or > MaxExpiryDays)
            {
                return Usage(error, $"--expires-days must be an integer between 1 and {MaxExpiryDays}.");
            }

            expiresAt = (timeProvider ?? TimeProvider.System).GetUtcNow().AddDays(days);
        }

        var key = ApiKeyHasher.GenerateKey();
        var entry = new ApiKeyEntry
        {
            Name = name.Trim(),
            KeyHash = ApiKeyHasher.Hash(key),
            Scopes = scopes,
            Enabled = true,
            ExpiresAt = expiresAt
        };

        output.WriteLine("API key (shown once; store it in the client, not in gateway config):");
        output.WriteLine(key);
        output.WriteLine();
        output.WriteLine($"Add this entry to {GatewayAuthOptions.SectionName}:ApiKeys:");
        output.WriteLine(JsonSerializer.Serialize(entry, JsonOptions));
        return 0;
    }

    private static int Usage(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine($"Usage: {CommandName} --name <client-name> --scopes <{string.Join("|", GatewayScopes.All)}>[,...] [--expires-days <1-{MaxExpiryDays}>]");
        return 2;
    }
}
