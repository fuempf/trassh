using System.Reflection;

namespace Web;

/// <summary>
/// The application version, taken from the entry assembly (set centrally in
/// Directory.Build.props). Falls back to "dev" when no version is stamped.
/// </summary>
public static class TrasshVersion
{
    public static string Value { get; } = Resolve();

    private static string Resolve()
    {
        var informational = typeof(TrasshVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (string.IsNullOrWhiteSpace(informational)) return "dev";

        // Strip any "+<sha>" source-control suffix that the SDK appends.
        int plus = informational.IndexOf('+');
        return plus > 0 ? informational[..plus] : informational;
    }
}
