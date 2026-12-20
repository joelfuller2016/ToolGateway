using ToolGateway.Contracts.Models;

namespace ToolGateway.Host.Services;

/// <summary>
/// Provides documentation instructions for the API Proxy gateway feature.
/// </summary>
public static class ProxyInstructions
{
    public static List<PluginInstruction> GetAll() =>
    [
        .. GetSetupInstructions(),
        .. GetUsageInstructions(),
        .. GetConfigurationInstructions(),
        .. GetTroubleshootingInstructions(),
        .. GetApiInstructions()
    ];

    public static List<PluginInstruction> GetSetupInstructions() =>
    [
        new PluginInstruction(
            Title: "Overview",
            Content: """
                The API Proxy is a pass-through gateway that forwards HTTP requests to
                any configured backend API. Every request and response is logged with
                full headers and body capture.

                Use it to:
                - Route all your local apps through a single gateway
                - Inspect and debug API traffic between services
                - Test API endpoints interactively from the UI
                - Add default headers (auth tokens, API keys) to outgoing requests
                """,
            Category: InstructionCategory.Setup,
            Order: 1),

        new PluginInstruction(
            Title: "How It Works",
            Content: """
                The proxy uses YARP (Yet Another Reverse Proxy) IHttpForwarder for
                high-performance direct forwarding.

                Request flow:
                1. Client sends request to /proxy/{apiName}/{path}
                2. ProxyLoggingMiddleware captures the request body and headers
                3. ProxyApiRegistry resolves the destination base URL
                4. YARP forwards the request to the backend API
                5. Response is captured and logged
                6. Response is returned to the client unchanged

                The proxy handles streaming, header forwarding, HTTP/2, and connection
                pooling automatically via YARP.
                """,
            Category: InstructionCategory.Setup,
            Order: 2),

        new PluginInstruction(
            Title: "Pre-Configured APIs",
            Content: """
                Three APIs are pre-configured out of the box:

                resume-builder    http://localhost:5255
                  ATS scoring, PDF export, cover letters, job fit analysis

                job-email-tracker http://localhost:5253
                  Gmail scanning, AI categorization, kanban board, analytics

                zerorouter        http://localhost:3000
                  OpenAI-compatible AI routing, 178+ models, live benchmarking

                Add more APIs from the API Proxy Config page or by editing
                appsettings.json under the "Proxy" section.
                """,
            Category: InstructionCategory.Setup,
            Order: 3)
    ];

    public static List<PluginInstruction> GetUsageInstructions() =>
    [
        new PluginInstruction(
            Title: "Making Proxy Requests",
            Content: """
                Send any HTTP request to:

                  /proxy/{apiName}/{path}

                Examples:
                  GET  /proxy/zerorouter/v1/models
                  POST /proxy/resume-builder/api/resume/parse
                  GET  /proxy/job-email-tracker/api/emails?page=1

                The {apiName} is the name you configured for the API.
                Everything after it becomes the path forwarded to the backend.

                All HTTP methods are supported: GET, POST, PUT, PATCH, DELETE,
                HEAD, OPTIONS.
                """,
            Category: InstructionCategory.Usage,
            Order: 1),

        new PluginInstruction(
            Title: "Default Headers",
            Content: """
                Each API can have default headers that are automatically added to
                every forwarded request. Common uses:

                - Authorization: Bearer <token>
                - X-API-Key: <key>
                - Content-Type: application/json

                Default headers are only added if the client request does not
                already include that header. Client headers always take precedence,
                except the gateway's own credential: X-API-Key, and an Authorization
                header the gateway authenticated with (a tgk_ key, or an OAuth token
                when Auth:Jwt is configured), are removed before forwarding, so the
                backend's default credential applies instead.

                Configure default headers in the API Proxy Config page or in
                appsettings.json:

                  "DefaultHeaders": {
                    "Authorization": "Bearer my-token",
                    "X-Custom": "value"
                  }
                """,
            Category: InstructionCategory.Usage,
            Order: 2),

        new PluginInstruction(
            Title: "API Tester Page",
            Content: """
                The API Tester page (/api-tester) provides an interactive UI to
                test API calls through the proxy:

                1. Select an API from the dropdown
                2. Choose the HTTP method (GET, POST, PUT, etc.)
                3. Enter the path (e.g. /v1/models)
                4. Optionally add request headers
                5. For POST/PUT/PATCH, enter a request body
                6. Click Send

                The response shows status code, duration, headers, and full body.
                Every request made through the tester is also logged in Proxy Logs.
                """,
            Category: InstructionCategory.Usage,
            Order: 3),

        new PluginInstruction(
            Title: "Proxy Logs Page",
            Content: """
                The Proxy Logs page (/proxy-logs) shows every request that has
                passed through the gateway:

                - Filter by API name, HTTP method, status code, or search text
                - Click any entry to expand full details
                - See request and response headers side by side
                - See request and response bodies
                - View the destination URL the request was forwarded to
                - Duration in milliseconds for each request

                Logs are stored in memory (up to MaxLogEntries, default 1000).
                They reset when the app restarts.
                """,
            Category: InstructionCategory.Usage,
            Order: 4)
    ];

    public static List<PluginInstruction> GetConfigurationInstructions() =>
    [
        new PluginInstruction(
            Title: "appsettings.json Structure",
            Content: """
                All proxy configuration lives under the "Proxy" key:

                  {
                    "Proxy": {
                      "MaxLogEntries": 1000,
                      "MaxBodyLogSize": 8192,
                      "Apis": [
                        {
                          "Name": "my-api",
                          "BaseUrl": "http://localhost:8080",
                          "Description": "My backend API",
                          "Enabled": true,
                          "TimeoutSeconds": 30,
                          "DefaultHeaders": {
                            "Authorization": "Bearer token"
                          }
                        }
                      ]
                    }
                  }
                """,
            Category: InstructionCategory.Configuration,
            Order: 1),

        new PluginInstruction(
            Title: "API Config Fields",
            Content: """
                Name            Required  Unique identifier, used in /proxy/{name}/...
                BaseUrl         Required  Backend URL (e.g. http://localhost:3000)
                Description     Optional  Shown in the UI for reference
                Enabled         Default: true    Disabled APIs return 503
                TimeoutSeconds  Default: 30      Per-request timeout
                DefaultHeaders  Default: {}      Headers added to every request
                """,
            Category: InstructionCategory.Configuration,
            Order: 2),

        new PluginInstruction(
            Title: "Log Settings",
            Content: """
                MaxLogEntries   Default: 1000
                  Maximum number of log entries kept in memory.
                  Oldest entries are dropped when the limit is reached.

                MaxBodyLogSize  Default: 8192 (8 KB)
                  Maximum size of request/response bodies captured in logs.
                  Bodies larger than this are truncated with "...[truncated]".
                  Only text-based content types are captured (JSON, XML, text).
                  Binary content (images, files) is never logged.
                """,
            Category: InstructionCategory.Configuration,
            Order: 3)
    ];

    public static List<PluginInstruction> GetTroubleshootingInstructions() =>
    [
        new PluginInstruction(
            Title: "API Not Configured (404)",
            Content: """
                Error: {"error": "API 'name' not configured."}

                The API name in the URL does not match any configured API.
                Check the spelling and case of the API name. Names are
                case-insensitive.

                Verify your APIs: GET /api/proxy/apis
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 1),

        new PluginInstruction(
            Title: "API Disabled (503)",
            Content: """
                Error: {"error": "API 'name' is disabled."}

                The API is configured but has Enabled set to false.
                Re-enable it from the API Proxy Config page or set
                "Enabled": true in appsettings.json.
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 2),

        new PluginInstruction(
            Title: "Backend Unreachable",
            Content: """
                If requests return connection errors or timeouts:

                1. Verify the backend is running on the configured port
                2. Check the BaseUrl is correct (http vs https, port number)
                3. Increase TimeoutSeconds for slow backends
                4. Check the Proxy Logs for error details
                5. Try hitting the backend directly to confirm it responds
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 3),

        new PluginInstruction(
            Title: "Missing Request/Response Body in Logs",
            Content: """
                Body capture only works for text-based content types:
                  application/json, text/plain, text/html,
                  text/xml, application/xml,
                  application/x-www-form-urlencoded

                Binary content (images, PDFs, etc.) is intentionally skipped.
                Bodies larger than MaxBodyLogSize are truncated.
                """,
            Category: InstructionCategory.Troubleshooting,
            Order: 4)
    ];

    public static List<PluginInstruction> GetApiInstructions() =>
    [
        new PluginInstruction(
            Title: "Proxy Pass-Through",
            Content: """
                ANY /proxy/{apiName}/{**path}
                  Forwards the request to the configured backend API.
                  All HTTP methods, headers, and body are forwarded.
                  Response is returned unchanged.
                """,
            Category: InstructionCategory.Api,
            Order: 1),

        new PluginInstruction(
            Title: "Config Management API",
            Content: """
                GET    /api/proxy/apis          List all configured APIs
                GET    /api/proxy/apis/{name}   Get a single API config
                POST   /api/proxy/apis          Add or update an API config
                DELETE /api/proxy/apis/{name}   Remove an API config

                POST body example:
                  {
                    "name": "my-api",
                    "baseUrl": "http://localhost:8080",
                    "description": "My API",
                    "enabled": true,
                    "timeoutSeconds": 30,
                    "defaultHeaders": {}
                  }
                """,
            Category: InstructionCategory.Api,
            Order: 2),

        new PluginInstruction(
            Title: "Log API",
            Content: """
                GET    /api/proxy/logs              Get all log entries (newest first)
                GET    /api/proxy/logs?apiName=x    Filter logs by API name
                DELETE /api/proxy/logs              Clear all log entries
                """,
            Category: InstructionCategory.Api,
            Order: 3)
    ];
}
