using System.Text.RegularExpressions;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy;

/// <summary>Conservatively merges a scrape's repeated postings while retaining provenance.</summary>
/// <remarks>
/// Listings merge only on a shared posting identity: a board URL, a direct employer URL or a LinkedIn job ID.
/// A site root is never an identity, and a direct URL that one board gives for two different postings is a shared
/// landing page, so it merges nothing in that response. A merge never joins two different postings of one board.
/// </remarks>
internal static partial class JobDeduplicator
{
    internal static void Apply(JobSearchResponse response)
    {
        var jobs = response.Jobs;
        var boards = jobs.Select(job => Identity(job.JobUrl)).ToArray();
        var directs = jobs.Select(job => Identity(job.JobUrlDirect)).ToArray();
        var sites = jobs.Select((job, i) => string.IsNullOrWhiteSpace(job.SiteName)
            ? boards[i] is { } board ? new Uri(board).Host : null
            : job.SiteName.Trim().ToLowerInvariant()).ToArray();

        // Two listings conflict when one board gives them different posting identities.
        bool Conflict(int a, int b) =>
            boards[a] is not null && boards[b] is not null && sites[a] == sites[b] && boards[a] != boards[b];

        // A direct URL that one board gives for different postings is a landing page, not posting evidence.
        foreach (var shared in Enumerable.Range(0, jobs.Count).Where(i => directs[i] is not null)
                     .GroupBy(i => directs[i]).Where(g => g.Any(a => g.Any(b => Conflict(a, b)))).ToList())
        {
            foreach (var i in shared) directs[i] = null;
        }

        var groups = new List<List<int>>();
        var groupOf = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < jobs.Count; i++)
        {
            var keys = new[] { boards[i], directs[i] }.OfType<string>().Distinct().ToArray();
            List<int>? target = null;
            foreach (var group in keys.Select(key => groupOf.GetValueOrDefault(key)).OfType<List<int>>()
                         .Distinct().OrderBy(g => g[0]).ToList())
            {
                if (group.Any(m => Conflict(m, i)))
                    continue;
                if (target is null)
                {
                    target = group;
                    continue;
                }

                // A listing can bridge two earlier postings, such as one board's URL and another board's direct URL,
                // unless that would join two different postings of one board.
                var merged = target;
                if (group.Any(m => merged.Any(t => Conflict(m, t))))
                    continue;
                merged.AddRange(group);
                groups.Remove(group);
                foreach (var key in groupOf.Where(kv => kv.Value == group).Select(kv => kv.Key).ToList())
                    groupOf[key] = merged;
            }

            if (target is null) groups.Add(target = []);
            target.Add(i);
            foreach (var key in keys) groupOf.TryAdd(key, target);
        }

        var unique = groups.Select(group => Merge(group.Order().Select(i => jobs[i]).ToList())).ToList();
        response.DuplicatesRemoved = jobs.Count - unique.Count;
        response.Jobs = unique;
        response.TotalResults = unique.Count;
    }

    /// <summary>
    /// Keeps the first listing of a posting, with the source of every listing merged into it. An empty detail of the
    /// kept listing takes the first populated value of the later listings, in response order; a populated value is
    /// never overwritten. Its site and board URL stay as they are: <see cref="JobResult.Sources"/> lists the others.
    /// </summary>
    private static JobResult Merge(List<JobResult> listings)
    {
        var kept = listings[0];
        kept.Sources = listings.Select(job => new JobSource(job.SiteName, job.JobUrl, job.JobUrlDirect)).Distinct().ToList();
        foreach (var other in listings.Skip(1))
        {
            kept.Title = Fill(kept.Title, other.Title);
            kept.Company = Fill(kept.Company, other.Company);
            kept.Location = Fill(kept.Location, other.Location);
            kept.Description = Fill(kept.Description, other.Description);
            kept.JobUrlDirect = Fill(kept.JobUrlDirect, other.JobUrlDirect);
            kept.DatePosted = Fill(kept.DatePosted, other.DatePosted);
            kept.Salary = Fill(kept.Salary, other.Salary);
            kept.JobType = Fill(kept.JobType, other.JobType);
            kept.CompanyUrl = Fill(kept.CompanyUrl, other.CompanyUrl);
            kept.IsRemote ??= other.IsRemote;
        }
        return kept;
    }

    // The daemon sends missing values as empty strings, so whitespace counts as missing.
    private static string? Fill(string? kept, string? other) =>
        string.IsNullOrWhiteSpace(kept) && !string.IsNullOrWhiteSpace(other) ? other : kept;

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
        var queryText = string.Join("&", query);

        // A site root names no posting: boards give an employer's homepage as the direct link for unrelated vacancies.
        if (uri.AbsolutePath == "/" && queryText.Length == 0 && fragment.Length == 0)
            return null;
        return new UriBuilder(uri) { Fragment = fragment, Query = queryText }.Uri.AbsoluteUri;
    }

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace("+", " "));

    [GeneratedRegex(@"^/jobs/view/(?:[^/]*-)?(\d+)/?$", RegexOptions.CultureInvariant)]
    private static partial Regex LinkedInJobId();
}
