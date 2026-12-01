using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Diagnostics;
using System.Text;
using Forms = System.Windows.Forms;

namespace ScreenBeat;

sealed class Overlay : Window
{
    const int CardInset = 12;
    const int CompactWidth = 116;
    const int BadgeHold = 1000;
    const int BadgeFlight = 320;
    public const int MessageIntroMilliseconds = BadgeHold + BadgeFlight;
    readonly Grid layers = new();
    readonly Grid effects = new();
    static readonly Brush Secondary = BrushOf("#B6B7C7");
    readonly Border card;
    static readonly Brush CardSurface = BrushOf("#050506");
    readonly BatteryDrop batteryDrop;
    static readonly Color RimRest = Color.FromRgb(91, 29, 42);
    static readonly Color RimPeak = Color.FromRgb(157, 50, 67);
    readonly SolidColorBrush rim = new(RimRest);
    readonly Grid stage = new();
    readonly Rectangle[] bars = new Rectangle[5];
    readonly TranslateTransform slide = new();
    object? content;
    bool reduced, visible, alignedRight;
    EventHandler? moveFrame;
    int transition;
    public bool CanAnimateMessage => visible && content is Track;

    public Overlay()
    {
        Width = 460;
        Height = 124;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;

        batteryDrop = new BatteryDrop(CardSurface, rim);
        var cardBody = new Grid { Children = { batteryDrop, stage } };
        card = new Border
        {
            Width = 300,
            Height = 52,
            Margin = new Thickness(CardInset, 0, CardInset, CardInset),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            CornerRadius = new CornerRadius(26),
            Background = CardSurface,
            BorderBrush = rim,
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 19, ShadowDepth = 3, Opacity = .38 },
            RenderTransform = slide,
            Child = cardBody
        };
        batteryDrop.OutlineChanged += active =>
        {
            card.Background = active ? Brushes.Transparent : CardSurface;
            card.BorderBrush = active ? Brushes.Transparent : rim;
        };
        layers.Children.Add(card);
        layers.Children.Add(effects);
        Content = layers;
        Closed += (_, _) => StopMovement();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(handle, -20, Native.GetWindowLong(handle, -20) | 0x08000000 | 0x80 | 0x20);
            Native.SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x13);
        };
    }

    static Brush BrushOf(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    public void Render(object? next, bool reduce, bool discardPreviousMessage, bool compact = false)
    {
        bool right = next switch
        {
            Track => compact,
            Message => visible && alignedRight,
            _ => alignedRight
        };
        bool alignmentChanged = right != alignedRight;
        if (Equals(content, next) && reduced == reduce && !alignmentChanged && !discardPreviousMessage) return;
        if (next is not Track || !right) batteryDrop.Reset();
        bool intro = CanAnimateMessage && next is Message && !reduce && !discardPreviousMessage;
        effects.Children.Clear();
        bool motionChanged = reduced != reduce;
        reduced = reduce;
        if (motionChanged) UpdateRim(next != null);
        if (discardPreviousMessage)
        {
            StopBars();
            stage.Children.Clear();
            Array.Clear(bars);
        }
        content = next;
        int version = ++transition;
        slide.BeginAnimation(TranslateTransform.YProperty, null);
        slide.Y = 0;

        if (next == null)
        {
            StopBars();
            if (!IsVisible) return;
            visible = false;
            var fade = Animation(Opacity, 0, reduce ? 95 : 180);
            fade.Completed += (_, _) =>
            {
                if (version != transition) return;
                Hide();
                StopMovement();
                UpdateRim(false);
                stage.Children.Clear();
                Array.Clear(bars);
            };
            BeginAnimation(OpacityProperty, fade);
            if (!reduce) slide.BeginAnimation(TranslateTransform.YProperty, Animation(0, 8, 180));
            return;
        }

        if (intro && next is Message incoming)
        {
            AnimateMessage(incoming, version);
            return;
        }
        if (alignmentChanged)
        {
            var previousOffset = slide.X;
            double offset = (Width - card.Width) / 2 - CardInset;
            alignedRight = right;
            card.HorizontalAlignment = alignedRight ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            if (IsVisible && !reduce)
                slide.BeginAnimation(TranslateTransform.XProperty, Animation(previousOffset + (right ? -offset : offset), 0, 280));
            Position(IsVisible && !reduce);
        }
        ShowCard(next, reduce, motionChanged);
    }

    void ShowCard(object next, bool reduce, bool motionChanged)
    {
        bool opening = !visible;
        visible = true;
        StopBars();
        var previous = stage.Children.OfType<FrameworkElement>().LastOrDefault();
        stage.Children.Clear();
        Array.Clear(bars);
        var body = next is Message message ? MessageBody(message) : MusicBody((Track)next, alignedRight);
        double width = next is Message ? 400 : alignedRight ? CompactWidth : 300;
        double height = next is Message ? 100 : 52;
        card.CornerRadius = new CornerRadius(next is Message ? 21 : height / 2);
        if (!opening && !reduce && !motionChanged && previous != null)
        {
            stage.Children.Add(previous);
            var fade = Animation(previous.Opacity, 0, 130);
            fade.Completed += (_, _) => stage.Children.Remove(previous);
            previous.BeginAnimation(OpacityProperty, fade);
        }
        stage.Children.Add(body);
        body.BeginAnimation(OpacityProperty, Animation(0, 1, reduce ? 95 : 200));
        ResizeCard(WidthProperty, card.Width, width, opening || reduce);
        ResizeCard(HeightProperty, card.Height, height, opening || reduce);

        if (opening)
        {
            UpdateRim(true);
            bool alreadyShowing = IsVisible;
            if (!alreadyShowing)
            {
                Position();
                Show();
                Position();
            }
            BeginAnimation(OpacityProperty, Animation(alreadyShowing ? Opacity : 0, 1, reduce ? 95 : 220));
            if (!reduce) slide.BeginAnimation(TranslateTransform.YProperty, Animation(9, 0, 220));
        }
    }

    void UpdateRim(bool active)
    {
        rim.BeginAnimation(SolidColorBrush.ColorProperty, null);
        if (!active || reduced) return;

        rim.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(RimRest, RimPeak,
            TimeSpan.FromSeconds(1.7))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
    }

    void AnimateMessage(Message message, int version)
    {
        double cardWidth = card.Width;
        var badge = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(22),
            HorizontalAlignment = alignedRight ? HorizontalAlignment.Right : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, alignedRight ? CardInset + cardWidth / 2 - 22 : 0, CardInset + (card.Height - 44) / 2),
            Background = ServiceColor(message),
            BorderBrush = new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = .38 },
            Child = MessageIcon(message), RenderTransformOrigin = new Point(.5, .5)
        };
        var shape = new ScaleTransform();
        double launchX = -cardWidth / 2 - 43;
        var motion = new TranslateTransform(launchX, 0);
        var transforms = new TransformGroup();
        transforms.Children.Add(shape);
        transforms.Children.Add(motion);
        badge.RenderTransform = transforms;
        effects.Children.Add(badge);
        badge.BeginAnimation(OpacityProperty, BadgeFrames((0, 0), (170, 1), (1190, 1), (1320, 0)));
        shape.BeginAnimation(ScaleTransform.ScaleXProperty,
            BadgeFrames((0, .68), (190, 1), (BadgeHold, 1), (1200, 1.34), (1320, 2.75)));
        shape.BeginAnimation(ScaleTransform.ScaleYProperty,
            BadgeFrames((0, .68), (190, 1), (BadgeHold, 1), (1200, .75), (1320, .44)));
        var flight = new DoubleAnimation(launchX, -cardWidth / 2 + 55, TimeSpan.FromMilliseconds(BadgeFlight))
        {
            BeginTime = TimeSpan.FromMilliseconds(BadgeHold),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        flight.Completed += (_, _) =>
        {
            if (version != transition) return;
            effects.Children.Remove(badge);
            ShowCard(message, false, false);
            SpreadColor(message);
        };
        motion.BeginAnimation(TranslateTransform.XProperty, flight);
    }

    static DoubleAnimationUsingKeyFrames BadgeFrames(params (int Time, double Value)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames();
        foreach (var (time, value) in frames)
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time)),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
        return animation;
    }

    void SpreadColor(Message message)
    {
        var color = ServiceColor(message).Color;
        var glow = new RadialGradientBrush(Color.FromArgb(115, color.R, color.G, color.B), Colors.Transparent)
        {
            RadiusX = .5, RadiusY = .5
        };
        var spread = new Border
        {
            Width = 300, Height = 48, Background = glow,
            Margin = new Thickness(0, 0, alignedRight ? CardInset : 0, CardInset + 2),
            HorizontalAlignment = alignedRight ? HorizontalAlignment.Right : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Point(.07, .5)
        };
        var transform = new ScaleTransform();
        spread.RenderTransform = transform;
        effects.Children.Add(spread);
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, Animation(.12, 1, 320));
        var fade = Animation(.76, 0, 320);
        fade.Completed += (_, _) => effects.Children.Remove(spread);
        spread.BeginAnimation(OpacityProperty, fade);
    }

    void ResizeCard(DependencyProperty property, double from, double to, bool immediately)
    {
        card.BeginAnimation(property, null);
        card.SetValue(property, to);
        if (!immediately && from != to) card.BeginAnimation(property, Animation(from, to, 220));
    }

    public void Position() => Position(false);

    void Position(bool animate)
    {
        StopMovement();
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            var logical = SystemParameters.WorkArea;
            Left = logical.Left + Math.Max(0, (logical.Width - Width) / (alignedRight ? 1 : 2));
            Top = Math.Max(logical.Top, logical.Bottom - Height);
            return;
        }

        var primary = Forms.Screen.PrimaryScreen;
        if (primary == null) return;
        var work = primary.WorkingArea;
        uint dpi = Native.GetDpiForWindow(handle);
        double scale = dpi == 0 ? 1 : dpi / 96d;
        int x = work.Left + Math.Max(0, (int)Math.Round((work.Width - Width * scale) / (alignedRight ? 1 : 2)));
        int y = Math.Max(work.Top, work.Bottom - (int)Math.Round(Height * scale));
        if (!animate || !Native.GetWindowRect(handle, out var from))
        {
            MoveWindow(handle, x, y);
            return;
        }

        var elapsed = Stopwatch.StartNew();
        moveFrame = (_, _) =>
        {
            double progress = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / 280);
            double eased = 1 - Math.Pow(1 - progress, 3);
            MoveWindow(handle, (int)Math.Round(from.Left + (x - from.Left) * eased), y);
            if (progress >= 1) StopMovement();
        };
        CompositionTarget.Rendering += moveFrame;
    }

    void StopMovement()
    {
        if (moveFrame == null) return;
        CompositionTarget.Rendering -= moveFrame;
        moveFrame = null;
    }

    public bool UpdateBattery(MouseCharge? charge, bool alert, bool reduceMotion)
    {
        if (!(alignedRight && visible && IsVisible && content is Track))
        {
            batteryDrop.Reset();
            return false;
        }

        var cursor = Forms.Cursor.Position;
        var local = card.PointFromScreen(new Point(cursor.X, cursor.Y));
        bool hover = new Rect(0, 0, card.ActualWidth, card.ActualHeight).Contains(local);
        batteryDrop.Update(charge?.Percent, charge != null && (hover || alert), alert, reduceMotion);
        return true;
    }

    static void MoveWindow(IntPtr handle, int x, int y) =>
        Native.SetWindowPos(handle, new IntPtr(-1), x, y, 0, 0, 0x11);

    static DoubleAnimation Animation(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

    void StopBars()
    {
        foreach (var bar in bars)
            bar?.BeginAnimation(HeightProperty, null);
    }

    static TextBlock Label(string value, double size, Brush color, bool bold = false) => new()
    {
        Text = value, FontSize = size, Foreground = color, TextTrimming = TextTrimming.CharacterEllipsis,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
    };

    static Border Tile(UIElement child, double size, Brush fill) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(9), Background = fill, Child = child,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
    };

    static TextBlock Glyph(string value, double size) => new()
    {
        Text = value, FontSize = size, Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    FrameworkElement MusicBody(Track track, bool compact)
    {
        var accent = new SolidColorBrush(track.Accent);
        var dock = new DockPanel { Margin = new Thickness(9, 0, 14, 0), LastChildFill = !compact };
        UIElement art = track.Art == null
            ? Glyph("♫", 19)
            : new Border { CornerRadius = new CornerRadius(9), Background = new ImageBrush(track.Art) { Stretch = Stretch.UniformToFill } };
        dock.Children.Add(Tile(art, 34, BrushOf("#343548")));
        var equalizer = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(11, 0, 0, 0)
        };
        DockPanel.SetDock(equalizer, Dock.Right);
        dock.Children.Add(equalizer);
        for (int i = 0; i < bars.Length; i++)
        {
            double peak = new[] { 10d, 17d, 20d, 14d, 9d }[i];
            var bar = new Rectangle
            {
                Width = 3, Height = peak * .65, RadiusX = 1.5, RadiusY = 1.5, Fill = accent,
                Margin = new Thickness(1.5, 0, 1.5, 0), VerticalAlignment = VerticalAlignment.Center
            };
            bars[i] = bar;
            equalizer.Children.Add(bar);
            if (!reduced)
            {
                var pulse = Animation(4, peak, 290 + i * 57);
                pulse.BeginTime = TimeSpan.FromMilliseconds(65 * i);
                pulse.AutoReverse = true;
                pulse.RepeatBehavior = RepeatBehavior.Forever;
                bar.BeginAnimation(HeightProperty, pulse);
            }
        }

        if (compact) return dock;

        if (track.Service is MusicService.Vk or MusicService.Yandex or MusicService.Spotify)
        {
            var source = ServiceIcon(track.Service);
            source.VerticalAlignment = VerticalAlignment.Center;
            source.Margin = new Thickness(0, 0, 7, 0);
            dock.Children.Add(source);
        }
        var title = Label(MusicServices.TrackTitle(track.Title), 13, Brushes.White, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        dock.Children.Add(title);
        return dock;
    }

    static FrameworkElement ServiceIcon(MusicService service)
    {
        var (color, mark) = service switch
        {
            MusicService.Vk => ("#0077FF", "VK"),
            MusicService.Yandex => ("#FFCC00", "♪"),
            MusicService.Spotify => ("#1ED760", "≋"),
            _ => ("#343548", "♫")
        };
        var glyph = Glyph(mark, service == MusicService.Vk ? 9 : 15);
        glyph.FontWeight = FontWeights.Bold;
        if (service is MusicService.Yandex or MusicService.Spotify) glyph.Foreground = Brushes.Black;
        return new Border
        {
            Width = 22, Height = 22,
            CornerRadius = new CornerRadius(service == MusicService.Vk ? 5 : 11),
            Background = BrushOf(color), Child = glyph
        };
    }

    static SolidColorBrush ServiceColor(Message message) => (SolidColorBrush)BrushOf(message.Service switch
    {
        "Telegram" => "#2078AD",
        "Discord" => "#505AC4",
        _ => "#426B72"
    });

    static FrameworkElement MessageIcon(Message message)
    {
        if (message.Service is not ("Telegram" or "Discord"))
            return Glyph("◉", 22);

        bool telegram = message.Service == "Telegram";
        return new Path
        {
            Width = 20, Height = 20, Stretch = Stretch.Uniform, Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Data = Geometry.Parse(telegram
                ? "M1,10 L23,1 L18,23 L11,17 L7,21 L8,14 L18,6 L6,13 Z"
                : "M4,5 Q7,3 10,3 L11,5 L15,5 L16,3 Q19,3 22,5 Q25,10 25,17 Q22,20 18,21 L16,18 Q13,19 10,18 L8,21 Q4,20 1,17 Q1,10 4,5 Z M7,12 A2,2 0 1 0 11,12 A2,2 0 1 0 7,12 Z M15,12 A2,2 0 1 0 19,12 A2,2 0 1 0 15,12 Z")
        };
    }

    static FrameworkElement MessageBody(Message message)
    {
        var dock = new DockPanel { Margin = new Thickness(14, 8, 14, 8) };
        dock.Children.Add(Tile(MessageIcon(message), 40, ServiceColor(message)));
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(Label(message.Service, 11, Secondary, true));
        bool chat = message.Service is "Telegram" or "Discord";
        bool hasTitle = !string.IsNullOrWhiteSpace(message.Sender);
        bool hasBody = !string.IsNullOrWhiteSpace(message.Body);
        var genericTitle = chat ? "Новое сообщение" : "Новое уведомление";
        stack.Children.Add(Label(hasTitle && (!chat || hasBody) ? message.Sender! : genericTitle, 14, Brushes.White, true));
        if (hasBody && (!chat || hasTitle))
        {
            var body = Label(message.Body!, 12, Secondary);
            body.TextWrapping = TextWrapping.Wrap;
            body.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            body.LineHeight = 16;
            body.MaxHeight = 32;
            stack.Children.Add(body);
        }
        dock.Children.Add(stack);
        return dock;
    }
}

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out Rect value, uint size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);

    public static bool HasForegroundApp()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == GetShellWindow() || IsIconic(hwnd)) return false;
        var name = new StringBuilder(128);
        return GetClassName(hwnd, name, name.Capacity) != 0
            && name.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    public static bool IsFullscreen()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == GetShellWindow() || IsIconic(hwnd)) return false;
        if (DwmGetWindowAttribute(hwnd, 9, out var rect, (uint)Marshal.SizeOf<Rect>()) != 0
            && !GetWindowRect(hwnd, out rect)) return false;
        var screen = Forms.Screen.PrimaryScreen!.Bounds;
        return rect.Left <= screen.Left + 1 && rect.Top <= screen.Top + 1
            && rect.Right >= screen.Right - 1 && rect.Bottom >= screen.Bottom - 1;
    }
}

















