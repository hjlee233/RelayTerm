using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;

namespace RelayTerm;

// Movement is independent of the text. Only the spacing, speed and brightness are randomized.
public sealed class MatrixRain : FrameworkElement
{
    private const int Pitch = 15;
    private const int RainHeight = 648;
    private const int GlyphWidth = 12;
    private const int Scale = 2;
    private static readonly byte[][] Digits = [Glyph("0"), Glyph("1")];
    private Color[] shades = [];
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly VisualCollection visuals;
    private readonly List<Column> columns = [];
    private readonly Random random = new(23);
    private Window? owner;
    private long lastTick;
    private byte[] text = [];
    private int start;

    private sealed class Column(int x, double speed, double head)
    {
        public readonly int X = x;
        public readonly double Speed = speed;
        public double NextHead = head;
        public readonly Queue<(DrawingVisual Strip, double Length)> Strips = new();
    }

    protected override int VisualChildrenCount => visuals.Count;
    protected override Visual GetVisualChild(int index) => visuals[index];

    public MatrixRain()
    {
        visuals = new VisualCollection(this);
        ClipToBounds = true;
        timer.Tick += (_, _) =>
        {
            long now = Stopwatch.GetTimestamp();
            // Cap the jump after a stalled UI thread or system sleep.
            Advance(Math.Min(0.1, Stopwatch.GetElapsedTime(lastTick, now).TotalSeconds));
            lastTick = now;
        };
        Loaded += (_, _) =>
        {
            owner = Window.GetWindow(this);
            if (owner != null) owner.StateChanged += OnWindowStateChanged;
            UpdateTimer();
        };
        Unloaded += (_, _) =>
        {
            timer.Stop();
            if (owner != null) owner.StateChanged -= OnWindowStateChanged;
            owner = null;
        };
        IsVisibleChanged += (_, _) => UpdateTimer();
    }

    private void OnWindowStateChanged(object? sender, EventArgs args) => UpdateTimer();

    private void UpdateTimer()
    {
        bool animate = IsLoaded && IsVisible && owner is { WindowState: not WindowState.Minimized } && text.Length > 0;
        if (animate && !timer.IsEnabled) lastTick = Stopwatch.GetTimestamp();
        timer.IsEnabled = animate;
    }

    internal void SetText(byte[] utf8, IReadOnlyDictionary<string, Color> colors)
    {
        Color[] next = [colors["RainTail"], colors["RainBody"], colors["RainHead"], colors["RainGlow"]];
        if (!text.AsSpan().SequenceEqual(utf8) || !shades.SequenceEqual(next))
        {
            shades = next;
            text = utf8;
            start = 0;
            visuals.Clear();
            columns.Clear();
            if (text.Length > 0)
            {
                for (int x = 31; x <= 511; x += Pitch)
                    columns.Add(new Column(x, random.Next(52, 151), random.Next(460, RainHeight)));
                Advance(0);
            }
        }
        UpdateTimer();
    }

    // Retain the glyphs in each strip. Most frames only translate existing visuals.
    private void Advance(double seconds)
    {
        foreach (var column in columns)
        {
            double distance = column.Speed * seconds;
            foreach (var (strip, _) in column.Strips)
                strip.Offset = new Vector(column.X, strip.Offset.Y + distance);

            while (column.Strips.TryPeek(out var oldest) && oldest.Strip.Offset.Y - oldest.Length > RainHeight)
                visuals.Remove(column.Strips.Dequeue().Strip);

            column.NextHead += distance;
            while (column.NextHead >= -Pitch)
            {
                int count = random.Next(7, 27);
                var strip = DrawStrip(column, count);
                visuals.Add(strip);
                column.Strips.Enqueue((strip, count * Pitch));
                column.NextHead -= count * Pitch + random.Next(30, 138);
            }
        }
    }

    private DrawingVisual DrawStrip(Column column, int count)
    {
        var strip = new DrawingVisual { Offset = new Vector(column.X, column.NextHead) };
        // Leave the welcome controls readable and vary the depth of the streams.
        double light = Math.Clamp((column.X - 10) / 350.0, 0, 1) * (.50 + .48 * random.NextDouble());
        const int width = GlyphWidth * Scale;
        const int area = width * Pitch * Scale;
        var pixels = new int[count * area];
        for (int i = 0; i < count; i++)
        {
            var mask = Digits[MatrixText.Digit(text, start) - '0'];
            start = (start + 1) % (text.Length * 8);
            double strength = 1.0 - (double)i / count;
            double opacity = Math.Min(.98, light * strength * (i == 0 ? 1.45 : 1));
            var color = shades[i == 0 ? 2 : strength > .7 ? 1 : 0];
            int offset = (count - 1 - i) * area;
            for (int p = 0; p < area; p++)
            {
                if (mask[p] == 0) continue;
                int a = (int)(mask[p] * opacity);
                pixels[offset + p] = (a << 24) | (color.R * a / 255 << 16) | (color.G * a / 255 << 8) | (color.B * a / 255);
            }
        }

        // One small surface per stream avoids blending hundreds of glyph layers per frame.
        var image = BitmapSource.Create(width, count * Pitch * Scale, 96 * Scale, 96 * Scale,
                                        PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        var glow = new RadialGradientBrush(shades[3] with { A = (byte)(140 * light) }, shades[3] with { A = 0 });
        glow.Freeze();
        using var dc = strip.RenderOpen();
        dc.DrawEllipse(glow, null, new Point(0, 0), 12, 16);
        dc.DrawImage(image, new Rect(-GlyphWidth / 2.0, (.5 - count) * Pitch, GlyphWidth, count * Pitch));
        return strip;
    }

    // Rasterize each digit just once, at twice the display resolution for high-DPI screens.
    private static byte[] Glyph(string digit)
    {
        var font = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var label = new FormattedText(digit, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                      font, 15, Brushes.White, Scale);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawGeometry(Brushes.White, null, label.BuildGeometry(new Point((GlyphWidth - label.Width) / 2,
                                                                              (Pitch - label.Height) / 2)));
        var bmp = new RenderTargetBitmap(GlyphWidth * Scale, Pitch * Scale, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var pixels = new int[bmp.PixelWidth * bmp.PixelHeight];
        bmp.CopyPixels(pixels, bmp.PixelWidth * 4, 0);
        return Array.ConvertAll(pixels, pixel => (byte)(pixel >> 24));
    }
}
