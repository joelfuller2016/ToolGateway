using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;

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
    /// <exception cref="InvalidOperationException">The <c>Auth</c> configuration is invalid.</exception>
    public static IServiceCollection AddGatewayAuth(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(GatewayAuthOptions.SectionName);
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

        // The gateway's own server-side calls to its API (dashboard pages, self-tests) go through one named client,
        // GatewayHttpClients.Self, which carries a per-process internal credential so they keep working with loopback
        // trust off. Its GatewaySelfCallHandler adds the credential only to requests addressed to this gateway's own
        // loopback address and port; the default client and every other named client never carry it.
        services.AddSingleton<GatewayInternalCredential>();
        services.AddTransient<GatewaySelfCallHandler>();
        services.AddHttpClient(GatewayHttpClients.Self, (provider, client) =>
            {
                var server = provider.GetService<IServer>();
                if (server is not null && GatewaySelfCallHandler.LoopbackBaseAddress(GatewaySelfCallHandler.ListeningAddresses(server)) is { } baseAddress)
                    client.BaseAddress = baseAddress;
            })
            .AddHttpMessageHandler<GatewaySelfCallHandler>();

        var jwtEnabled = !string.IsNullOrWhiteSpace(authOptions.Jwt?.Authority);

        // The proxy strips whichever credential the scheme selection below authenticates with.
        services.AddSingleton(new GatewayCredentialFilter(jwtEnabled));

        var authentication = services
            .AddAuthentication(PolicySchemeName)
            .AddPolicyScheme(PolicySchemeName, "API key or OAuth bearer token", options =>
            {
                options.ForwardDefaultSelector = context => SelectScheme(context.Request, jwtEnabled);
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
    /// Chooses the authentication scheme for a request: gateway keys go to the API key handler,
    /// other bearer tokens go to JWT validation when it is configured.
    /// </summary>
    internal static string SelectScheme(HttpRequest request, bool jwtEnabled)
    {
        if (request.Headers.ContainsKey(ApiKeyAuthenticationHandler.HeaderName))
            return ApiKeyAuthenticationHandler.SchemeName;

        var authorization = request.Headers.Authorization.ToString();
        if (jwtEnabled && authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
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
    /// The <c>Auth</c> configuration section <paramref name="options"/> was bound from. When given, API key entries
    /// the configuration binder could not read, and therefore left out of <paramref name="options"/>, are reported.
    /// </param>
    public static IReadOnlyList<string> Validate(GatewayAuthOptions options, IConfiguration? section = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashes = new HashSet<string>(StringComparer.Ordinal);

        if (section is not null)
            errors.AddRange(FindUnreadableApiKeys(section, options.ApiKeys.Count));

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

        return errors;
    }

    /// <summary>
    /// Reports <c>Auth:ApiKeys</c> configuration that the binder leaves out of the bound list without an error: the
    /// list itself given as one value (for example a JSON array in a single <c>Auth__ApiKeys</c> environment
    /// variable), a list element whose properties cannot be converted (for example an <c>Enabled</c> that is not true
    /// or false, or an <c>ExpiresAt</c> that is not a date), and an element that is a single value. Otherwise those
    /// keys would disappear silently. Values are not repeated in the messages, because a misplaced value can be a
    /// plaintext key.
    /// </summary>
    private static List<string> FindUnreadableApiKeys(IConfiguration section, int boundCount)
    {
        var apiKeys = section.GetSection(nameof(GatewayAuthOptions.ApiKeys));
        var errors = new List<string>();

        if (!string.IsNullOrWhiteSpace(apiKeys.Value))
        {
            errors.Add("ApiKeys is a single value rather than a list of entries (for example a JSON array in one " +
                       "Auth__ApiKeys environment variable); set each entry's properties separately, such as " +
                       "Auth__ApiKeys__0__Name and Auth__ApiKeys__0__KeyHash");
        }

        var entries = apiKeys.GetChildren().ToList();
        if (entries.Count == boundCount)
            return errors;

        var unreadable = 0;
        foreach (var entry in entries)
        {
            var problem = DescribeUnreadableEntry(entry);
            if (problem is null)
                continue;

            var name = entry[nameof(ApiKeyEntry.Name)];
            var label = string.IsNullOrWhiteSpace(name) ? $"ApiKeys[{entry.Key}]" : $"ApiKeys[{entry.Key}] ('{name}')";
            errors.Add($"{label}: could not be read because {problem}");
            unreadable++;
        }

        if (unreadable == 0)
            errors.Add($"ApiKeys: {entries.Count} entries are configured but only {boundCount} could be read");

        return errors;
    }

    /// <summary>Explains why the binder cannot read <paramref name="entry"/>, or returns null when it can.</summary>
    private static string? DescribeUnreadableEntry(IConfigurationSection entry)
    {
        if (!entry.GetChildren().Any())
            return entry.Value is null ? null : "it is a single value rather than an object with Name, KeyHash, and Scopes";

        var invalid = new List<string>();
        foreach (var property in typeof(ApiKeyEntry).GetProperties())
        {
            try
            {
                entry.GetSection(property.Name).Get(property.PropertyType);
            }
            catch (InvalidOperationException)
            {
                invalid.Add(property.Name);
            }
        }

        return invalid.Count switch
        {
            0 => null,
            1 => $"{invalid[0]} has an invalid value",
            _ => $"{string.Join(" and ", invalid)} have invalid values"
        };
    }
}
