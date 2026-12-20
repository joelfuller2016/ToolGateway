using System.Text.RegularExpressions;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy;

/// <summary>Conservatively merges a scrape's repeated posting URLs while retaining provenance.</summary>
internal static partial class JobDeduplicator
{
    internal static void Apply(JobSearchResponse response)
    {
        var unique = new List<JobResult>();
        var identities = new Dictionary<string, JobResult>(StringComparer.Ordinal);
        foreach (var job in response.Jobs)
        {
            job.Sources = [new JobSource(job.SiteName, job.JobUrl, job.JobUrlDirect)];
            var keys = new[] { Identity(job.JobUrl), Identity(job.JobUrlDirect) }.OfType<string>().Distinct().ToArray();
            var matches = keys.Where(identities.ContainsKey).Select(k => identities[k]).Distinct().ToArray();
            var retained = matches.FirstOrDefault() ?? job;
            if (matches.Length == 0) unique.Add(job);
            else retained.Sources.AddRange(job.Sources);

            // A direct employer URL can bridge two previously separate board URLs.
            foreach (var other in matches.Skip(1))
            {
                retained.Sources.AddRange(other.Sources);
                unique.Remove(other);
                foreach (var key in identities.Where(kv => ReferenceEquals(kv.Value, other)).Select(kv => kv.Key).ToArray())
                    identities[key] = retained;
            }
            foreach (var key in keys) identities[key] = retained;
            retained.Sources = retained.Sources.Distinct().ToList();
        }
        response.DuplicatesRemoved = response.Jobs.Count - unique.Count;
        response.Jobs = unique;
        response.TotalResults = unique.Count;
    }

    internal static string? Identity(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https") || uri.UserInfo.Length > 0)
            return null;
        var linkedIn = uri.Host.Equals("linkedin.com", StringComparison.OrdinalIgnoreCase) ||
                       uri.Host.EndsWith(".linkedin.com", StringComparison.OrdinalIgnoreCase);
        var match = linkedIn ? LinkedInJobId().Match(uri.AbsolutePath) : Match.Empty;
        if (match.Success) return "https://www.linkedin.com/jobs/view/" + match.Groups[1].Value;

        // Preserve unknown query parameters: jk/id/job may identify different vacancies.
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Select(pair => (Key: Decode(pair[0]), Value: pair.Length == 2 ? Decode(pair[1]) : null))
            .Where(pair => !pair.Key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) &&
                           !pair.Key.Equals("gclid", StringComparison.OrdinalIgnoreCase) &&
                           !pair.Key.Equals("fbclid", StringComparison.OrdinalIgnoreCase))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => Uri.EscapeDataString(pair.Key) + (pair.Value is null ? "" : "=" + Uri.EscapeDataString(pair.Value)));

        // Hash-routed employer sites name the posting in the fragment (#/posting/2), so it stays in the identity.
        // Only an empty fragment and a text directive (#:~:text=...), which just scrolls the page, are dropped.
        var fragment = uri.Fragment.TrimStart('#');
        var directive = fragment.IndexOf(":~:", StringComparison.Ordinal);
        if (directive >= 0) fragment = fragment[..directive];
        return new UriBuilder(uri) { Fragment = fragment, Query = string.Join("&", query) }.Uri.AbsoluteUri;
    }

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace("+", " "));

    [GeneratedRegex(@"^/jobs/view/(?:[^/]*-)?(\d+)/?$", RegexOptions.CultureInvariant)]
    private static partial Regex LinkedInJobId();
}
