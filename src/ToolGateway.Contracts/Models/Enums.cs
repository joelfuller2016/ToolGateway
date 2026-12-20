namespace ToolGateway.Contracts.Models;

/// <summary>
/// Categorizes the type of health check being performed on a plugin.
/// </summary>
public enum HealthCheckCategory
{
    /// <summary>Health check verifying network or service connectivity.</summary>
    Connectivity,

    /// <summary>Health check verifying external dependency availability.</summary>
    Dependencies,

    /// <summary>Health check verifying configuration correctness.</summary>
    Configuration,

    /// <summary>Health check verifying runtime state and resource availability.</summary>
    Runtime
}

/// <summary>
/// Categorizes the scope and intent of a plugin test.
/// </summary>
public enum TestCategory
{
    /// <summary>
    /// Isolated unit tests with no external dependencies: in-process code and stand-ins only, never a plugin's
    /// daemon, container, installation or the running gateway's routes. They are the only tests of a disabled
    /// plugin that run; the others report a skip.
    /// </summary>
    Unit,

    /// <summary>Integration tests that verify interactions between components.</summary>
    Integration,

    /// <summary>Lightweight smoke tests that verify basic functionality.</summary>
    Smoke,

    /// <summary>End-to-end tests that exercise the full plugin workflow.</summary>
    EndToEnd
}

/// <summary>
/// Categorizes the type of documentation instruction a plugin provides.
/// </summary>
public enum InstructionCategory
{
    /// <summary>Initial setup and installation instructions.</summary>
    Setup,

    /// <summary>General usage guidance and examples.</summary>
    Usage,

    /// <summary>Configuration reference and option descriptions.</summary>
    Configuration,

    /// <summary>Troubleshooting steps and common issue resolution.</summary>
    Troubleshooting,

    /// <summary>API reference documentation for developers.</summary>
    Api
}

/// <summary>
/// Represents the lifecycle status of a plugin within the gateway.
/// </summary>
public enum PluginStatus
{
    /// <summary>Plugin is registered but not yet loaded into memory.</summary>
    Unloaded,

    /// <summary>Plugin is currently being initialized.</summary>
    Initializing,

    /// <summary>Plugin is fully initialized and ready to handle requests.</summary>
    Ready,

    /// <summary>Plugin encountered an error and is not operational.</summary>
    Error,

    /// <summary>Plugin has been explicitly disabled by configuration or shutdown.</summary>
    Disabled
}
