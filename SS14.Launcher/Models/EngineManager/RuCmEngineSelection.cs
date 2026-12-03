using System;

namespace SS14.Launcher.Models.EngineManager;

internal static class RuCmEngineSelection
{
    public static bool UseEnhanced(
        string serverEngineVersion, Uri requestedInfo, Uri? responseInfo, string? trustedServerAddress,
        string? mode, bool supportsEnhanced)
    {
        if (!supportsEnhanced || serverEngineVersion != RuCmEngine.CompatibilityVersion ||
            (!string.IsNullOrEmpty(mode) && !string.Equals(mode, "enhanced", StringComparison.OrdinalIgnoreCase)))
            return false;

        if (trustedServerAddress == null || !UriHelper.TryParseSs14Uri(trustedServerAddress, out var trustedServer) ||
            trustedServer.UserInfo.Length != 0 || trustedServer.Query.Length != 0 ||
            trustedServer.Fragment.Length != 0)
            return false;

        var trustedInfo = UriHelper.GetServerInfoAddress(trustedServer);
        if (trustedInfo.Scheme != Uri.UriSchemeHttps && !trustedInfo.IsLoopback)
            return false;

        return SameEndpoint(requestedInfo, trustedInfo) && SameEndpoint(responseInfo, trustedInfo);
    }

    private static bool SameEndpoint(Uri? actual, Uri expected) =>
        actual != null && actual.UserInfo.Length == 0 && actual.Fragment.Length == 0 && actual.Equals(expected);
}
