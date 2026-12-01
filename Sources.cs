using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace ScreenBeat;

sealed class MediaSource(Dispatcher dispatcher) : IDisposable
{
    static readonly Color DefaultAccent = Color.FromRgb(151, 221, 193);
    readonly Dictionary<Session, long> playing = new();
    Manager? manager;
    Session? selected;
    long order, revision;
    bool disposed;
    public event Action<Track?>? Changed;

    public async Task Start()
    {
        var result = await Manager.RequestAsync();
        if (disposed) return;
        manager = result;
        manager.SessionsChanged += SessionsChanged;
        manager.CurrentSessionChanged += CurrentChanged;
        Refresh();
    }

    void SessionsChanged(Manager sender, SessionsChangedEventArgs args) => dispatcher.InvokeAsync(Refresh);
    void CurrentChanged(Manager sender, CurrentSessionChangedEventArgs args) => dispatcher.InvokeAsync(Refresh);
    void PlaybackChanged(Session sender, PlaybackInfoChangedEventArgs args) => dispatcher.InvokeAsync(Refresh);
    void PropertiesChanged(Session sender, MediaPropertiesChangedEventArgs args) =>
        dispatcher.InvokeAsync(() => { if (sender == selected) LoadTrack(sender); });

    void Refresh()
    {
        if (disposed || manager == null) return;
        var sessions = manager.GetSessions();
        foreach (var old in playing.Keys.Except(sessions).ToArray())
        {
            old.PlaybackInfoChanged -= PlaybackChanged;
            playing.Remove(old);
        }

        foreach (var session in sessions)
        {
            if (playing.TryAdd(session, 0)) session.PlaybackInfoChanged += PlaybackChanged;
            if (session.GetPlaybackInfo()?.PlaybackStatus == Playback.Playing)
            {
                if (playing[session] == 0) playing[session] = ++order;
            }
            else playing[session] = 0;
        }

        var current = manager.GetCurrentSession();
        var next = current != null && playing.GetValueOrDefault(current) > 0
            ? current
            : playing.Where(pair => pair.Value > 0).OrderByDescending(pair => pair.Value)
                .Select(pair => pair.Key).FirstOrDefault();

        if (next == selected) return;
        if (selected != null) selected.MediaPropertiesChanged -= PropertiesChanged;
        selected = next;
        revision++;
        if (next == null) Changed?.Invoke(null);
        else
        {
            next.MediaPropertiesChanged += PropertiesChanged;
            LoadTrack(next);
        }
    }

    async void LoadTrack(Session session)
    {
        long version = ++revision;
        var app = MusicServices.Identify(session.SourceAppUserModelId);
        var track = new Track("Воспроизведение", "", null, DefaultAccent, app);
        try
        {
            var properties = await session.TryGetMediaPropertiesAsync();
            if (properties != null && version == revision)
            {
                track = track with
                {
                    Title = string.IsNullOrWhiteSpace(properties.Title) ? track.Title : properties.Title,
                    Artist = properties.Artist ?? "",
                    Service = MusicServices.Identify(session.SourceAppUserModelId, properties.Title, properties.AlbumTitle, properties.Subtitle)
                };
                bool browserPlaceholder = (app is MusicService.Chrome or MusicService.Edge)
                    && MusicServices.TrackTitle(properties.Title) == "Воспроизведение";
                if (properties.Thumbnail != null && !browserPlaceholder)
                {
                    using var stream = await properties.Thumbnail.OpenReadAsync();
                    if (version != revision) return;
                    using var input = stream.AsStreamForRead();
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = input;
                    bitmap.DecodePixelWidth = 64;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    track = track with { Art = bitmap, Accent = SampleAccent(bitmap) };
                }
            }
        }
        catch (Exception) when (!disposed) { /* A closed player or invalid artwork can race the read. */ }
        catch (Exception) when (disposed) { return; }
        if (!disposed && version == revision) Changed?.Invoke(track);
    }

    static Color SampleAccent(BitmapSource bitmap)
    {
        var rgb = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int stride = rgb.PixelWidth * 4;
        var pixels = new byte[stride * rgb.PixelHeight];
        rgb.CopyPixels(pixels, stride, 0);
        int best = 0;
        Color chosen = DefaultAccent;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            int score = max - min;
            if (pixels[i + 3] < 220 || max < 145 || score <= best) continue;
            best = score;
            chosen = Color.FromRgb((byte)((r + 110) * 255 / 365),
                (byte)((g + 110) * 255 / 365), (byte)((b + 110) * 255 / 365));
        }
        return chosen;
    }

    public void Dispose()
    {
        disposed = true;
        if (manager != null)
        {
            manager.SessionsChanged -= SessionsChanged;
            manager.CurrentSessionChanged -= CurrentChanged;
        }
        foreach (var session in playing.Keys) session.PlaybackInfoChanged -= PlaybackChanged;
        if (selected != null) selected.MediaPropertiesChanged -= PropertiesChanged;
    }
}

sealed class NotificationSource : IDisposable
{
    readonly DateTimeOffset started = DateTimeOffset.Now;
    readonly Dispatcher dispatcher;
    readonly UserNotificationListener? listener;
    bool disposed;
    readonly HashSet<uint> inspected = new();
    bool subscribed, polling;
    public event Action<Message>? Received;
    public event Action<string>? Diagnostic;

    public NotificationSource(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        try
        {
            _ = Windows.ApplicationModel.Package.Current.Id;
            listener = UserNotificationListener.Current;
        }
        catch (Exception) { listener = null; }
    }

    public UserNotificationListenerAccessStatus? Status
    {
        get
        {
            try { return listener?.GetAccessStatus(); }
            catch (Exception) { return null; }
        }
    }

    public async Task Request()
    {
        if (listener != null) await listener.RequestAccessAsync();
    }

    public void RefreshSubscription(bool allowed)
    {
        if (listener == null || subscribed == allowed) return;
        try
        {
            if (allowed) listener.NotificationChanged += OnChange;
            else listener.NotificationChanged -= OnChange;
            subscribed = allowed;
        }
        catch (Exception)
        {
            Diagnostic?.Invoke("Windows не запустила подписку на события уведомлений.");
        }
    }

    void OnChange(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        if (args.ChangeKind != UserNotificationChangedKind.Added) return;
        dispatcher.InvokeAsync(() => Read(args.UserNotificationId));
    }

    public async void Poll()
    {
        if (disposed || polling || listener == null || Status != UserNotificationListenerAccessStatus.Allowed) return;
        polling = true;
        try
        {
            var notifications = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            if (disposed || Status != UserNotificationListenerAccessStatus.Allowed) return;
            foreach (var notification in notifications.OrderBy(item => item.CreationTime))
                Read(notification);
        }
        catch (Exception)
        {
            if (!disposed) Diagnostic?.Invoke("Windows не отдала список уведомлений.");
        }
        finally { polling = false; }
    }

    void Read(uint id)
    {
        if (disposed || inspected.Contains(id) || Status != UserNotificationListenerAccessStatus.Allowed) return;
        try
        {
            if (listener!.GetNotification(id) is { } notification) Read(notification);
        }
        catch (Exception) { /* Windows can remove the notification before the read. */ }
    }

    void Read(UserNotification notification)
    {
        try
        {
            if (notification.CreationTime < started || !inspected.Add(notification.Id)) return;
            var app = notification.AppInfo;
            bool discord = string.Equals(app.AppUserModelId, "com.squirrel.Discord.Discord", StringComparison.OrdinalIgnoreCase);
            var appId = app.AppUserModelId;
            string? displayName = null;
            try { displayName = app.DisplayInfo.DisplayName; }
            catch (Exception) { /* Windows may no longer have an installed display name for this app. */ }
            var browser = NotificationSites.BrowserName(appId, displayName);

            var binding = notification.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
            var elements = binding?.GetTextElements() ?? [];
            int attribution = -1;
            for (int i = 0; i < elements.Count; i++)
            {
                if (elements[i].Hints.TryGetValue("placement", out var value)
                    && string.Equals(value, "attribution", StringComparison.OrdinalIgnoreCase))
                {
                    attribution = i;
                    break;
                }
            }

            var site = discord ? "Discord" : null;
            if (browser != null)
            {
                // Chromium writes the origin after title and body; some Windows projections omit the placement hint.
                if (attribution >= 0)
                    site = NotificationSites.FromOrigin(elements[attribution].Text);
                else if (elements.Count == 3 && browser is "Chrome" or "Edge" or "Brave" or "Opera" or "Vivaldi")
                {
                    site = NotificationSites.FromOrigin(elements[2].Text, requireQualifiedHost: true);
                    if (site != null) attribution = 2;
                }
            }

            var source = NotificationSites.DisplaySource(site, browser, displayName, appId);
            Diagnostic?.Invoke($"Получено от: {source} · текстовых полей: {elements.Count}");
            var texts = elements.Where((element, index) => index != attribution).Select(element => element.Text).ToArray();
            Received?.Invoke(new Message(notification.Id, source, texts.FirstOrDefault(), string.Join(" ", texts.Skip(1))));
        }
        catch (Exception) { /* A malformed notification must not interrupt delivery of the others. */ }
    }

    public void Dispose()
    {
        disposed = true;
        RefreshSubscription(false);
    }
}









