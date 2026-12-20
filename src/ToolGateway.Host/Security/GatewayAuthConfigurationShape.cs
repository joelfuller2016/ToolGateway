using System.Reflection;

namespace ToolGateway.Host.Security;

/// <summary>
/// Checks the raw shape of the <c>Auth</c> configuration section against <see cref="GatewayAuthOptions"/>. The
/// configuration binder is lenient in ways that change what the gateway does:
/// <list type="bullet">
///   <item>An explicit null becomes the type's default, so <c>"Enabled": null</c> turns authentication off.</item>
///   <item>A list or an object where a single value belongs is ignored, so <c>"Enabled": [false]</c> keeps true.</item>
///   <item>An object or a list given as one string is ignored, for example a JSON value in a single <c>Auth__Jwt</c>
///   or <c>Auth__ApiKeys</c> environment variable.</item>
///   <item>A list entry with a value it cannot convert is dropped.</item>
/// </list>
/// Each of these is reported, at startup and on reload, so the gateway never runs with settings other than the
/// configured ones. A null for a nullable setting (such as <c>Jwt:Authority</c> or <c>ExpiresAt</c>) or an empty list
/// means "not set" and is accepted. Messages name the setting but never repeat its value, which could be a
/// misplaced secret.
/// </summary>
internal static class GatewayAuthConfigurationShape
{
    /// <summary>Returns the shape errors of <paramref name="auth"/>, the <c>Auth</c> section; empty when it binds as configured.</summary>
    public static List<string> Check(IConfiguration auth)
    {
        ArgumentNullException.ThrowIfNull(auth);
        var errors = new List<string>();
        var root = GatewayAuthOptions.SectionName;

        if (auth is IConfigurationSection { Value: { } value } && !string.IsNullOrWhiteSpace(value) && !auth.GetChildren().Any())
        {
            errors.Add($"{root} is a single value rather than an object (for example a JSON value in one {root} environment " +
                       $"variable); set its settings separately, such as {root}__Enabled");
            return errors;
        }

        CheckObject(auth, typeof(GatewayAuthOptions), prefix: string.Empty, envPath: root, errors);
        return errors;
    }

    private static void CheckObject(IConfiguration section, Type type, string prefix, string envPath, List<string> errors)
    {
        var present = section.GetChildren().ToDictionary(c => c.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            // An omitted setting keeps its default; only settings that are present have a shape to check.
            if (present.TryGetValue(property.Name, out var child))
                CheckValue(child, property.PropertyType, $"{prefix}{property.Name}", $"{envPath}__{property.Name}", errors);
        }
    }

    private static void CheckValue(IConfigurationSection section, Type type, string name, string envPath, List<string> errors)
    {
        var hasChildren = section.GetChildren().Any();

        if (IsScalar(type))
        {
            if (hasChildren)
            {
                errors.Add($"{name} must be a single value, not a list or an object");
                return;
            }

            var nullable = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
            if (string.IsNullOrEmpty(section.Value) || (!nullable && string.IsNullOrWhiteSpace(section.Value)))
            {
                // The binder turns an empty non-nullable value into its default (false for a flag), not the default
                // the options declare.
                if (!nullable)
                    errors.Add($"{name} is empty; set it to {Expected(type)}, or leave it out to use the default");
                return;
            }

            if (type != typeof(string) && !CanBind(section, type))
                errors.Add($"{name} must be {Expected(type)}");
            return;
        }

        if (ElementType(type) is { } elementType)
        {
            if (!hasChildren)
            {
                // A null or empty value is an empty list ("ApiKeys": [] in JSON); any other value is a list given as one string.
                if (!string.IsNullOrWhiteSpace(section.Value))
                {
                    errors.Add($"{name} is a single value rather than a list (for example a JSON array in one {envPath} " +
                               $"environment variable); set each item separately, such as {envPath}__0" +
                               (IsScalar(elementType) ? string.Empty : $"__{FirstProperty(elementType)}"));
                }

                return;
            }

            foreach (var element in section.GetChildren())
                CheckElement(element, elementType, name, envPath, errors);
            return;
        }

        if (!hasChildren)
        {
            // A null object means "not set" (Jwt: null); any other value is an object given as one string.
            if (!string.IsNullOrWhiteSpace(section.Value))
            {
                errors.Add($"{name} is a single value rather than an object (for example a JSON value in one {envPath} " +
                           $"environment variable); set its properties separately, such as {envPath}__{FirstProperty(type)}");
            }

            return;
        }

        CheckObject(section, type, $"{name}:", envPath, errors);
    }

    private static void CheckElement(IConfigurationSection element, Type elementType, string listName, string envPath, List<string> errors)
    {
        var hasChildren = element.GetChildren().Any();
        var label = $"{listName}[{element.Key}]";

        if (IsScalar(elementType))
        {
            if (hasChildren)
                errors.Add($"{label} must be a single value, not a list or an object");
            return;
        }

        if (!hasChildren)
        {
            // A null entry binds as an empty one, which the semantic validation then reports field by field.
            if (!string.IsNullOrWhiteSpace(element.Value))
            {
                errors.Add($"{label} is a single value rather than an object; set its properties separately, such as " +
                           $"{envPath}__{element.Key}__{FirstProperty(elementType)}");
            }

            return;
        }

        // Entries are easier to find by their name, when it can be read.
        if (elementType.GetProperty(nameof(ApiKeyEntry.Name)) is not null && element[nameof(ApiKeyEntry.Name)] is { Length: > 0 } entryName)
            label = $"{label} ('{entryName}')";

        CheckObject(element, elementType, $"{label}: ", $"{envPath}__{element.Key}", errors);
    }

    // Values the binder converts from a single string; everything else is a list or an object.
    private static bool IsScalar(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying == typeof(string) || underlying.IsPrimitive || underlying.IsEnum || underlying == typeof(decimal) ||
               underlying == typeof(DateTimeOffset) || underlying == typeof(DateTime) || underlying == typeof(TimeSpan) ||
               underlying == typeof(Guid) || underlying == typeof(Uri);
    }

    private static Type? ElementType(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

    private static string FirstProperty(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).First(p => p.CanWrite).Name;

    // The binder's own conversion, so the check accepts exactly what binding accepts.
    private static bool CanBind(IConfigurationSection section, Type type)
    {
        try
        {
            section.Get(type);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string Expected(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(bool))
            return "true or false";
        if (underlying == typeof(DateTimeOffset) || underlying == typeof(DateTime))
            return "a date and time such as 2030-01-01T00:00:00Z";
        return "a valid value";
    }
}
