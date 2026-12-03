using System;

namespace SS14.Launcher.Models.EngineManager;

internal static class RuCmEngineSelection
{
    private static readonly Uri TrustedInfo = UriHelper.GetServerInfoAddress(ConfigConstants.RuCmTrustedServer);
    public const int Stable = 0;
    public const int Experimental = 1;
    public const int Standard = 2;

    public static string? SelectChannel(Uri requestedInfo, Uri? responseInfo, int mode, bool supportsEnhanced)
    {
        if (!supportsEnhanced || !SameEndpoint(requestedInfo) || !SameEndpoint(responseInfo))
            return null;

        return mode switch
        {
            Stable => "stable",
            Experimental => "experimental",
            _ => null
        };
    }

    private static bool SameEndpoint(Uri? actual) =>
        actual != null && actual.UserInfo.Length == 0 && actual.Fragment.Length == 0 && actual.Equals(TrustedInfo);
}
