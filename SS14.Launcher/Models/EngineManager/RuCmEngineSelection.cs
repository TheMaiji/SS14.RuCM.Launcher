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

    // The official hub advertises the server's HTTP registration address.
    // Route that listing to the existing HTTPS endpoint before connecting.
    internal static string ResolveHubAddress(string address, string? hubAddress)
    {
        const string registeredAddress = "ss14://91.214.70.21:1212/";
        return address == registeredAddress
            && hubAddress is "https://hub.spacestation14.com/" or "https://hub.fallback.spacestation14.com/"
            ? ConfigConstants.RuCmTrustedServer
            : address;
    }

    public static bool IsTrustedServer(string address) =>
        UriHelper.TryParseSs14Uri(address, out var uri)
        && uri.Scheme == UriHelper.SchemeSs14s
        && SameEndpoint(UriHelper.GetServerInfoAddress(uri));

    private static bool SameEndpoint(Uri? actual) =>
        actual != null && actual.UserInfo.Length == 0 && actual.Fragment.Length == 0 && actual.Equals(TrustedInfo);
}
