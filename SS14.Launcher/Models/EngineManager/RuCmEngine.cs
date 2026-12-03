using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using RuCm.Distribution;
using Serilog;
using SS14.Launcher.Utility;

namespace SS14.Launcher.Models.EngineManager;

internal static class RuCmEngine
{
    private static readonly HttpClient CdnClient = HappyEyeballsHttp.CreateHttpClient(autoRedirect: false);

    public static bool IsRuCmVersion(string version) =>
        version.Contains("-rucm.", StringComparison.OrdinalIgnoreCase);

    public static bool SupportsCurrentPlatform() => RidUtility.FindBestRid([ManifestFormat.Platform]) != null;

    public static async Task<VerifiedEngine> InstallAsync(
        string channel, string compatibilityVersion, CancellationToken cancel)
    {
        if (!SupportsCurrentPlatform())
            throw new NoEngineForPlatformException("RuCM Enhanced is available for Windows x64.");

        using var manifestKeyStream = typeof(RuCmEngine).Assembly.GetManifestResourceStream("RuCM.ManifestKey")!;
        using var manifestKeyBytes = new MemoryStream();
        manifestKeyStream.CopyTo(manifestKeyBytes);
        var manifestKey = ManifestFormat.ImportPublicKey(manifestKeyBytes.ToArray());
        var archiveKey = ManifestFormat.ImportPublicKey(File.ReadAllBytes(LauncherPaths.PathRuCmPublicKey));

        var distribution = new EngineDistribution(CdnClient, manifestKey, archiveKey,
            LauncherPaths.DirRuCmEngineInstallations, LauncherPaths.DirRuCmEngineState, TimeProvider.System);
        var engine = await distribution.InstallAsync(channel, compatibilityVersion, cancel);
        Log.Information("Verified RuCM engine {BuildId} from {Channel} publication {Sequence} (cached manifest: {Cached})",
            engine.Manifest.BuildId, channel, engine.Manifest.Sequence, engine.CachedManifest);
        return engine;
    }
}
