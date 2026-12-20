using System.Diagnostics.CodeAnalysis;

namespace ToolGateway.Host.Services;

/// <summary>
/// Builds request URLs for external services the dashboard reaches by a configured URL, such as ZeroRouter. Those
/// calls use an ordinary HTTP client, not the gateway's self client, so only an absolute http or https URL is
/// accepted: a relative setting such as "/" is reported instead of resolving against the gateway's own address.
/// </summary>
public static class ExternalServiceUrl
{
    /// <summary>
    /// Appends <paramref name="path"/> to <paramref name="baseUrl"/>. Returns false when the base URL is missing or is
    /// not an absolute http or https URL.
    /// </summary>
    public static bool TryCombine(string? baseUrl, string path, [NotNullWhen(true)] out Uri? url)
    {
        url = null;
        if (string.IsNullOrWhiteSpace(baseUrl) ||
            !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var root) ||
            (root.Scheme != Uri.UriSchemeHttp && root.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        url = new Uri($"{root.GetLeftPart(UriPartial.Path).TrimEnd('/')}/{path.TrimStart('/')}");
        return true;
    }
}
