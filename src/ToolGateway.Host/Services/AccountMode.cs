using System.Security.Cryptography;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;

namespace ToolGateway.Host.Services;

/// <summary>
/// One process, database, cache set, and data-protection key ring per account.
/// Only the authenticated account portal can call this private worker.
/// Host execution and Blazor circuits are deliberately outside this mode's surface.
/// </summary>
public sealed class AccountMode(string id, string directory, string accessKey)
{
    public string Id { get; } = id;
    public string DirectoryPath { get; } = directory;
    public string DatabasePath => Path.Combine(DirectoryPath, "toolgateway.sqlite");
    private readonly byte[] _keyHash = SHA256.HashData(Encoding.UTF8.GetBytes(accessKey));
    private readonly SemaphoreSlim _connectionWrites = new(1, 1);

    /// <summary>Validate the private worker identity and replace inherited host configuration.</summary>
    public static AccountMode? Configure(WebApplicationBuilder builder)
    {
        var id = Environment.GetEnvironmentVariable("TOOLGATEWAY_ACCOUNT_ID");
        var directory = Environment.GetEnvironmentVariable("TOOLGATEWAY_ACCOUNT_DIRECTORY");
        var key = Environment.GetEnvironmentVariable("TOOLGATEWAY_ACCOUNT_KEY");
        if (id is null && directory is null && key is null) return null;
        if (!Guid.TryParseExact(id, "D", out var guid) || guid.ToString() != id ||
            string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory) ||
            Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)) != id ||
            string.IsNullOrWhiteSpace(key) || key.Length < 32 || !BearerKeyUsable(key))
            throw new InvalidOperationException("Invalid account worker configuration.");

        Directory.CreateDirectory(directory);
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("Account storage cannot use reparse points.");
        var mode = new AccountMode(id!, Path.GetFullPath(directory), key);
        if (File.Exists(mode.DatabasePath) && File.GetAttributes(mode.DatabasePath).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("Invalid account database.");

        // Never inherit the host's provider credentials, proxy seeds, plugin paths,
        // or execution settings into a newly created account.
        builder.Configuration.Sources.Clear();
        var config = new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "127.0.0.1;localhost",
            ["Mcp:ApiKey"] = key,
            ["Logging:LogLevel:Default"] = "Warning",
            ["AccountMode:Id"] = id,
            // Gateway authentication stays on and accepts this worker's key (ApiKeyAuthenticationHandler). It never
            // trusts loopback callers: every caller of a worker connects over loopback.
            ["Auth:Enabled"] = "true",
            ["Auth:TrustLoopbackForInternal"] = "false"
        };
        foreach (var plugin in new[] { "OpenCli", "FlareSolverr", "JobSpy", "ResumeMatcherAI", "AiCounsel",
                     "JobSync", "LinkedInJobsScraper", "LinkedInMcp", "LinkedInEasyApply", "JobFunnel",
                     "SelfImprover", "JobOps", "RxResume", "ToolAgent" })
        {
            foreach (var flag in new[] { "Enabled", "DaemonAutoStart", "ContainerAutoStart", "AutoStart" })
                config[$"Plugins:{plugin}:{flag}"] = "false";
            config[$"Plugins:{plugin}:LocalPath"] = Path.Combine(directory, "plugins", plugin);
        }
        builder.Configuration.AddInMemoryCollection(config);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(directory, "protection-keys")))
            .SetApplicationName("ToolGateway-account-" + id);
        return mode;
    }

    /// <summary>
    /// Whether a worker key is an RFC 6750 bearer token (b64token) that the header parser in
    /// <see cref="IsWorkerAuthorization"/> hands back unchanged. Any other key would pass startup, then fail every
    /// request with 401.
    /// </summary>
    private static bool BearerKeyUsable(string key) =>
        Regex.IsMatch(key, @"\A[A-Za-z0-9._~+/-]+=*\z") &&
        AuthenticationHeaderValue.TryParse("Bearer " + key, out var header) && header.Parameter == key;

    /// <summary>
    /// Whether an <c>Authorization</c> header value carries this worker's key as a bearer token. The worker's own check
    /// in <see cref="Use"/> and gateway authentication (<see cref="ToolGateway.Host.Security.ApiKeyAuthenticationHandler"/>)
    /// both call it, so the two read the key from a request the same way.
    /// </summary>
    public bool IsWorkerAuthorization(string? authorization)
    {
        var token = AuthenticationHeaderValue.TryParse(authorization, out var header) &&
            header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ? header.Parameter?.Trim() ?? "" : "";
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(token)), _keyHash);
    }

    /// <summary>Authenticate every worker request and expose the restricted account surface.</summary>
    public void Use(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (!IsWorkerAuthorization(context.Request.Headers.Authorization.ToString()))
            {
                context.Response.StatusCode = 401;
                return;
            }
            if (!RouteAllowed(context.Request.Method, context.Request.Path.Value ?? ""))
            {
                context.Response.StatusCode = 403;
                return;
            }
            await next(context);
        });
        app.MapGet("/api/account-context", () => new { accountId = Id, hostExecutionEnabled = false });
        app.Lifetime.ApplicationStarted.Register(() =>
            Console.WriteLine("ACCOUNT_READY " + System.Text.Json.JsonSerializer.Serialize(new
            {
                accountId = Id, port = new Uri(app.Urls.Single()).Port
            })));
    }

    /// <summary>Allow account data and liveness only; plugin health checks can execute host commands.</summary>
    public static bool RouteAllowed(string method, string path)
    {
        // ASP.NET has already unescaped Path. Reject nested encodings and path tricks.
        if (path.Any(char.IsControl) || path.Contains('\\') || path.Contains('%') ||
            path.Split('/').Any(part => part is "." or "..")) return false;
        if (path == "/mcp" && (method is "GET" or "POST" or "DELETE")) return true;
        if (method == "GET" && new[] { "/health/live", "/api/account-context", "/api/plugins", "/api/instructions",
                "/api/settings", "/api/settings/categories", "/api/proxy/apis", "/api/proxy/logs" }.Contains(path)) return true;
        if (method == "GET" && Regex.IsMatch(path, "^/api/plugins/[a-z0-9_-]+(/instructions)?$")) return true;
        if (method == "GET" && Regex.IsMatch(path, "^/api/instructions/(Setup|Usage|Configuration|Troubleshooting|Api)$")) return true;
        if (method == "POST" && (path is "/api/settings" or "/api/proxy/apis")) return true;
        if ((method is "GET" or "DELETE") && Regex.IsMatch(path, "^/api/(settings|proxy/apis)/[^/]+$")) return true;
        return method == "DELETE" && path == "/api/proxy/logs";
    }

    /// <summary>
    /// Longest setting key or connection name, in URL-encoded bytes. Kestrel answers 414 to request lines over
    /// 8,192 bytes before any middleware runs, which leaves 8,158 for the name in the longest worker request,
    /// "DELETE /api/proxy/apis/{name} HTTP/1.1". Half the line also leaves room for a portal path prefix.
    /// </summary>
    public const int MaxEncodedIdentifierLength = 4096;

    // The account portal forwards decoded paths: its filter refuses '\', '%' and 0x00-0x20, and '?' or '#'
    // would end the path early, so a name holding one would reach a different route or name.
    private static readonly char[] UnroutableCharacters = ['/', '\\', '%', '?', '#', ' '];

    /// <summary>
    /// The naming rule a setting key or connection name saved under <paramref name="collection"/> breaks, or
    /// null when the account portal and this worker can both read and delete it again.
    /// </summary>
    public static string? IdentifierRuleBroken(string collection, string identifier)
    {
        // Encoding never shortens a name, so a long one is refused before it is encoded.
        if (identifier.Length > MaxEncodedIdentifierLength ||
            Uri.EscapeDataString(identifier).Length > MaxEncodedIdentifierLength)
            return $"must be at most {MaxEncodedIdentifierLength} bytes once URL-encoded";
        // ASP.NET matches the literal GET /api/settings/categories before {key}, ignoring case.
        if (collection == "/api/settings" && identifier.Equals("categories", StringComparison.OrdinalIgnoreCase))
            return "must not be 'categories' in any letter case, which names the category list";
        // RouteAllowed sees the unescaped path, so a name it refuses would be stranded.
        if (identifier.IndexOfAny(UnroutableCharacters) >= 0 || identifier.Any(char.IsControl) ||
            !RouteAllowed("GET", $"{collection}/{identifier}") || !RouteAllowed("DELETE", $"{collection}/{identifier}"))
            return "cannot contain '/', '\\', '%', '?', '#', a space or a control character, or be '.' or '..'";
        return null;
    }

    /// <summary>The 400 message for a name that <see cref="IdentifierRuleBroken"/> refuses, or null.</summary>
    public static string? IdentifierError(string field, string collection, string identifier) =>
        IdentifierRuleBroken(collection, identifier) is { } rule
            ? $"{field} {rule}: the account portal and worker could not read or delete it."
            : null;

    /// <summary>
    /// The startup error for an account database whose stored names break <see cref="IdentifierRuleBroken"/>,
    /// counted per rule and never naming the rows, or null when every stored name can be read and deleted.
    /// </summary>
    public static string? StoredNamesError(IEnumerable<string> settingKeys, IEnumerable<string> connectionNames)
    {
        var connections = connectionNames.ToList();
        var collisions = connections.GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(spellings => spellings.Count() > 1)
            .SelectMany(spellings => spellings.Select(_ => (Noun: "connection name", Rule: (string?)CaseCollisionRule)));
        var broken = settingKeys.Select(key => (Noun: "setting key", Rule: IdentifierRuleBroken("/api/settings", key)))
            .Concat(connections.Select(name => (Noun: "connection name", Rule: IdentifierRuleBroken("/api/proxy/apis", name))))
            .Concat(collisions)
            .Where(row => row.Rule is not null)
            .GroupBy(row => row)
            .Select(group => $"{group.Count()} {group.Key.Noun}{(group.Count() == 1 ? "" : "s")} {group.Key.Rule}")
            .ToList();
        return broken.Count == 0 ? null
            : "The account database holds names the account portal and worker could not read or delete: " +
              string.Join("; ", broken) +
              ". Rename or delete those rows with the single-user host or a SQLite tool, then start the worker again.";
    }

    /// <summary>
    /// ProxyApiRegistry caches connections by name ignoring case, so two names that differ only in letter case
    /// would hide one another. Account workers refuse the second spelling when it is saved or found in a database.
    /// </summary>
    public const string CaseCollisionRule = "must not differ only in letter case from another connection name";

    /// <summary>
    /// Save an account connection, always disabled, unless a different spelling of its name is stored; returns
    /// the 400 message for a refused name. Writes are serialized, so two spellings cannot both pass the check.
    /// </summary>
    public async Task<string?> SaveConnectionAsync(ProxyApiRegistry registry, ProxyApiConfig config)
    {
        // Account mode never forwards proxy traffic.
        config.Enabled = false;
        await _connectionWrites.WaitAsync();
        try
        {
            if (registry.GetApi(config.Name) is { } stored && stored.Name != config.Name)
                return $"Name {CaseCollisionRule}: connections are looked up ignoring case, so one of them could not be read or deleted.";
            await registry.AddOrUpdateAsync(config);
            return null;
        }
        finally
        {
            _connectionWrites.Release();
        }
    }

    /// <summary>
    /// Delete the connection that GET returns for this name, whatever its letter case, so a differently cased
    /// delete cannot drop the cached entry and leave the stored row behind.
    /// </summary>
    public async Task<bool> DeleteConnectionAsync(ProxyApiRegistry registry, string name)
    {
        await _connectionWrites.WaitAsync();
        try
        {
            return await registry.RemoveAsync(registry.GetApi(name)?.Name ?? name);
        }
        finally
        {
            _connectionWrites.Release();
        }
    }
}
