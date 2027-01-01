using PfSearch.Core.Model;

namespace PfSearch.Core.Api;

/// <summary>
/// The versions of the plugin API, for a plugin and a server of different ages: what a feature needs from the server, and
/// what this plugin was built for. See "Versions" in pfsear.ch's docs/plugin-api.md.
/// </summary>
public static class ApiVersions
{
    /// <summary>Changing who sees a recruitment.</summary>
    public const int Audience = 1;

    /// <summary>Hearing of changes as they happen (<see cref="LiveUpdates"/>).</summary>
    public const int LiveUpdates = 2;

    /// <summary>Asking the party whether they can make it before anyone else sees a planned recruitment.</summary>
    public const int AskFirst = 3;

    /// <summary>The version this plugin was built for.</summary>
    public const int Plugin = AskFirst;

    /// <summary>Whether the server said it knows a feature: one that doesn't would ignore it without an error.</summary>
    public static bool Supports(this Me? me, int version) => me != null && me.ApiVersion >= version;

    /// <summary>The server no longer takes what this plugin sends.</summary>
    public static bool NeedsNewerPlugin(this Me? me) => me != null && me.OldestApiVersion > Plugin;
}
