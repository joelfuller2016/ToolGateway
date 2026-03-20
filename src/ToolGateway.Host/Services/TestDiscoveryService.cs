using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Host.Services;

/// <summary>
/// Discovers all <see cref="IPluginTest{TPlugin}"/> implementations via assembly scanning.
/// Results are cached on first access and reused for the lifetime of the service.
/// </summary>
public sealed class TestDiscoveryService : ITestDiscoveryService
{
    private readonly IServiceProvider _services;

    /// <summary>
    /// Lazily computed cache keyed by plugin name.
    /// </summary>
    private readonly ConcurrentDictionary<string, PluginTestGroup> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Stores the raw test instances keyed by plugin name for execution.
    /// </summary>
    private readonly ConcurrentDictionary<string, List<object>> _testInstances = new(StringComparer.OrdinalIgnoreCase);

    private volatile bool _discovered;
    private readonly object _discoveryLock = new();

    public TestDiscoveryService(IServiceProvider services)
    {
        _services = services;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, PluginTestGroup> DiscoverTests()
    {
        EnsureDiscovered();
        return _cache.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public IReadOnlyList<IPluginTest<TPlugin>> DiscoverTestsFor<TPlugin>() where TPlugin : class
    {
        EnsureDiscovered();

        var pluginTypeName = typeof(TPlugin).Name;

        // Search all cached test instances for those matching the requested TPlugin type.
        var results = new List<IPluginTest<TPlugin>>();

        foreach (var (_, tests) in _testInstances)
        {
            foreach (var test in tests)
            {
                if (test is IPluginTest<TPlugin> typed)
                {
                    results.Add(typed);
                }
            }
        }

        return results.AsReadOnly();
    }

    /// <summary>
    /// Returns all raw test instances for a given plugin name (for the runner).
    /// </summary>
    internal IReadOnlyList<object> GetTestInstancesForPlugin(string pluginName)
    {
        EnsureDiscovered();

        if (_testInstances.TryGetValue(pluginName, out var tests))
        {
            return tests.AsReadOnly();
        }

        return Array.Empty<object>();
    }

    /// <summary>
    /// Returns all raw test instances across all plugins (for the runner).
    /// </summary>
    internal IReadOnlyList<(string PluginName, object TestInstance)> GetAllTestInstances()
    {
        EnsureDiscovered();

        var all = new List<(string, object)>();
        foreach (var (name, tests) in _testInstances)
        {
            foreach (var t in tests)
            {
                all.Add((name, t));
            }
        }

        return all.AsReadOnly();
    }

    private void EnsureDiscovered()
    {
        if (_discovered)
            return;

        lock (_discoveryLock)
        {
            if (_discovered)
                return;

            ScanAssemblies();
            _discovered = true;
        }
    }

    private void ScanAssemblies()
    {
        var openGeneric = typeof(IPluginTest<>);

        // Scan all currently loaded assemblies.
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();

        foreach (var assembly in assemblies)
        {
            // Skip framework and system assemblies for performance.
            var name = assembly.GetName().Name;
            if (name is null
                || name.StartsWith("System", StringComparison.Ordinal)
                || name.StartsWith("Microsoft", StringComparison.Ordinal)
                || name.StartsWith("netstandard", StringComparison.Ordinal))
            {
                continue;
            }

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Some types may not be loadable; use what we can.
                types = ex.Types.Where(t => t is not null).ToArray()!;
            }

            foreach (var type in types)
            {
                if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition)
                    continue;

                // Check if this type implements IPluginTest<T> for some T.
                var pluginTestInterface = type.GetInterfaces()
                    .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == openGeneric);

                if (pluginTestInterface is null)
                    continue;

                // Extract the TPlugin type argument.
                var pluginType = pluginTestInterface.GetGenericArguments()[0];

                // Instantiate via DI.
                object instance;
                try
                {
                    instance = ActivatorUtilities.CreateInstance(_services, type);
                }
                catch
                {
                    // If we can't create it (missing dependencies), skip.
                    continue;
                }

                // Read properties from the test instance via the interface.
                var pluginNameProp = pluginTestInterface.GetProperty(nameof(IPluginTest<object>.PluginName));
                var testNameProp = pluginTestInterface.GetProperty(nameof(IPluginTest<object>.TestName));
                var categoryProp = pluginTestInterface.GetProperty(nameof(IPluginTest<object>.Category));

                if (pluginNameProp is null || testNameProp is null || categoryProp is null)
                    continue;

                var pluginName = (string)pluginNameProp.GetValue(instance)!;
                var testName = (string)testNameProp.GetValue(instance)!;
                var category = (TestCategory)categoryProp.GetValue(instance)!;

                // Store the instance.
                var instances = _testInstances.GetOrAdd(pluginName, _ => new List<object>());
                instances.Add(instance);

                // Build/update the PluginTestGroup.
                _cache.AddOrUpdate(
                    pluginName,
                    _ => CreateGroup(pluginName, testName, category),
                    (_, existing) => AddToGroup(existing, testName, category));
            }
        }
    }

    private static PluginTestGroup CreateGroup(string pluginName, string testName, TestCategory category)
    {
        var dict = new Dictionary<TestCategory, IReadOnlyList<string>>
        {
            [category] = new List<string> { testName }.AsReadOnly()
        };
        return new PluginTestGroup(pluginName, dict);
    }

    private static PluginTestGroup AddToGroup(PluginTestGroup existing, string testName, TestCategory category)
    {
        // Rebuild the dictionary with the new entry added.
        var mutable = existing.TestsByCategory.ToDictionary(
            kvp => kvp.Key,
            kvp => (IList<string>)kvp.Value.ToList());

        if (!mutable.TryGetValue(category, out var list))
        {
            list = new List<string>();
            mutable[category] = list;
        }

        list.Add(testName);

        var immutable = mutable.ToDictionary(
            kvp => kvp.Key,
            kvp => (IReadOnlyList<string>)((List<string>)kvp.Value).AsReadOnly());

        return new PluginTestGroup(existing.PluginName, immutable);
    }
}
