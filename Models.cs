using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;
using Microsoft.Win32;

namespace ScreenBeat;

record Track(string Title, string Artist, ImageSource? Art, Color Accent, MusicService Service = MusicService.Unknown);
record Message(uint Id, string Service, string? Sender, string? Body);

sealed class Preferences
{
    static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenBeat", "settings.json");

    public bool Music { get; set; } = true;
    public MusicService BrowserMusicFallback { get; set; }
    public bool Notifications { get; set; } = true;
    public bool Preview { get; set; } = true;
    public int Seconds { get; set; } = 5;
    public bool Fullscreen { get; set; } = true;
    public bool ReducedMotion { get; set; }
    public bool PermissionIntroduced { get; set; }

    public static Preferences Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PathName)) ?? new();
            settings.Seconds = Math.Clamp(settings.Seconds, 3, 10);
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        File.WriteAllText(PathName + ".tmp", JsonSerializer.Serialize(this));
        File.Move(PathName + ".tmp", PathName, true);
    }
}

sealed class PanelState(Preferences settings)
{
    readonly Queue<Message> waiting = new();
    readonly HashSet<uint> seen = new();
    long deadline;

    public Track? Track { get; set; }
    public Message? Current { get; private set; }
    public bool Enabled { get; private set; } = true;
    public object? Content
    {
        get
        {
            if (Current != null) return Current;
            if (!settings.Music || Track == null) return null;
            var fallback = settings.BrowserMusicFallback;
            return (Track.Service is MusicService.Chrome or MusicService.Edge)
                && (fallback is MusicService.Vk or MusicService.Yandex or MusicService.Spotify)
                ? Track with { Service = fallback }
                : Track;
        }
    }

    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        if (!enabled) Clear();
    }

    public void Clear()
    {
        Current = null;
        waiting.Clear();
    }

    public void HidePreviews()
    {
        if (Current is { } current) Current = Redact(current);
        var redacted = waiting.Select(Redact).ToArray();
        waiting.Clear();
        foreach (var message in redacted) waiting.Enqueue(message);
    }

    static Message Redact(Message message) => message with { Sender = null, Body = null };

    public void Add(Message message)
    {
        if (!seen.Add(message.Id) || !Enabled || !settings.Notifications) return;
        if (waiting.Count == 5) waiting.Dequeue();
        waiting.Enqueue(settings.Preview ? message : Redact(message));
    }

    public void Advance(bool suspended, long now, int introMilliseconds = 0)
    {
        if (suspended)
        {
            if (Current != null) deadline = now + settings.Seconds * 1000;
            return;
        }
        if (Current != null && now < deadline) return;
        Current = waiting.TryDequeue(out var next) ? next : null;
        deadline = now + settings.Seconds * 1000 + introMilliseconds;
    }
}






