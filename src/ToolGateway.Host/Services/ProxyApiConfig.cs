namespace ToolGateway.Host.Services;

public sealed class ProxyApiConfig
{
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool Enabled { get; set; } = true;
    public Dictionary<string, string> DefaultHeaders { get; set; } = new();
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Tags for service discovery (e.g., "scraping", "ai", "captcha", "proxy").
    /// Apps can query services by tag instead of hardcoding names.
    /// </summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>
    /// Service type for auto-configuration (e.g., "flaresolverr", "ai-router", "resume-matcher").
    /// Apps look up services by type to auto-configure themselves.
    /// </summary>
    public string? ServiceType { get; set; }
}

public sealed class ProxySettings
{
    public List<ProxyApiConfig> Apis { get; set; } = new();
    public int MaxLogEntries { get; set; } = 1000;
    public int MaxBodyLogSize { get; set; } = 8192;
}
