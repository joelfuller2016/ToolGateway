using System.Security.Cryptography;
using System.Text;

namespace ToolGateway.Plugins.ToolAgent.Tools;

/// <summary>
/// Builds gateway tool names that satisfy OpenAI function-name rules (<c>^[a-zA-Z0-9_-]{1,64}$</c>)
/// and stay unique across sources.
/// </summary>
public static class ToolNaming
{
    /// <summary>Separator between the source name and the tool name.</summary>
    public const string Separator = "__";

    /// <summary>Maximum function name length accepted by OpenAI-compatible APIs.</summary>
    public const int MaxLength = 64;

    private const int HashSuffixLength = 8;

    /// <summary>
    /// Returns <c>source__tool</c>. A name that is already valid keeps that plain form; a name that has to be
    /// sanitized or shortened gets a short stable hash of the original <c>source/tool</c> pair instead.
    /// </summary>
    /// <remarks>
    /// The result depends only on the source and the tool's own name, never on the other tools listed with it,
    /// so an advertised name keeps calling the same tool after a refresh: <c>get.weather</c> is always
    /// <c>weather__get_weather_&lt;hash&gt;</c> and can never take over (or lose) <c>weather__get_weather</c>.
    /// </remarks>
    public static string Qualify(string source, string tool)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);

        var sanitizedSource = Sanitize(source);
        var sanitizedTool = Sanitize(tool);
        var name = sanitizedSource + Separator + sanitizedTool;
        var changed = !string.Equals(sanitizedSource, source, StringComparison.Ordinal) ||
                      !string.Equals(sanitizedTool, tool, StringComparison.Ordinal);
        return changed || name.Length > MaxLength ? WithHashSuffix(name, $"{source}/{tool}") : name;
    }

    /// <summary>True when <paramref name="name"/> is a valid OpenAI-compatible function name.</summary>
    public static bool IsValid(string? name) =>
        name is { Length: > 0 and <= MaxLength } && name.All(IsAllowed);

    /// <summary>Replaces characters outside <c>[A-Za-z0-9_-]</c> with underscores.</summary>
    internal static string Sanitize(string value) =>
        string.Create(value.Length, value, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = IsAllowed(source[i]) ? source[i] : '_';
        });

    private static bool IsAllowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';

    // Shortens first, then appends the hash, so the result always fits MaxLength.
    private static string WithHashSuffix(string name, string identity)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..HashSuffixLength];
        var prefixLength = Math.Min(name.Length, MaxLength - HashSuffixLength - 1);
        return $"{name[..prefixLength]}_{hash}";
    }
}
