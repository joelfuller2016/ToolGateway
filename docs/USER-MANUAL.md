# ToolGateway User Manual

> **Version:** 1.0 | **Last Updated:** 2026-03-27
> A complete guide for users with no prior experience.

---

## Table of Contents

1. [What is ToolGateway?](#1-what-is-toolgateway)
2. [Getting Started](#2-getting-started)
3. [Dashboard](#3-dashboard)
4. [Managing Plugins](#4-managing-plugins)
5. [Setting Up the API Proxy](#5-setting-up-the-api-proxy)
6. [Testing APIs](#6-testing-apis)
7. [Viewing Proxy Logs](#7-viewing-proxy-logs)
8. [Running Tests](#8-running-tests)
9. [Settings](#9-settings)
10. [Setup & Health Checks](#10-setup--health-checks)
11. [Help & Documentation](#11-help--documentation)
12. [Configuration Reference](#12-configuration-reference)
13. [Adding a New Plugin](#13-adding-a-new-plugin)
14. [Adding a New Proxy API](#14-adding-a-new-proxy-api)
15. [Troubleshooting](#15-troubleshooting)
16. [API Reference](#16-api-reference)

---

## 1. What is ToolGateway?

ToolGateway is a **central hub** that connects all your local tools and services together. Think of it like a switchboard that:

- **Proxies requests** to your local apps (Resume Builder, Job Scraper, ZeroRouter, etc.) through a single URL
- **Manages plugins** like OpenCLI (browser automation) and FlareSolverr (Cloudflare bypass)
- **Monitors health** of all connected services
- **Logs traffic** so you can see what requests are flowing between services
- **Runs tests** to verify everything is working

**Example:** Instead of remembering that Resume Builder runs on port 5255, you access it through ToolGateway at `http://localhost:5234/proxy/resume-builder/`.

---

## 2. Getting Started

### Prerequisites

- Windows 10/11
- .NET 10 SDK installed
- Node.js 18+ (for OpenCLI plugin)

### Starting ToolGateway

```bash
cd C:\Users\joelf\ToolGateway\src\ToolGateway.Host
dotnet run
```

ToolGateway starts on **http://localhost:5234**.

### What Happens on Startup

1. Database is created (if first run) with default proxy configurations
2. All plugin repositories are auto-updated from GitHub (git pull)
3. Plugins are initialized (OpenCLI daemon starts, FlareSolverr binary starts)
4. Proxy routes are loaded from the database
5. The web UI becomes available

### Opening the Web UI

Open your browser and go to: **http://localhost:5234**

You'll see the Dashboard with an overview of all plugins and system health.

---

## 3. Dashboard

The Dashboard is your home screen. It shows:

### System Health

A badge at the top shows overall health:
- **Healthy** (green) - All plugins are running or intentionally disabled
- **Unhealthy** (red) - One or more plugins have errors

### Quick Stats

Four cards showing:
- **Plugins** - Total number of registered plugins
- **Ready** - How many plugins are running and ready
- **Tests** - Total number of tests available to run
- **Last Refresh** - When the data was last updated

### Plugin Cards

Each plugin appears as a card showing:
- Name and version
- Status (Ready, Disabled, Error, etc.)
- Description of what it does
- Author and tags

---

## 4. Managing Plugins

Navigate to **Plugins** in the left sidebar.

### Currently Installed Plugins

#### OpenCLI
- **What it does:** AI-powered browser automation. Makes any website controllable from the command line.
- **Status indicators:** Shows if the daemon is running, if the Chrome extension is connected, and the installed version.
- **Auto-managed:** The gateway auto-clones the repo and runs `npm install` on startup.

#### FlareSolverr
- **What it does:** Bypasses Cloudflare protection for web scraping. Required by the Job Scraper for sites like Glassdoor and ZipRecruiter.
- **Status indicators:** Shows if the service is running on port 8191, the binary path, and any errors.
- **Auto-managed:** The gateway auto-starts the binary on startup.

### Updating a Plugin

1. Click the **"Update from Git"** button on any plugin card
2. Wait for the spinner to finish
3. The result shows:
   - How many files changed
   - How many new commits were pulled
   - Whether the post-install command (e.g., `npm install`) succeeded

Plugins are also auto-updated every time ToolGateway starts.

### Plugin Status Meanings

| Status | Color | Meaning |
|--------|-------|---------|
| Ready | Green | Plugin is running and working |
| Disabled | Gray | Plugin is turned off in configuration |
| Error | Red | Plugin failed to start - check logs |
| Initializing | Blue | Plugin is starting up |
| Unloaded | Gray | Plugin registered but not yet loaded |

---

## 5. Setting Up the API Proxy

The API Proxy is ToolGateway's core feature. It acts as a reverse proxy, forwarding requests to your local services.

Navigate to **API Proxy** in the left sidebar.

### Why Use the Proxy?

Instead of remembering different ports for each app:
```
Resume Builder:    http://localhost:5255
Job Email Tracker: http://localhost:5253
ZeroRouter:        http://localhost:5256
```

You use one URL with friendly names:
```
Resume Builder:    http://localhost:5234/proxy/resume-builder/
Job Email Tracker: http://localhost:5234/proxy/job-email-tracker/
ZeroRouter:        http://localhost:5234/proxy/zerorouter/
```

### Adding a New Proxy API

1. Click **"Add API"**
2. Fill in the form:

| Field | What to Enter | Example |
|-------|--------------|---------|
| **Name** | A short, URL-friendly name (no spaces) | `my-api` |
| **Base URL** | The full URL where the service runs | `http://localhost:8080` |
| **Description** | What this service does (optional) | `My custom REST API` |
| **Timeout** | Max seconds to wait for a response (1-300) | `30` |
| **Enabled** | Whether the proxy route is active | Checked |

3. (Optional) Add **Default Headers** - these are automatically added to every request forwarded to this API:
   - Click **"+"** to add a header
   - Enter the header name and value (e.g., `Authorization` / `Bearer my-token`)
   - Click **"X"** to remove a header

4. Click **"Save"**

The API is immediately available at `http://localhost:5234/proxy/{name}/`.

### Editing an Existing API

1. Find the API card in the list
2. Click **"Edit"**
3. Change any field (except the name)
4. Click **"Save"**

### Deleting an API

1. Find the API card
2. Click **"Delete"**
3. The proxy route is immediately removed

### Pre-configured APIs

ToolGateway comes with these APIs already configured:

| Name | URL | Timeout | Description |
|------|-----|---------|-------------|
| `resume-builder` | http://localhost:5255 | 30s | Resume Builder - ATS scoring, PDF export |
| `job-email-tracker` | http://localhost:5253 | 30s | Job Email Tracker - Gmail scanning |
| `zerorouter` | http://localhost:5256 | 60s | ZeroRouter - AI routing, 178+ models |

---

## 6. Testing APIs

Navigate to **API Tester** in the left sidebar.

The API Tester lets you send HTTP requests to any configured proxy API directly from your browser.

### Sending a Request

1. **Select an API** from the dropdown (e.g., "zerorouter")
2. **Choose the HTTP method** (GET, POST, PUT, DELETE, etc.)
3. **Enter the path** (e.g., `/v1/models`)
4. (Optional) **Add headers** by expanding the Headers section
5. (Optional for POST/PUT) **Enter a request body** in JSON format
6. Click **"Send"**

### Reading the Response

The response panel shows:
- **Status code** with color coding:
  - Green = 200-299 (success)
  - Red = 400-499 (client error) or 500-599 (server error)
  - Blue = anything else
- **Duration** in milliseconds
- **Response Headers** (click to expand)
- **Response Body** (scrollable)

### Example: List AI Models

1. Select "zerorouter"
2. Method: GET
3. Path: `/v1/models`
4. Click Send
5. You'll see a JSON list of available AI models

### Example: Send a Chat Request

1. Select "zerorouter"
2. Method: POST
3. Path: `/v1/chat/completions`
4. Body:
```json
{
  "model": "auto",
  "messages": [
    {"role": "user", "content": "Hello!"}
  ]
}
```
5. Click Send

---

## 7. Viewing Proxy Logs

Navigate to **Proxy Logs** in the left sidebar.

Every request that goes through the proxy is logged here so you can monitor traffic and debug issues.

### Filtering Logs

Use the filter bar at the top to narrow down entries:

| Filter | Options |
|--------|---------|
| **API** | All APIs, or pick a specific one |
| **Method** | All Methods, GET, POST, PUT, DELETE, PATCH |
| **Status** | All Status, 2xx Success, 4xx Client Error, 5xx Server Error |
| **URL Search** | Type text to filter by URL |

### Reading a Log Entry

Each row shows:
- **Status code** (colored badge)
- **HTTP method** (yellow text)
- **API name** (tag)
- **Request URL**
- **Duration** (in ms)
- **Timestamp**

### Viewing Details

Click on any log entry to expand it and see:
- The full forwarded URL
- Request headers and body
- Response headers and body
- Any error messages

### Managing Logs

- **Refresh** - Manually reload the log list
- **Clear** - Delete all logs (they are stored in memory only and are lost on restart)

Logs auto-update in real time as new requests come through.

---

## 8. Running Tests

Navigate to **Tests** in the left sidebar.

ToolGateway includes built-in tests to verify that plugins and configurations are working correctly.

### Available Tests

Tests are organized by plugin:

#### OpenCLI Tests
| Test | What It Checks |
|------|---------------|
| config-valid | Configuration values are within valid ranges |
| node-installed | Node.js is installed and accessible |
| daemon-startup | The OpenCLI daemon can start |
| daemon-reachable | The daemon responds to HTTP requests |
| extension-connected | Chrome extension is connected |
| ... | (more tests for specific features) |

#### FlareSolverr Tests
| Test | What It Checks |
|------|---------------|
| config-valid | Configuration values are valid |
| binary-exists | flaresolverr.exe exists at the configured path |
| service-reachable | FlareSolverr responds to health checks |

### Running Tests

- **Run All Tests** - Click the button at the top to run everything
- **Run Plugin Tests** - Click "Run" next to a plugin name to run only that plugin's tests
- **Run Single Test** - Click "Run" next to any individual test

### Reading Results

Results stream in as they complete:
- **P** (green) = Passed
- **F** (red) = Failed - click to see the error message
- **-** (gray) = Not yet run

The summary bar at the top shows total Passed / Failed / Pending counts.

---

## 9. Settings

Navigate to **Settings** in the left sidebar.

Settings has two tabs:

### Proxy APIs Tab

Same interface as the API Proxy page - add, edit, and delete proxy configurations.

### App Settings Tab

Key-value settings that control ToolGateway behavior.

#### Default Settings

| Key | Value | What It Controls |
|-----|-------|-----------------|
| `Proxy:MaxLogEntries` | 1000 | Maximum number of proxy log entries kept in memory |
| `Proxy:MaxBodyLogSize` | 8192 | Maximum size (in bytes) of request/response bodies captured in logs |

#### Adding a Custom Setting

1. Click **"Add Setting"**
2. Fill in:
   - **Key** - A unique identifier (e.g., `MyApp:ApiKey`)
   - **Value** - The setting value
   - **Category** - Groups settings together (e.g., "Proxy", "General", "MyApp")
   - **Description** - What this setting does (optional)
3. Click **"Save"**

Settings are stored in the SQLite database and persist across restarts.

---

## 10. Setup & Health Checks

Navigate to **Setup** in the left sidebar.

### Pre-flight Checks

The Setup page runs automated checks to verify your system is configured correctly:

| Check | What It Verifies |
|-------|-----------------|
| Node.js Installed | `node --version` returns a valid version |
| npm Installed | `npm --version` returns a valid version |
| OpenCLI Installed | The opencli package is globally installed |
| Daemon Running | The OpenCLI daemon is listening on port 19825 |
| Extension Connected | Chrome extension is communicating with the daemon |

Click **"Re-run Checks"** to refresh all checks.

### OpenCLI Management

- **Install/Reinstall** - Installs the OpenCLI npm package globally
- **Restart Daemon** - Stops and restarts the daemon process
- **Extension Status** - Shows if the Chrome extension is connected

### Documentation

The Setup page also includes tabbed documentation:
- **Setup** - Initial installation steps
- **Usage** - How to use the features
- **Configuration** - All configuration options
- **Troubleshooting** - Common problems and solutions
- **API** - Endpoint documentation

---

## 11. Help & Documentation

Navigate to **Help** in the left sidebar.

The Help page provides documentation organized by feature:

### ToolGateway (Core)
- Architecture overview
- How to run the gateway
- Core API endpoints
- Health check endpoints
- How to create a new plugin

### API Proxy
- Configuration methods
- Testing endpoints
- Monitoring logs
- Header injection
- Status codes

### OpenCLI
- Setup instructions
- Daemon management
- Chrome extension
- Command execution

### FlareSolverr
- Binary installation
- Session management
- Cloudflare bypass usage
- Troubleshooting

---

## 12. Configuration Reference

### appsettings.json

The main configuration file is at:
```
C:\Users\joelf\ToolGateway\src\ToolGateway.Host\appsettings.json
```

#### Complete Structure

```json
{
  "Plugins": {
    "OpenCli": {
      "Enabled": true,
      "RepositoryUrl": "https://github.com/jackwener/opencli.git",
      "LocalPath": "C:\\Users\\joelf\\.opencli-repo",
      "DaemonPort": 19825,
      "DaemonAutoStart": true,
      "CommandTimeoutSeconds": 120,
      "PostInstallCommand": "npm install --production"
    },
    "FlareSolverr": {
      "Enabled": true,
      "LocalPath": "C:\\Users\\joelf\\.flaresolverr",
      "BaseUrl": "http://localhost:8191",
      "TimeoutSeconds": 60,
      "AutoStart": true,
      "Headless": true
    }
  },
  "Proxy": {
    "MaxLogEntries": 1000,
    "MaxBodyLogSize": 8192,
    "Apis": [
      {
        "Name": "resume-builder",
        "BaseUrl": "http://localhost:5255",
        "Description": "Resume Builder",
        "Enabled": true,
        "TimeoutSeconds": 30
      }
    ]
  }
}
```

#### Plugin Settings Explained

| Setting | Type | Description |
|---------|------|-------------|
| `Enabled` | bool | Whether the plugin starts on gateway startup |
| `RepositoryUrl` | string | GitHub URL for auto-update (null to skip) |
| `LocalPath` | string | Where the plugin files are stored locally |
| `PostInstallCommand` | string | Command to run after git pull (e.g., `npm install`) |
| `DaemonPort` | int | Port the OpenCLI daemon listens on |
| `DaemonAutoStart` | bool | Whether to auto-start the daemon |
| `CommandTimeoutSeconds` | int | Max time for OpenCLI commands |
| `BaseUrl` | string | FlareSolverr service URL |
| `TimeoutSeconds` | int | Max time for FlareSolverr solve requests |
| `AutoStart` | bool | Whether to auto-start the FlareSolverr binary |
| `Headless` | bool | Run FlareSolverr's browser without a visible window |

#### Proxy Settings Explained

| Setting | Type | Description |
|---------|------|-------------|
| `MaxLogEntries` | int | Max proxy log entries kept in memory (default: 1000) |
| `MaxBodyLogSize` | int | Max request/response body size logged in bytes (default: 8192) |
| `Apis[].Name` | string | URL-friendly name used in `/proxy/{name}/` |
| `Apis[].BaseUrl` | string | Where to forward requests (must be http or https) |
| `Apis[].Description` | string | Human-readable description |
| `Apis[].Enabled` | bool | Whether the proxy route is active |
| `Apis[].TimeoutSeconds` | int | Max seconds to wait for upstream response |
| `Apis[].DefaultHeaders` | object | Headers automatically added to forwarded requests |

---

## 13. Adding a New Plugin

This is for developers who want to add a new tool to ToolGateway.

### Step 1: Create the Plugin Project

```bash
cd C:\Users\joelf\ToolGateway\src
mkdir ToolGateway.Plugins.MyPlugin
```

Create `ToolGateway.Plugins.MyPlugin.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <ProjectReference Include="..\ToolGateway.Contracts\ToolGateway.Contracts.csproj" />
  </ItemGroup>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
```

### Step 2: Create the Config Class

```csharp
using ToolGateway.Contracts;

public sealed class MyPluginConfig : IPluginConfig
{
    public bool Enabled { get; set; } = true;
    public string? RepositoryUrl { get; set; }
    public string? LocalPath { get; set; }
    public string? Version { get; set; }
    public string? PostInstallCommand { get; set; }

    // Add your custom settings here:
    public int Port { get; set; } = 9090;
}
```

### Step 3: Create the Plugin Class

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

public sealed class MyPlugin : PluginBase<MyPluginConfig>
{
    public MyPlugin(ILogger<MyPlugin> logger) : base(logger) { }

    public override PluginMetadata Metadata { get; } = new(
        Name: "myplugin",
        DisplayName: "My Plugin",
        Description: "What my plugin does",
        Version: "1.0.0",
        RepositoryUrl: null,
        Author: "Your Name",
        Tags: ["tag1", "tag2"]);

    public override void RegisterServices(IServiceCollection services) { }

    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/myplugin").WithTags("MyPlugin");

        group.MapGet("/status", () => Results.Ok(new { Status = "Running" }))
            .WithName("GetMyPluginStatus");
    }
}
```

### Step 4: Wire It Up in Program.cs

Add to the Host project file:
```xml
<ProjectReference Include="..\ToolGateway.Plugins.MyPlugin\ToolGateway.Plugins.MyPlugin.csproj" />
```

Add to Program.cs (follow the existing pattern):
```csharp
// Add using
using ToolGateway.Plugins.MyPlugin;

// Register services (before Build())
builder.Services.AddSingleton<MyPlugin>();
builder.Services.Configure<MyPluginConfig>(
    builder.Configuration.GetSection("Plugins:MyPlugin"));

// Register plugin (after Build())
var myPlugin = app.Services.GetRequiredService<MyPlugin>();
var myConfig = app.Services.GetRequiredService<IOptions<MyPluginConfig>>().Value;
await pluginManager.RegisterPlugin(myPlugin, myConfig);

// Register routes
myPlugin.RegisterRoutes(app);
```

### Step 5: Add Configuration

Add to `appsettings.json`:
```json
{
  "Plugins": {
    "MyPlugin": {
      "Enabled": true,
      "Port": 9090
    }
  }
}
```

### Step 6: Build and Run

```bash
cd C:\Users\joelf\ToolGateway\src\ToolGateway.Host
dotnet build
dotnet run
```

Your plugin will appear on the Dashboard and Plugins pages.

---

## 14. Adding a New Proxy API

There are three ways to add a new proxy API:

### Method 1: Through the Web UI (Easiest)

1. Open **http://localhost:5234** in your browser
2. Click **"API Proxy"** in the sidebar
3. Click **"Add API"**
4. Fill in:
   - **Name:** `my-service` (no spaces, lowercase)
   - **Base URL:** `http://localhost:8080` (where your service runs)
   - **Description:** `My awesome service`
   - **Timeout:** `30`
   - **Enabled:** checked
5. Click **Save**
6. Your service is now available at `http://localhost:5234/proxy/my-service/`

### Method 2: Through the REST API

```bash
curl -X POST http://localhost:5234/api/proxy/apis \
  -H "Content-Type: application/json" \
  -d '{
    "name": "my-service",
    "baseUrl": "http://localhost:8080",
    "description": "My awesome service",
    "enabled": true,
    "timeoutSeconds": 30,
    "defaultHeaders": {}
  }'
```

### Method 3: Through appsettings.json (Permanent)

Add to the `Proxy.Apis` array in `appsettings.json`:

```json
{
  "Proxy": {
    "Apis": [
      {
        "Name": "my-service",
        "BaseUrl": "http://localhost:8080",
        "Description": "My awesome service",
        "Enabled": true,
        "TimeoutSeconds": 30
      }
    ]
  }
}
```

**Note:** The `appsettings.json` entries are only seeded on the very first run (when the database is empty). After that, all proxy configuration is stored in the SQLite database. Use the UI or API for changes after the first run.

### Using Your Proxy API

Once configured, any request to:
```
http://localhost:5234/proxy/my-service/any/path?query=value
```
Is forwarded to:
```
http://localhost:8080/any/path?query=value
```

The `/proxy/my-service` prefix is stripped before forwarding. Headers, body, and query parameters are all passed through. Any default headers you configured are automatically added.

---

## 15. Troubleshooting

### ToolGateway Won't Start

**Symptom:** `dotnet run` fails with an error.

**Check:**
1. Make sure .NET 10 SDK is installed: `dotnet --version`
2. Make sure port 5234 is not in use: `netstat -ano | findstr :5234`
3. If a previous instance is running, kill it first

### Plugin Shows "Error" Status

**Symptom:** A plugin appears red on the Dashboard.

**Check for OpenCLI:**
1. Go to Setup page and run pre-flight checks
2. Make sure Node.js is installed: `node --version`
3. Try reinstalling: click "Reinstall OpenCLI" on the Setup page

**Check for FlareSolverr:**
1. Go to `http://localhost:5234/api/flaresolverr/status`
2. Check `startError` field for details
3. Make sure `flaresolverr.exe` exists in `C:\Users\joelf\.flaresolverr\`
4. If missing, download from GitHub: https://github.com/FlareSolverr/FlareSolverr/releases

### Proxy Returns 404

**Symptom:** `http://localhost:5234/proxy/my-api/...` returns 404.

**Check:**
1. Verify the API name matches exactly (case-sensitive): `GET /api/proxy/apis`
2. Verify the API is enabled
3. Verify the upstream service is actually running on the configured port

### Proxy Returns 503

**Symptom:** `http://localhost:5234/proxy/my-api/...` returns 503.

**Check:**
1. The API is disabled. Go to API Proxy page and enable it.

### Proxy Returns Connection Error

**Symptom:** Proxy log shows a forwarding error.

**Check:**
1. The upstream service is not running - start it
2. The Base URL is wrong - check the port number
3. The timeout is too low - increase it in the API Proxy settings

### FlareSolverr Binary Not Found

**Symptom:** FlareSolverr status shows "Binary not found".

**Fix:**
1. Download `flaresolverr_windows_x64.zip` from: https://github.com/FlareSolverr/FlareSolverr/releases
2. Extract to `C:\Users\joelf\.flaresolverr\`
3. Restart ToolGateway

### Plugin Auto-Update Fails

**Symptom:** Startup log shows "git clone failed" or "git pull failed".

**Check:**
1. The repository URL is correct
2. You have internet access
3. Git is installed: `git --version`
4. The local path directory exists and is writable

### Logs Are Empty

**Symptom:** Proxy Logs page shows nothing.

**This is normal if:**
1. No requests have been made through the proxy yet
2. ToolGateway was recently restarted (logs are in-memory only)

---

## 16. API Reference

### Service Discovery

Find all configured APIs and their health:
```
GET http://localhost:5234/api/discovery
```

Response:
```json
{
  "gateway": "http://localhost:5234",
  "apis": [
    {
      "name": "resume-builder",
      "proxyUrl": "http://localhost:5234/proxy/resume-builder",
      "directUrl": "http://localhost:5255",
      "healthy": true,
      "description": "Resume Builder"
    }
  ]
}
```

### Health Checks

| Endpoint | Purpose |
|----------|---------|
| `GET /health` | Full system health |
| `GET /health/live` | Is the process running? (always 200 if reachable) |
| `GET /health/ready` | Is the system ready to serve requests? |
| `GET /health/plugins` | Individual plugin health |

### Plugin Endpoints

```
GET  /api/plugins                         List all plugins
GET  /api/plugins/{name}                  Plugin details
GET  /api/plugins/{name}/instructions     Plugin documentation
```

### OpenCLI Plugin Endpoints

```
GET  /api/opencli/status     Daemon and installation status
GET  /api/opencli/commands   Available CLI commands
POST /api/opencli/run        Execute a command
POST /api/opencli/explore    Explore a website
POST /api/opencli/update     Git pull + npm install
GET  /api/opencli/logs       Daemon logs
POST /api/opencli/install    Install/reinstall npm package
POST /api/opencli/restart    Restart daemon
```

### FlareSolverr Plugin Endpoints

```
GET    /api/flaresolverr/status             Service health and version
POST   /api/flaresolverr/solve              Bypass Cloudflare for a URL
GET    /api/flaresolverr/sessions           List active browser sessions
POST   /api/flaresolverr/sessions           Create a browser session
DELETE /api/flaresolverr/sessions/{id}      Destroy a browser session
POST   /api/flaresolverr/restart            Restart the daemon
```

#### Example: Solve a Cloudflare-protected URL

```bash
curl -X POST http://localhost:5234/api/flaresolverr/solve \
  -H "Content-Type: application/json" \
  -d '{
    "url": "https://www.glassdoor.com/Job/jobs.htm",
    "cmd": "request.get"
  }'
```

### Proxy Management Endpoints

```
GET    /api/proxy/apis            List all proxy APIs
GET    /api/proxy/apis/{name}     Get one API config
POST   /api/proxy/apis            Create or update API
DELETE /api/proxy/apis/{name}     Delete API
GET    /api/proxy/logs            Get proxy logs (?apiName= optional)
DELETE /api/proxy/logs            Clear all logs
```

### Settings Endpoints

```
GET    /api/settings                Get all (?category= optional)
GET    /api/settings/categories     List setting categories
GET    /api/settings/{key}          Get one setting
POST   /api/settings                Create/update setting
DELETE /api/settings/{key}          Delete setting
```

### Test Endpoints

```
GET  /api/tests                      List all available tests
POST /api/tests/run                  Run all tests
POST /api/tests/{plugin}/run         Run plugin tests
POST /api/tests/{plugin}/{test}/run  Run single test
```

---

## Quick Reference Card

| What You Want To Do | Where To Go |
|---------------------|------------|
| See system overview | Dashboard |
| Add a new service to the proxy | API Proxy > Add API |
| Test an API request | API Tester |
| See all traffic going through the proxy | Proxy Logs |
| Check if plugins are working | Tests > Run All |
| Update a plugin from GitHub | Plugins > Update from Git |
| Change proxy or app settings | Settings |
| Install or restart OpenCLI | Setup |
| Read documentation | Help |

| Common URLs | |
|------------|---|
| ToolGateway UI | http://localhost:5234 |
| API Docs (OpenAPI) | http://localhost:5234/openapi/v1.json |
| Health Check | http://localhost:5234/health |
| Service Discovery | http://localhost:5234/api/discovery |
| Proxy format | http://localhost:5234/proxy/{api-name}/{path} |
