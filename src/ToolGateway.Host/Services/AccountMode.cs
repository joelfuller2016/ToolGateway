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
            string.IsNullOrWhiteSpace(key) || key.Length < 32 || key.Any(char.IsWhiteSpace))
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
            ["AccountMode:Id"] = id
        };
        foreach (var plugin in new[] { "OpenCli", "FlareSolverr", "JobSpy", "ResumeMatcherAI", "AiCounsel",
                     "JobSync", "LinkedInJobsScraper", "LinkedInMcp", "LinkedInEasyApply", "JobFunnel",
                     "SelfImprover", "JobOps", "RxResume" })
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

    /// <summary>Authenticate every worker request and expose the restricted account surface.</summary>
    public void Use(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var token = AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization.ToString(), out var header) &&
                header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ? header.Parameter?.Trim() ?? "" : "";
            var received = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            if (!CryptographicOperations.FixedTimeEquals(received, _keyHash))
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

    /// <summary>
    /// Why a setting key or connection name saved under <paramref name="collection"/> could not be read and
    /// deleted again through this worker, or null when it can.
    /// </summary>
    public static string? IdentifierError(string field, string collection, string identifier)
    {
        // Encoding never shortens a name, so a long one is refused before it is encoded.
        if (identifier.Length > MaxEncodedIdentifierLength ||
            Uri.EscapeDataString(identifier).Length > MaxEncodedIdentifierLength)
            return $"{field} must be at most {MaxEncodedIdentifierLength} bytes once URL-encoded: account workers could not read or delete a longer one.";
        // ASP.NET matches the literal GET /api/settings/categories before {key}, ignoring case.
        if (collection == "/api/settings" && identifier.Equals("categories", StringComparison.OrdinalIgnoreCase))
            return $"{field} 'categories' is reserved in any letter case: GET /api/settings/categories returns the category list.";
        // RouteAllowed sees the unescaped path, so a name it refuses would be stranded.
        return RouteAllowed("GET", $"{collection}/{identifier}") && RouteAllowed("DELETE", $"{collection}/{identifier}")
            ? null
            : $"{field} cannot contain '/', '\\', '%' or control characters, or be '.' or '..': account workers could not read or delete it.";
    }
}
