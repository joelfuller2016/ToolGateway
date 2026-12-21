using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Security;

/// <summary>
/// Registers gateway authentication (API keys + optional OAuth JWT bearer) and authorization policies.
/// </summary>
public static class GatewayAuthExtensions
{
    /// <summary>Default policy scheme that forwards to the API key or JWT scheme.</summary>
    public const string PolicySchemeName = "Gateway";

    private const string BearerPrefix = "Bearer ";

    /// <summary>
    /// Binds <see cref="GatewayAuthOptions"/>, validates it (failing startup on invalid configuration),
    /// and registers authentication schemes, handlers, and the gateway policies.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The configuration that holds the <c>Auth</c> section.</param>
    /// <param name="accountMode">
    /// The account worker this process runs as, or null outside account mode. Its worker key, which the account portal
    /// sends on every request, is then accepted as a gateway credential (<see cref="ApiKeyAuthenticationHandler"/>).
    /// </param>
    /// <exception cref="InvalidOperationException">The <c>Auth</c> configuration is invalid.</exception>
    public static IServiceCollection AddGatewayAuth(this IServiceCollection services, IConfiguration configuration,
        AccountMode? accountMode = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(GatewayAuthOptions.SectionName);

        // The raw shape comes first: the binder silently turns some malformed settings into other values (an explicit
        // null Enabled into false), and for others it throws a message that repeats the value.
        var shapeErrors = GatewayAuthConfigurationShape.Check(section);
        if (shapeErrors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid '{GatewayAuthOptions.SectionName}' configuration: {string.Join("; ", shapeErrors)}");
        }

        var authOptions = section.Get<GatewayAuthOptions>() ?? new GatewayAuthOptions();

        var errors = Validate(authOptions, section);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid '{GatewayAuthOptions.SectionName}' configuration: {string.Join("; ", errors)}");
        }

        // Validate on every bind, not just at startup: appsettings.json reloads on change. The validator also
        // rejects reloads that change Auth:Enabled or Auth:Jwt, which are applied only at startup; the guard
        // requirement added to every policy then denies protected requests until restart.
        services.AddOptions<GatewayAuthOptions>().Bind(section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<GatewayAuthOptions>>(
            new GatewayAuthOptionsValidator(authOptions.Enabled, authOptions.Jwt, section));
        services.AddHttpContextAccessor();
        services.AddHostedService<GatewayAuthStartupReporter>();

        // A dashboard circuit (Blazor Server) keeps the user of the connection that opened it, and its pages call
        // services directly. These drop a tailnet user's auth state when Auth:Tailnet stops allowing the login, and end
        // the circuit at its next activity. Registered after AddRazorComponents, this provider replaces Blazor's.
        services.AddScoped<AuthenticationStateProvider, TailnetAuthenticationStateProvider>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<CircuitHandler, TailnetCircuitHandler>());

        // The gateway's own server-side calls to its API (dashboard pages, self-tests) go through one named client,
        // GatewayHttpClients.Self, which carries a per-process internal credential so they keep working with loopback
        // trust off. Its GatewaySelfCallHandler adds the credential only to requests addressed to this gateway's own
        // loopback address and port; the default client and every other named client never carry it.
        services.AddSingleton<GatewayInternalCredential>();
        services.AddTransient<GatewaySelfCallHandler>();
        services.AddHttpClient(GatewayHttpClients.Self, (provider, client) =>
            {
                // A configured address wins; otherwise the best of the server's own loopback-reachable listeners.
                var monitor = provider.GetRequiredService<IOptionsMonitor<GatewayAuthOptions>>();
                if (AuthConfigurationGuardHandler.TryGetCurrent(monitor, out var current, out _) &&
                    !string.IsNullOrWhiteSpace(current.SelfCallBaseAddress))
                {
                    client.BaseAddress = new Uri(current.SelfCallBaseAddress.Trim());
                }
                else if (provider.GetService<IServer>() is { } server &&
                         GatewaySelfCallHandler.LoopbackBaseAddress(GatewaySelfCallHandler.ListeningAddresses(server)) is { } baseAddress)
                {
                    client.BaseAddress = baseAddress;
                }
            })
            // No automatic redirects, so the internal credential never follows one to another host, whichever header
            // carries it.
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<GatewaySelfCallHandler>();

        var jwtEnabled = !string.IsNullOrWhiteSpace(authOptions.Jwt?.Authority);

        // The API key handler takes the account worker from here.
        if (accountMode is not null)
            services.AddSingleton(accountMode);

        // The proxy strips whichever credential the scheme selection below authenticates with.
        services.AddSingleton(new GatewayCredentialFilter(jwtEnabled, accountMode));

        var authentication = services
            .AddAuthentication(PolicySchemeName)
            .AddPolicyScheme(PolicySchemeName, "API key or OAuth bearer token", options =>
            {
                options.ForwardDefaultSelector = context => SelectScheme(context.Request, jwtEnabled, accountMode);
            })
            .AddScheme<ApiKeyAuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                ApiKeyAuthenticationHandler.SchemeName, _ => { });

        if (jwtEnabled)
        {
            var jwt = authOptions.Jwt!;
            authentication.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options => ConfigureJwtBearer(options, jwt));
        }

        services.AddSingleton<IAuthorizationHandler, ScopeAuthorizationHandler>();
        services.AddSingleton<IAuthorizationHandler, InternalAccessAuthorizationHandler>();
        services.AddSingleton<IAuthorizationHandler, AuthConfigurationGuardHandler>();

        services.AddAuthorization(options =>
        {
            var guard = new AuthConfigurationGuardRequirement();

            if (!authOptions.Enabled)
            {
                // Open, but still guarded: a rejected reload (for example Enabled=false -> true) must not leave the
                // gateway silently open, so every endpoint — including those without metadata — passes the guard.
                var openPolicy = new AuthorizationPolicyBuilder()
                    .RequireAssertion(_ => true)
                    .AddRequirements(guard)
                    .Build();

                options.AddPolicy(GatewayScopes.InternalPolicy, openPolicy);
                options.AddPolicy(GatewayScopes.ToolsPolicy, openPolicy);
                options.AddPolicy(GatewayScopes.ChatPolicy, openPolicy);
                options.FallbackPolicy = openPolicy;
                return;
            }

            var internalPolicy = new AuthorizationPolicyBuilder()
                .AddRequirements(new InternalAccessRequirement(), guard)
                .Build();

            options.AddPolicy(GatewayScopes.InternalPolicy, internalPolicy);
            options.AddPolicy(GatewayScopes.ToolsPolicy, p =>
                p.RequireAuthenticatedUser().AddRequirements(new ScopeRequirement(GatewayScopes.ToolsInvoke), guard));
            options.AddPolicy(GatewayScopes.ChatPolicy, p =>
                p.RequireAuthenticatedUser().AddRequirements(new ScopeRequirement(GatewayScopes.Chat), guard));

            // Every endpoint without explicit metadata (core /api routes, plugin-registered routes,
            // /proxy, the Blazor dashboard) is internal: admin scope or a direct local caller.
            // Public surfaces opt in to a scope policy; anonymous endpoints opt out explicitly.
            options.FallbackPolicy = internalPolicy;
        });

        return services;
    }

    /// <summary>
    /// Applies gateway JWT validation settings. Shared by registration and tests so the tested
    /// configuration is exactly the configuration that runs.
    /// </summary>
    internal static void ConfigureJwtBearer(JwtBearerOptions options, JwtOptions jwt)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(jwt);

        // Trimmed to match validation and reload comparison, which ignore surrounding whitespace.
        options.Authority = jwt.Authority?.Trim();
        options.Audience = jwt.Audience?.Trim();
        options.RequireHttpsMetadata = jwt.RequireHttpsMetadata;
        options.MapInboundClaims = false; // keep "scope"/"scp" claim types as issued
        options.TokenValidationParameters.ValidateAudience = true;
        options.TokenValidationParameters.ValidateIssuer = true;
        options.TokenValidationParameters.ValidateLifetime = true;
        options.TokenValidationParameters.ValidateIssuerSigningKey = true;
        options.TokenValidationParameters.RequireSignedTokens = true;
        options.TokenValidationParameters.RequireExpirationTime = true;
    }

    /// <summary>
    /// Chooses the authentication scheme for a request: gateway keys and an account worker's key go to the API key
    /// handler, other bearer tokens go to JWT validation when it is configured.
    /// </summary>
    internal static string SelectScheme(HttpRequest request, bool jwtEnabled, AccountMode? accountMode = null)
    {
        if (request.Headers.ContainsKey(ApiKeyAuthenticationHandler.HeaderName))
            return ApiKeyAuthenticationHandler.SchemeName;

        var authorization = request.Headers.Authorization.ToString();
        if (jwtEnabled && authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase) &&
            accountMode?.IsWorkerAuthorization(authorization) != true)
        {
            var token = authorization[BearerPrefix.Length..].Trim();
            if (!ApiKeyHasher.IsGatewayKey(token))
                return JwtBearerDefaults.AuthenticationScheme;
        }

        return ApiKeyAuthenticationHandler.SchemeName;
    }

    /// <summary>Returns human-readable validation errors; an empty list means the options are valid.</summary>
    /// <param name="options">The bound options.</param>
    /// <param name="section">
    /// The <c>Auth</c> configuration section <paramref name="options"/> was bound from. When given, its raw shape is
    /// checked too (<see cref="GatewayAuthConfigurationShape"/>), so settings the binder changed or dropped are
    /// reported.
    /// </param>
    public static IReadOnlyList<string> Validate(GatewayAuthOptions options, IConfiguration? section = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashes = new HashSet<string>(StringComparer.Ordinal);

        if (section is not null)
        {
            var shapeErrors = GatewayAuthConfigurationShape.Check(section);
            errors.AddRange(shapeErrors);

            // A safety net for any entry the binder dropped for a reason the shape check does not know.
            var configured = section.GetSection(nameof(GatewayAuthOptions.ApiKeys)).GetChildren().Count();
            if (shapeErrors.Count == 0 && configured != options.ApiKeys.Count)
                errors.Add($"ApiKeys: {configured} entries are configured but only {options.ApiKeys.Count} could be read");
        }

        for (var i = 0; i < options.ApiKeys.Count; i++)
        {
            var key = options.ApiKeys[i];
            var label = string.IsNullOrWhiteSpace(key.Name) ? $"ApiKeys[{i}]" : $"ApiKeys['{key.Name}']";

            if (string.IsNullOrWhiteSpace(key.Name))
                errors.Add($"{label}: Name is required");
            else if (!names.Add(key.Name))
                errors.Add($"{label}: duplicate key name");

            if (!ApiKeyHasher.IsValidHash(key.KeyHash))
                errors.Add($"{label}: KeyHash must be a 64-character lowercase hex SHA-256 digest");
            else if (!hashes.Add(key.KeyHash))
                errors.Add($"{label}: KeyHash is the same as another entry's; give each key its own hash, because only the first matching entry is ever used");

            if (key.Scopes.Count == 0)
                errors.Add($"{label}: at least one scope is required");

            foreach (var scope in key.Scopes.Where(s => !GatewayScopes.All.Contains(s)))
                errors.Add($"{label}: unknown scope '{scope}'");
        }

        // Same "enabled" rule as registration: a blank or whitespace authority means JWT is disabled.
        if (options.Jwt is { } jwt && !string.IsNullOrWhiteSpace(jwt.Authority))
        {
            var authority = jwt.Authority.Trim();
            if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri))
                errors.Add("Jwt.Authority must be an absolute URL");
            else if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                errors.Add("Jwt.Authority must be an http or https URL (for example https://login.example.com/)");
            else if (jwt.RequireHttpsMetadata && uri.Scheme != Uri.UriSchemeHttps)
                errors.Add("Jwt.Authority must use https unless RequireHttpsMetadata is false");

            if (string.IsNullOrWhiteSpace(jwt.Audience))
                errors.Add("Jwt.Audience is required when Jwt.Authority is set");
        }

        // The internal credential is accepted only from direct loopback connections, so its address must be loopback.
        if (!string.IsNullOrWhiteSpace(options.SelfCallBaseAddress) &&
            (!Uri.TryCreate(options.SelfCallBaseAddress.Trim(), UriKind.Absolute, out var self) ||
             (self.Scheme != Uri.UriSchemeHttp && self.Scheme != Uri.UriSchemeHttps) ||
             !LoopbackTrust.IsLoopbackHost(self.Host) ||
             self.AbsolutePath != "/" || self.Query.Length > 0))
        {
            errors.Add("SelfCallBaseAddress must be an absolute http or https URL with a loopback host and no path, " +
                       "such as https://localhost:5001");
        }

        // Tailnet sign-in: both lists hold non-empty values, and Hosts is required with AllowedLogins, because the Host
        // check is what ties the identity header to the Tailscale Serve address. A layered configuration can give a
        // setting a single value and entries at once, such as an Auth__Tailnet environment variable over appsettings.json;
        // the binder keeps the entries and ignores the value, so that is rejected rather than run as configured.
        if (section is not null && HasValueAndChildren(section.GetSection(nameof(GatewayAuthOptions.Tailnet))))
        {
            errors.Add("Tailnet has both a single value and settings (for example an Auth__Tailnet environment variable " +
                       "over appsettings.json); remove the single value");
        }

        var logins = CheckTailnetList(options.Tailnet?.AllowedLogins, section, nameof(TailnetOptions.AllowedLogins), errors);
        var hosts = CheckTailnetList(options.Tailnet?.Hosts, section, nameof(TailnetOptions.Hosts), errors);
        if (logins > 0 && hosts == 0)
        {
            errors.Add("Tailnet:Hosts is required when Tailnet:AllowedLogins is set; list the Host of the gateway's " +
                       "Tailscale Serve address as browsers send it, port included, such as machine.tailnet.ts.net:8449");
        }

        return errors;
    }

    // Reports the blank entries of an Auth:Tailnet list and returns its entry count. The raw section is read when given,
    // because the binder drops a null entry rather than keeping it, ignores a single value given beside entries, and
    // reads every child as an entry, so an object such as {"login": "..."} would become a list.
    private static int CheckTailnetList(List<string>? bound, IConfiguration? section, string list, List<string> errors)
    {
        var name = $"{nameof(GatewayAuthOptions.Tailnet)}:{list}";
        var entries = section is null
            ? (bound ?? []).Select((value, index) => (Key: $"{index}", Value: (string?)value, Nested: false)).ToList()
            : section.GetSection(name).GetChildren().Select(c => (c.Key, c.Value, Nested: c.GetChildren().Any())).ToList();

        // A nested entry is a shape error, which GatewayAuthConfigurationShape reports.
        foreach (var (key, value, nested) in entries)
        {
            if (!nested && string.IsNullOrWhiteSpace(value))
                errors.Add($"{name}[{key}] is empty; give each entry a value or remove it");
        }

        if (section is not null && HasValueAndChildren(section.GetSection(name)))
        {
            errors.Add($"{name} has both a single value and list entries (for example an Auth__Tailnet__{list} environment " +
                       $"variable over a list in appsettings.json); keep only the entries, such as Auth__Tailnet__{list}__0");
        }

        if (entries.Any(e => e.Key.Length == 0 || !e.Key.All(char.IsAsciiDigit)))
        {
            errors.Add($"{name} has an entry that is not a list index (0, 1, ...); give it as a list, such as " +
                       $"Auth__Tailnet__{list}__0");
        }

        return entries.Count;
    }

    private static bool HasValueAndChildren(IConfigurationSection section) =>
        !string.IsNullOrWhiteSpace(section.Value) && section.GetChildren().Any();
}
