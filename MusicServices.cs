using System;

namespace ScreenBeat;

enum MusicService { Unknown, Vk, Yandex, Spotify, Chrome, Edge }

static class MusicServices
{
    public static MusicService Identify(string? appId, params string?[] metadata)
    {
        if (appId?.StartsWith("Spotify", StringComparison.OrdinalIgnoreCase) == true)
            return MusicService.Spotify;
        var source = Match(appId);
        if (source != MusicService.Unknown) return source;

        foreach (var field in metadata)
        {
            source = Match(field);
            if (source != MusicService.Unknown) return source;
        }

        if (appId?.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase) == true
            || appId?.Equals("Google Chrome", StringComparison.OrdinalIgnoreCase) == true)
            return MusicService.Chrome;
        if (appId?.StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase) == true
            || appId?.Equals("Microsoft Edge", StringComparison.OrdinalIgnoreCase) == true)
            return MusicService.Edge;
        return MusicService.Unknown;
    }

    static MusicService Match(string? label)
    {
        var value = label?.Trim();
        if (value == null) return MusicService.Unknown;
        // A browser may publish an origin or a page title with a site-name suffix.
        int separator = value.LastIndexOf(" — ", StringComparison.Ordinal);
        if (separator >= 0) value = value[(separator + 3)..].Trim();
        if (value.Contains('/') && Uri.TryCreate(value.Contains("://") ? value : "https://" + value,
                          UriKind.Absolute, out var uri) && uri.Scheme == "https"
            && uri.UserInfo.Length == 0 && uri.IsDefaultPort)
            value = uri.IdnHost;

        return value.ToLowerInvariant() switch
        {
            "vk" or "вконтакте" or "vk музыка" or "вк музыка" or "vk music"
                or "vk.com" or "www.vk.com" or "m.vk.com" or "music.vk.com" => MusicService.Vk,
            "яндекс музыка" or "яндекс.музыка" or "yandex music"
                or "music.yandex.ru" or "music.yandex.com" or "music.yandex.kz" or "music.yandex.by" => MusicService.Yandex,
            "spotify" or "open.spotify.com" or "spotify.com" or "www.spotify.com" => MusicService.Spotify,
            _ => MusicService.Unknown
        };
    }

    public static string TrackTitle(string? title)
    {
        var trimmed = title?.Trim();
        return trimmed?.ToLowerInvariant() switch
        {
            null or "" or "chrome" or "google chrome" or "msedge" or "microsoft edge"
                or "главная" or "home" or "новая вкладка" or "new tab" => "Воспроизведение",
            _ => trimmed
        };
    }

    public static string DisplayName(MusicService service) => service switch
    {
        MusicService.Vk => "VK Музыка",
        MusicService.Yandex => "Яндекс Музыка",
        MusicService.Spotify => "Spotify",
        MusicService.Chrome => "Google Chrome",
        MusicService.Edge => "Microsoft Edge",
        _ => "Воспроизведение"
    };
}


