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

    /// <summary>Returns <c>source__tool</c>, sanitized and shortened with a stable hash when too long.</summary>
    public static string Qualify(string source, string tool)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);

        var name = Sanitize(source) + Separator + Sanitize(tool);
        return name.Length <= MaxLength ? name : WithHashSuffix(name, $"{source}/{tool}");
    }

    /// <summary>
    /// Returns a variant of <paramref name="name"/> that is distinct from colliding names by appending
    /// a stable hash of <paramref name="identity"/> (for example <c>source/originalTool</c>).
    /// </summary>
    public static string Disambiguate(string name, string identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        return WithHashSuffix(name, identity);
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

    private static string WithHashSuffix(string name, string identity)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..HashSuffixLength];
        var prefixLength = Math.Min(name.Length, MaxLength - HashSuffixLength - 1);
        return $"{name[..prefixLength]}_{hash}";
    }
}
