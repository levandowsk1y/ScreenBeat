using System;

namespace ScreenBeat;

static class NotificationSites
{
    public static string DisplaySource(string? site, string? browser, string? displayName, string? appId)
    {
        if (site != null) return site;
        if (browser != null) return $"{browser} · сайт не определён";
        if (!string.IsNullOrWhiteSpace(displayName)) return displayName.Trim();
        return string.IsNullOrWhiteSpace(appId) ? "Приложение Windows" : appId;
    }

    public static string? BrowserName(string? appId, string? displayName)
    {
        var label = displayName?.Trim().ToLowerInvariant();
        if (appId?.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase) == true || label == "google chrome")
            return "Chrome";
        if (appId?.StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase) == true || label == "microsoft edge")
            return "Edge";
        if (appId?.StartsWith("Mozilla.Firefox", StringComparison.OrdinalIgnoreCase) == true
            || label is "firefox" or "mozilla firefox")
            return "Firefox";
        return label switch
        {
            "brave" or "brave browser" => "Brave",
            "opera" or "opera gx" => "Opera",
            "vivaldi" => "Vivaldi",
            _ => null
        };
    }

    public static string? FromOrigin(string? input, bool requireQualifiedHost = false)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var origin = input.Trim();
        if (!origin.Contains("://")) origin = "https://" + origin;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http")
            || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/"
            || uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;

        var host = uri.IdnHost.TrimEnd('.');
        if (uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            return null;
        if (requireQualifiedHost && !host.Contains('.')) return null;
        if (!uri.IsDefaultPort) return uri.Authority;
        return host switch
        {
            "web.telegram.org" => "Telegram",
            "discord.com" or "www.discord.com" => "Discord",
            _ => host
        };
    }
}

