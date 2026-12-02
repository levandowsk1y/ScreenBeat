using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.ApplicationModel;
using Windows.UI.Notifications.Management;
using Forms = System.Windows.Forms;

namespace ScreenBeat;

sealed class App : Application
{
    readonly Preferences settings;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly bool demo, probe;
    PanelState state = null!;
    Overlay overlay = null!;
    MouseBattery? mouse;
    MouseChargeBadge mouseBadge = null!;
    readonly MouseChargeAlert batteryAlert = new();
    MouseCharge? demoCharge;
    MediaSource media = null!;
    NotificationSource notifications = null!;
    Forms.NotifyIcon tray = null!;
    Forms.ToolStripMenuItem toggle = null!;
    Window? settingsWindow;
    TextBlock? status, diagnostic;
    string lastNotificationDiagnostic = "Ожидание нового системного уведомления…";
    long nextPermissionCheck;
    bool notificationAccess;
    int sample, demoTrack;
    uint testMessageId = uint.MaxValue;

    App(string[] args)
    {
        demo = Array.IndexOf(args, "--demo") >= 0;
        probe = Array.IndexOf(args, "--probe") >= 0;
#if PORTABLE
        probe |= !demo && Array.IndexOf(args, "--smoke") < 0;
#endif
        settings = demo ? new() { Fullscreen = false } : Preferences.Load();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\ScreenBeat.5A476743", out bool firstInstance);
        if (!firstInstance) return 2;
        return new App(args).Run();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        state = new PanelState(settings);
        overlay = new Overlay();
        mouseBadge = new MouseChargeBadge();
        if (!demo) mouse = new MouseBattery();
        media = new MediaSource(Dispatcher);
        notifications = new NotificationSource(Dispatcher);
        media.Changed += track => { state.Track = track; UpdatePanel(); };
        notifications.Received += message =>
        {
            if (notificationAccess) Receive(message);
        };
        notifications.Diagnostic += value =>
        {
            lastNotificationDiagnostic = value;
            if (diagnostic != null) diagnostic.Text = value;
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Настройки", null, (_, _) => OpenSettings());
        toggle = new Forms.ToolStripMenuItem("Скрыть панель", null, (_, _) =>
        {
            state.SetEnabled(!state.Enabled);
            toggle!.Text = state.Enabled ? "Скрыть панель" : "Показывать панель";
            UpdatePanel(discardPreviousMessage: !state.Enabled);
        });
        menu.Items.Add(toggle);
        menu.Items.Add("Тестовое сообщение Discord", null, (_, _) =>
        {
            if (!state.Enabled || !settings.Notifications)
            {
                tray.ShowBalloonTip(3000, "ScreenBeat", "Включите панель и показ уведомлений в настройках.", Forms.ToolTipIcon.Info);
                return;
            }

            Receive(new Message(testMessageId--, "Discord", "Тест ScreenBeat",
                "Так будет выглядеть новое сообщение Discord."));
        });
        menu.Items.Add("Выход", null, (_, _) => Shutdown());
        tray = new Forms.NotifyIcon { Icon = LoadIcon(), Text = "ScreenBeat", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => OpenSettings();
        tray.BalloonTipClicked += (_, _) => OpenSettings();
        if (!demo && !probe && !settings.PermissionIntroduced)
            tray.ShowBalloonTip(4500, "ScreenBeat", "Чтобы включить уведомления, откройте настройки через значок в трее.", Forms.ToolTipIcon.Info);
        timer.Tick += (_, _) =>
        {
            if (Environment.TickCount64 >= nextPermissionCheck) RefreshPermission();
            UpdatePanel();
        };
        timer.Start();
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        SystemEvents.UserPreferenceChanged += PreferenceChanged;
        RefreshPermission();

        if (probe)
        {
            OpenSettings();
        }

        if (!demo)
        {
            try { await media.Start(); }
            catch (Exception ex)
            {
                if (Array.IndexOf(e.Args, "--smoke") >= 0)
                {
                    Console.Error.WriteLine(ex);
                    Shutdown(1);
                    return;
                }
                tray.Text = "ScreenBeat · медиасессии недоступны";
            }
        }
        else
        {
            menu.Items.Insert(0, new Forms.ToolStripMenuItem("Заряд мыши 10% · демо", null, (_, _) =>
            {
                demoCharge = new MouseCharge(42, true, Environment.TickCount64);
                UpdatePanel();
                demoCharge = demoCharge with { Percent = 10 };
                UpdatePanel();
            }));
            menu.Items.Insert(0, new Forms.ToolStripMenuItem("Пример сообщения", null, (_, _) =>
                Receive(new Message((uint)++sample, sample % 2 == 0 ? "Discord" : "Telegram",
                    "Анна", "Длинное сообщение для проверки переноса текста и возврата к текущему треку."))));
            menu.Items.Insert(0, new Forms.ToolStripMenuItem("Сменить трек", null, (_, _) =>
            {
                var service = (MusicService)(demoTrack++ % 3 + 1);
                state.Track = new Track("Тестовый трек", "Исполнитель", null, Color.FromRgb(146, 233, 201), service);
                UpdatePanel();
            }));
            menu.Items.Insert(0, new Forms.ToolStripMenuItem("Пауза", null, (_, _) =>
            {
                state.Track = null;
                UpdatePanel();
            }));
        }
        if (Array.IndexOf(e.Args, "--smoke") >= 0)
        {
            var exit = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            exit.Tick += (_, _) => { exit.Stop(); Shutdown(); };
            exit.Start();
            if (demo)
            {
                state.Track = new Track("Проверка отображения", "ScreenBeat", null, Colors.Aquamarine);
                UpdatePanel();
                var messageTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                messageTimer.Tick += (_, _) =>
                {
                    messageTimer.Stop();
                    Receive(new Message(1, "Telegram", "Анна", "Проверка перехода к сообщению."));
                };
                messageTimer.Start();
            }
        }
    }

    static System.Drawing.Icon LoadIcon()
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream("ScreenBeat.Icon");
        if (stream == null) return System.Drawing.SystemIcons.Application;
        using var icon = new System.Drawing.Icon(stream);
        return (System.Drawing.Icon)icon.Clone();
    }

    void Receive(Message message)
    {
        state.Add(message);
        UpdatePanel();
    }

    void DisplayChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(overlay.Position);
    void PreferenceChanged(object? sender, UserPreferenceChangedEventArgs e) => Dispatcher.InvokeAsync(overlay.Position);

    void UpdatePanel(bool discardPreviousMessage = false)
    {
        bool suspended = !state.Enabled || (settings.Fullscreen && Native.IsFullscreen());
        int introDuration = overlay.CanAnimateMessage && !settings.ReducedMotion && !discardPreviousMessage
            ? Overlay.MessageIntroMilliseconds : 0;
        state.Advance(suspended, Environment.TickCount64, introDuration);
        var content = suspended ? null : state.Content;
        bool compact = content is Track && Native.HasForegroundApp();
        overlay.Render(content, settings.ReducedMotion, discardPreviousMessage, compact);
        var charge = demo ? demoCharge : mouse?.Current;
        bool alert = batteryAlert.Update(charge, Environment.TickCount64);
        bool attached = overlay.UpdateBattery(charge, alert, settings.ReducedMotion);
        mouseBadge.Update(alert && !attached ? charge?.Percent : null, settings.ReducedMotion);
    }

    void RefreshPermission()
    {
        nextPermissionCheck = Environment.TickCount64 + 1000;
        var access = notifications.Status;
        bool allowed = access == UserNotificationListenerAccessStatus.Allowed;
        if (!allowed && notificationAccess && !demo)
        {
            state.Clear();
            UpdatePanel(discardPreviousMessage: true);
        }
        notificationAccess = allowed;
        notifications.RefreshSubscription(allowed);
        if (allowed && !demo) notifications.Poll();
        if (status != null)
            status.Text = access switch
            {
                UserNotificationListenerAccessStatus.Allowed => "Windows разрешает чтение уведомлений.",
                UserNotificationListenerAccessStatus.Denied => "Доступ отклонён. Измените разрешение в параметрах Windows.",
                UserNotificationListenerAccessStatus.Unspecified => "Доступ к уведомлениям ещё не выдан.",
                _ => "Доступ к уведомлениям недоступен. Запустите установленный пакет ScreenBeat."
            };
    }

    void Persist()
    {
        try { if (!demo) settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(settingsWindow!, "Не удалось сохранить настройки ScreenBeat.", "ScreenBeat");
        }
        UpdatePanel();
    }

    async void OpenSettings()
    {
        if (settingsWindow != null)
        {
            settingsWindow.Activate();
            return;
        }

        var stack = new StackPanel { Margin = new Thickness(24) };
        var window = new Window
        {
            Title = "Настройки ScreenBeat", Width = 480, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = stack, FontFamily = new FontFamily("Segoe UI"), FontSize = 14
        };
        settingsWindow = window;
        window.Closed += (_, _) => { settingsWindow = null; status = diagnostic = null; };
        stack.Children.Add(new TextBlock
        {
            Text = "Экранная панель", FontSize = 24, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 14)
        });
        AddCheck(stack, "Показывать музыку", settings.Music, value => settings.Music = value);
        var fallbackLabel = new TextBlock { Text = "Если браузер не указал музыкальный сервис" };
        stack.Children.Add(fallbackLabel);
        MusicService[] services = [MusicService.Unknown, MusicService.Vk, MusicService.Yandex, MusicService.Spotify];
        var fallback = new ComboBox { Margin = new Thickness(0, 3, 0, 8) };
        fallback.Items.Add("Без значка сервиса");
        foreach (var service in services[1..]) fallback.Items.Add(MusicServices.DisplayName(service));
        fallback.SelectedIndex = Math.Max(0, Array.IndexOf(services, settings.BrowserMusicFallback));
        System.Windows.Automation.AutomationProperties.SetLabeledBy(fallback, fallbackLabel);
        fallback.SelectionChanged += (_, _) =>
        {
            if (fallback.SelectedIndex < 0) return;
            settings.BrowserMusicFallback = services[fallback.SelectedIndex];
            Persist();
        };
        stack.Children.Add(fallback);
        AddCheck(stack, "Показывать системные уведомления", settings.Notifications, value =>
        {
            settings.Notifications = value;
            if (!value)
            {
                state.Clear();
                UpdatePanel(discardPreviousMessage: true);
            }
        });
        AddCheck(stack, "Показывать имя и текст сообщения", settings.Preview, value =>
        {
            settings.Preview = value;
            if (!value)
            {
                state.HidePreviews();
                UpdatePanel(discardPreviousMessage: true);
            }
        });
        var duration = new TextBlock { Text = $"Время показа · {settings.Seconds} сек.", Margin = new Thickness(0, 8, 0, 2) };
        stack.Children.Add(duration);
        var seconds = new Slider { Minimum = 3, Maximum = 10, TickFrequency = 1, IsSnapToTickEnabled = true, Value = settings.Seconds };
        seconds.ValueChanged += (_, args) =>
        {
            settings.Seconds = (int)args.NewValue;
            duration.Text = $"Время показа · {settings.Seconds} сек.";
            Persist();
        };
        stack.Children.Add(seconds);
        AddCheck(stack, "Скрывать поверх полноэкранных приложений", settings.Fullscreen, value => settings.Fullscreen = value);
        AddCheck(stack, "Уменьшить движение", settings.ReducedMotion, value => settings.ReducedMotion = value);

        var startup = new CheckBox { Content = "Запускать вместе с Windows", Margin = new Thickness(0, 5, 0, 5), IsEnabled = false };
        stack.Children.Add(startup);

        status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 15, 0, 8) };
        stack.Children.Add(status);
        var request = new Button
        {
            Content = "Запросить доступ к уведомлениям", HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 5, 10, 5)
        };
        request.Click += async (_, _) =>
        {
            request.IsEnabled = false;
            settings.PermissionIntroduced = true;
            Persist();
            try { await notifications.Request(); }
            catch (Exception) { MessageBox.Show(window, "Windows не смогла открыть запрос доступа.", "ScreenBeat"); }
            finally { RefreshPermission(); request.IsEnabled = true; }
        };
        stack.Children.Add(request);

        diagnostic = new TextBlock
        {
            Text = lastNotificationDiagnostic, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0)
        };
        stack.Children.Add(diagnostic);

        RefreshPermission();
        window.Show();
        window.Activate();

        try
        {
            var task = await StartupTask.GetAsync("ScreenBeatStartup");
            bool busy = true;
            void UpdateStartup()
            {
                busy = true;
                startup.IsChecked = task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
                startup.IsEnabled = task.State is StartupTaskState.Enabled or StartupTaskState.Disabled;
                startup.ToolTip = startup.IsEnabled ? null : "Измените состояние в параметрах автозагрузки Windows.";
                busy = false;
            }
            startup.Click += async (_, _) =>
            {
                if (busy) return;
                busy = true;
                startup.IsEnabled = false;
                try
                {
                    if (startup.IsChecked == true) await task.RequestEnableAsync();
                    else task.Disable();
                }
                catch (Exception) { MessageBox.Show(window, "Не удалось изменить автозагрузку.", "ScreenBeat"); }
                finally { UpdateStartup(); }
            };
            UpdateStartup();
        }
        catch (Exception) { startup.ToolTip = "Автозагрузка доступна в установленном пакете ScreenBeat."; }
    }

    void AddCheck(Panel panel, string title, bool value, Action<bool> update)
    {
        var check = new CheckBox { Content = title, IsChecked = value, Margin = new Thickness(0, 5, 0, 5) };
        check.Click += (_, _) => { update(check.IsChecked == true); Persist(); };
        panel.Children.Add(check);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        timer.Stop();
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        SystemEvents.UserPreferenceChanged -= PreferenceChanged;
        notifications?.Dispose();
        media?.Dispose();
        mouse?.Dispose();
        if (tray != null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        base.OnExit(e);
    }
}



















