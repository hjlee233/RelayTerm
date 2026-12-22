using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace RelayTerm;

// The reactor uses the same square artwork and layout as a static theme image.
// Coordinates are in the original illustration's 1200-unit design space.
public sealed class WelcomeImage : Image
{
    public static readonly DependencyProperty ReactorEnabledProperty = DependencyProperty.Register(
        nameof(ReactorEnabled), typeof(bool), typeof(WelcomeImage),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender,
            (sender, _) => ((WelcomeImage)sender).UpdatePlayback()));

    public bool ReactorEnabled
    {
        get => (bool)GetValue(ReactorEnabledProperty);
        set => SetValue(ReactorEnabledProperty, value);
    }

    private static readonly Rect Frame = new(0, 0, 1200, 1200);
    private static readonly Point Center = new(722, 539);
    private static readonly Geometry[] Rings = [Band(241, 319), Band(184, 241), Band(121, 174)];
    private static readonly Geometry Bezel = FixedArtwork();

    private readonly RotateTransform[] rotations = [Rotation(), Rotation(), Rotation()];
    private readonly RadialGradientBrush glow = new()
    {
        GradientStops =
        {
            new GradientStop(Color.FromRgb(218, 255, 255), 0),
            new GradientStop(Color.FromRgb(107, 244, 255), .32),
            new GradientStop(Color.FromArgb(130, 25, 193, 255), .58),
            new GradientStop(Color.FromArgb(0, 0, 135, 255), 1)
        }
    };
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch elapsed = new();
    private Window? owner;

    public WelcomeImage()
    {
        SetPhase(0);
        timer.Tick += (_, _) => SetPhase(elapsed.Elapsed.TotalSeconds);
        Loaded += (_, _) =>
        {
            owner = Window.GetWindow(this);
            if (owner != null) owner.StateChanged += WindowStateChanged;
            UpdatePlayback();
        };
        Unloaded += (_, _) =>
        {
            if (owner != null) owner.StateChanged -= WindowStateChanged;
            owner = null;
            UpdatePlayback();
        };
        IsVisibleChanged += (_, _) => UpdatePlayback();
    }

    // Keep the image and masks in WPF's retained scene. Only four scalar values change per frame.
    private void SetPhase(double seconds)
    {
        rotations[0].Angle = 360 * (seconds % 36) / 36;
        rotations[1].Angle = -360 * (seconds % 22) / 22;
        rotations[2].Angle = 360 * (seconds % 60) / 60;
        glow.Opacity = .32 - .24 * Math.Cos(Math.Tau * seconds / 4.8);
    }

    private void WindowStateChanged(object? sender, EventArgs args) => UpdatePlayback();

    private void UpdatePlayback()
    {
        if (ReactorEnabled && IsVisible && owner is { WindowState: not WindowState.Minimized })
        {
            elapsed.Start();
            timer.Start();
        }
        else
        {
            timer.Stop();
            elapsed.Stop();
            if (!ReactorEnabled) elapsed.Reset();
        }
    }

    private static RotateTransform Rotation() => new(0, Center.X, Center.Y);

    private static Geometry Band(double inner, double outer)
    {
        var ring = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children = { new EllipseGeometry(Center, outer, outer), new EllipseGeometry(Center, inner, inner) }
        };
        ring.Freeze();
        return ring;
    }

    private static Geometry FixedArtwork()
    {
        // Cut out the moving bands so their original positions never show through.
        var bezel = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children = { new RectangleGeometry(Frame), Band(184, 319), Rings[2] }
        };
        bezel.Freeze();
        return bezel;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!ReactorEnabled || Source == null)
        {
            base.OnRender(dc);
            return;
        }

        dc.PushTransform(new ScaleTransform(RenderSize.Width / Frame.Width, RenderSize.Height / Frame.Height));
        dc.PushClip(Bezel);
        dc.DrawImage(Source, Frame);
        dc.Pop();
        for (int i = 0; i < Rings.Length; i++)
        {
            dc.PushClip(Rings[i]);
            dc.PushTransform(rotations[i]);
            dc.DrawImage(Source, Frame);
            dc.Pop();
            dc.Pop();
        }
        dc.DrawEllipse(glow, null, Center, 151, 151);
        dc.Pop();
    }
}
