using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing.Patterns;
using ModelContextProtocol.Protocol;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>Shared pieces of the MCP endpoint tests.</summary>
internal static class McpTestSupport
{
    private const string InitializeRequest =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"toolgateway-tests","version":"1.0"}}}""";

    /// <summary>A fresh random key of 64 hex characters.</summary>
    public static string NewApiKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Configuration holding only <see cref="GatewayMcpEndpoint.ApiKeySetting"/>, or nothing for null.</summary>
    public static IConfiguration ConfigWithKey(string? value)
    {
        var settings = new Dictionary<string, string?>();
        if (value is not null)
            settings[GatewayMcpEndpoint.ApiKeySetting] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    /// <summary>POSTs a JSON-RPC initialize request, with the given Authorization header value if not null.</summary>
    public static async Task<HttpResponseMessage> PostInitializeAsync(
        HttpClient http, Uri endpoint, string? authorization, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(InitializeRequest, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (authorization is not null)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return await http.SendAsync(request, ct);
    }

    /// <summary>Text of the first text block of a tool result, or an empty string.</summary>
    public static string FirstText(CallToolResult result) =>
        result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    /// <summary>Parses a successful tool result's JSON text, or records why it cannot and returns null.</summary>
    public static JsonDocument? ParseSuccess(CallToolResult result, string tool, List<string> errors)
    {
        var text = FirstText(result);
        if (result.IsError == true)
        {
            errors.Add($"{tool} returned an error result: {text}");
            return null;
        }
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            errors.Add($"{tool} did not return JSON text");
            return null;
        }
    }

    /// <summary>Whether a route lies under <see cref="GatewayMcpEndpoint.Route"/>.</summary>
    public static bool IsMcpRoute(RouteEndpoint route) =>
        route.RoutePattern.PathSegments.Count > 0
        && route.RoutePattern.PathSegments[0].Parts is [RoutePatternLiteralPart literal]
        && string.Equals(literal.Content, GatewayMcpEndpoint.Route.Trim('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets a property by name, ignoring case, so the check does not depend on the serializer's naming policy.</summary>
    public static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
