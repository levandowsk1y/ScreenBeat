using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

namespace ScreenBeat;

sealed class MouseChargeAlert
{
    bool low;
    long until;

    public bool Update(MouseCharge? charge, long now)
    {
        if (charge is { Percent: > 10 })
        {
            low = false;
            until = 0;
        }
        else if (charge is { OnBattery: true } && !low)
        {
            low = true;
            until = now + 5000;
        }
        else if (charge is { OnBattery: false }) until = 0;
        return charge != null && now < until;
    }
}

sealed class MouseChargeReadout : StackPanel
{
    readonly TextBlock digits;
    bool blinking;

    public MouseChargeReadout()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(new Path
        {
            Data = Geometry.Parse("M8,1 C4.7,1 2,3.8 2,7 L2,11 C2,14.4 4.7,17 8,17 C11.3,17 14,14.4 14,11 L14,7 C14,3.8 11.3,1 8,1 Z M8,4 L8,7"),
            Width = 15, Height = 16, Stretch = Stretch.Uniform,
            Stroke = Brushes.White, StrokeThickness = 1.3,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        digits = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 10.5, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Children.Add(digits);
    }

    public void SetCharge(int? percent, bool alert, bool reduceMotion)
    {
        digits.Text = percent.HasValue ? $"{percent}%" : "";
        digits.Foreground = alert ? Brushes.IndianRed : Brushes.White;
        bool blink = alert && !reduceMotion;
        if (blink == blinking) return;
        blinking = blink;
        digits.BeginAnimation(OpacityProperty, blink
            ? new DoubleAnimation(1, .2, TimeSpan.FromMilliseconds(280))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            }
            : null);
    }
}

sealed class BatteryDrop : Grid
{
    const double Extension = 52;
    static readonly DependencyProperty ReachProperty = DependencyProperty.Register(
        "Reach", typeof(double), typeof(BatteryDrop),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, ReachChanged));
    readonly MouseChargeReadout readout = new() { Width = 38, HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0 };
    readonly TranslateTransform labelPosition = new();
    readonly Brush surface;
    readonly Pen outline;
    bool open;
    public event Action<bool>? OutlineChanged;

    public BatteryDrop(Brush surface, Brush rim)
    {
        this.surface = surface;
        outline = new Pen(rim, 1);
        Visibility = Visibility.Collapsed;
        readout.RenderTransform = labelPosition;
        Children.Add(readout);
    }

    static void ReachChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var drop = (BatteryDrop)target;
        double reach = (double)args.NewValue;
        drop.labelPosition.X = -reach / 2 - drop.readout.Width / 2;
        drop.readout.Opacity = Math.Clamp((reach - 30) / 18, 0, 1);
    }

    public void Update(int? percent, bool visible, bool alert, bool reduceMotion)
    {
        readout.SetCharge(percent, alert, reduceMotion);
        if (visible == open) return;
        open = visible;
        if (visible && Visibility != Visibility.Visible)
        {
            Visibility = Visibility.Visible;
            OutlineChanged?.Invoke(true);
        }

        double current = (double)GetValue(ReachProperty);
        double target = visible ? Extension : 0;
        if (reduceMotion)
        {
            BeginAnimation(ReachProperty, null);
            SetValue(ReachProperty, target);
            if (!visible) Reset();
            return;
        }

        var animation = new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(visible ? 260 : 200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        if (!visible) animation.Completed += (_, _) => { if (!open) Reset(); };
        BeginAnimation(ReachProperty, animation);
    }

    public void Reset()
    {
        if (Visibility == Visibility.Collapsed) return;
        open = false;
        BeginAnimation(ReachProperty, null);
        SetValue(ReachProperty, 0d);
        readout.SetCharge(null, false, false);
        Visibility = Visibility.Collapsed;
        OutlineChanged?.Invoke(false);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        dc.DrawGeometry(surface, outline, Contour(ActualWidth, ActualHeight, (double)GetValue(ReachProperty)));
    }

    internal static StreamGeometry Contour(double width, double height, double reach)
    {
        // Extend the straight edges while both ends keep the same semicircular radius.
        const double inset = .5;
        double right = width + inset;
        double bottom = height + inset;
        double radius = (bottom + inset) / 2;
        double leftShoulder = radius - inset - reach;
        double rightShoulder = right - radius;

        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(leftShoulder, -inset), true, true);
            path.LineTo(new Point(rightShoulder, -inset), true, false);
            path.ArcTo(new Point(rightShoulder, bottom), new Size(radius, radius), 0,
                false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(leftShoulder, bottom), true, false);
            path.ArcTo(new Point(leftShoulder, -inset), new Size(radius, radius), 0,
                false, SweepDirection.Clockwise, true, true);
        }
        geometry.Freeze();
        return geometry;
    }
}

sealed class MouseChargeBadge : Window
{
    const int BadgeWidth = 58;
    const int BadgeHeight = 46;
    readonly MouseChargeReadout readout = new();
    bool showing;

    public MouseChargeBadge()
    {
        Width = BadgeWidth;
        Height = BadgeHeight;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;

        Content = new Border
        {
            CornerRadius = new CornerRadius(BadgeHeight / 2),
            Background = new SolidColorBrush(Color.FromRgb(5, 5, 6)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(91, 29, 42)),
            BorderThickness = new Thickness(1),
            Child = readout
        };

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(handle, -20, Native.GetWindowLong(handle, -20) | 0x08000000 | 0x80 | 0x20);
        };
    }

    public void Update(int? criticalPercent, bool reduceMotion)
    {
        readout.SetCharge(criticalPercent, criticalPercent != null, reduceMotion);
        bool show = criticalPercent != null;
        if (show == showing) return;
        showing = show;
        if (show && !IsVisible)
        {
            var work = SystemParameters.WorkArea;
            Left = work.Right - Width - 12;
            Top = work.Bottom - Height - 14;
            Opacity = 0;
            Show();
            Position();
        }

        var fade = new DoubleAnimation(Opacity, show ? 1 : 0, TimeSpan.FromMilliseconds(150));
        if (!show) fade.Completed += (_, _) => { if (!showing) Hide(); };
        BeginAnimation(OpacityProperty, fade);
    }

    void Position()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var screen = Forms.Screen.PrimaryScreen;
        if (handle == IntPtr.Zero || screen == null) return;
        var work = screen.WorkingArea;
        uint dpi = Native.GetDpiForWindow(handle);
        double scale = dpi == 0 ? 1 : dpi / 96d;
        int x = work.Right - (int)Math.Round((BadgeWidth + 12) * scale);
        int y = work.Bottom - (int)Math.Round((BadgeHeight + 14) * scale);
        Native.SetWindowPos(handle, new IntPtr(-1), x, y, 0, 0, 0x11);
    }
}


