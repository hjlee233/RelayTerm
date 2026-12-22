using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RelayTerm;

internal static class ThemeArtwork
{
    // Decode only the selected theme. A broken illustration leaves the controls and colors usable.
    public static ImageSource? Load(UiTheme theme)
    {
        return theme.Appearance.Welcome switch
        {
            "City" => new BitmapImage(new Uri("pack://application:,,,/RelayTerm;component/Artwork/Cyberpunk.png")),
            "Radar" => Radar(theme.Colors),
            "Image" or "Reactor" when theme.ImagePath != null => ReadPng(theme.ImagePath),
            _ => null
        };
    }

    private static BitmapSource? ReadPng(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            using var stream = File.OpenRead(path);
            if (stream.Length > 4 * 1024 * 1024) return null;
            Span<byte> header = stackalloc byte[24];
            stream.ReadExactly(header);
            if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                !header[8..16].SequenceEqual("\0\0\0\rIHDR"u8)) return null;
            int width = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
            int height = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
            if (width is < 1 or > 2048 || height is < 1 or > 2048) return null;

            stream.Position = 0;
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            if (frame.PixelWidth != width || frame.PixelHeight != height) return null;
            // Discard DPI and metadata, and finish decoding before closing the file.
            var pixels = new int[width * height];
            new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, width * 4, 0);
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or
            NotSupportedException or ArgumentException or InvalidOperationException or
            System.Runtime.InteropServices.ExternalException or OverflowException)
        {
            return null;
        }
    }

    // Static, resolution-independent artwork. The welcome panel owns scaling, masking and hit testing.
    private static DrawingImage Radar(IReadOnlyDictionary<string, Color> colors)
    {
        var group = new DrawingGroup();
        var accent = new SolidColorBrush(colors["TerminalAccent"]);
        var fine = new Pen(new SolidColorBrush(colors["TabInk"]) { Opacity = .22 }, 1);
        var tick = new Pen(accent, 2);
        var center = new Point(305, 272);
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 576, 576));
            for (int i = 0; i < 576; i += 36)
            {
                dc.DrawLine(fine, new Point(i, 0), new Point(i, 576));
                dc.DrawLine(fine, new Point(0, i), new Point(576, i));
            }
            foreach (int r in new[] { 50, 100, 150, 200, 225, 228 })
                dc.DrawEllipse(null, fine, center, r, r);
            for (int angle = 0; angle < 360; angle += 3)
            {
                dc.PushTransform(new RotateTransform(angle, center.X, center.Y));
                dc.DrawLine(angle % 15 == 0 ? tick : fine, new Point(305, 55), new Point(305, angle % 15 == 0 ? 71 : 61));
                dc.Pop();
            }
            dc.DrawGeometry(null, tick, Geometry.Parse("M 282,225 H 258 V 249 M 328,225 H 352 V 249 M 258,295 V 319 H 282 M 328,319 H 352 V 295"));
            dc.DrawGeometry(accent, null, Geometry.Parse("M 305,244 L 332,295 305,282 278,295 Z M 305,257 L 317,280 305,274 293,280 Z"));
            foreach (var point in new Point[] { new(380, 154), new(428, 362), new(169, 236) })
            {
                dc.DrawEllipse(null, fine, point, 14, 14);
                dc.DrawEllipse(new SolidColorBrush(colors["Signal"]), null, point, 4, 4);
            }
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
