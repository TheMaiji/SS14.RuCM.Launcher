using Serilog;
using SS14.Launcher.Utility;

namespace SS14.Launcher.Models.EngineManager;

/// <summary>
/// Which Robust builds the launcher downloads for the engine version a server asks for.
/// Stored as an int in <see cref="Data.CVars.EngineChannel"/>.
/// </summary>
public enum EngineChannel
{
    /// <summary>The original Space Wizards builds.</summary>
    Standard = 0,

    /// <summary>Stable RuCM engine builds.</summary>
    Stable = 1,

    /// <summary>Experimental RuCM engine builds.</summary>
    Experimental = 2,
}

public static class EngineChannelHelpers
{
    public static EngineChannel FromCVar(int value)
    {
        return value is >= 0 and <= 2 ? (EngineChannel)value : EngineChannel.Standard;
    }

    /// <summary>
    /// The configured build manifest for the channel, or null when none is set up yet.
    /// </summary>
    public static UrlFallbackSet? ConfiguredManifest(this EngineChannel channel)
    {
        return channel switch
        {
            EngineChannel.Stable => ConfigConstants.RuCMStableEngineManifest,
            EngineChannel.Experimental => ConfigConstants.RuCMExperimentalEngineManifest,
            _ => ConfigConstants.RobustBuildsManifest,
        };
    }

    /// <summary>
    /// Whether the channel has its own builds. A RuCM channel without a manifest uses the standard builds.
    /// </summary>
    public static bool IsAvailable(this EngineChannel channel) => channel.ConfiguredManifest() != null;

    /// <summary>
    /// The manifest to download from: the channel's own one, or the standard one as a fallback.
    /// </summary>
    public static UrlFallbackSet ManifestOrFallback(this EngineChannel channel)
    {
        if (channel.ConfiguredManifest() is { } manifest)
            return manifest;

        Log.Warning("Engine channel {Channel} has no build manifest configured, using standard builds", channel);
        return ConfigConstants.RobustBuildsManifest;
    }
}
