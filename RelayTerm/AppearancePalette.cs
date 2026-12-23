using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace RelayTerm;

internal partial class AppearanceDialog
{
    private static readonly int[] Examples = [0, 5, 12, 14, 17, 2];
    private readonly List<Button> samples = [];
    private readonly List<Button> swatches = [];
    private readonly List<string> names = [];
    private readonly List<(Button Button, Border Box, TextBlock Text, TextBlock Label)> options = [];
    private int slot;
    private int nextIssue;
    private TerminalPalette baseline = null!;
    private Hsv tone;
    private bool painting;
    private bool dragEdited;
    private double thumbOffset;
    private bool hexEditing;

    // Palettes and their ANSI tables are only replaced, never edited in place.
    private sealed record Edit(string Scheme, string Name, TerminalPalette? Custom, TerminalPalette Baseline, int Slot, Hsv Tone);
    private readonly List<Edit> undo = [];

    private void ClearHistory()
    {
        undo.Clear();
        UndoColor.IsEnabled = false;
    }

    private void Remember(string? previous = null)
    {
        if (undo.Count == 32) undo.RemoveAt(0);
        undo.Add(new(previous ?? (string)Schemes.SelectedItem, PresetName.Text, custom, baseline, slot, tone));
        UndoColor.IsEnabled = true;
    }

    private void UndoPalette(object sender, RoutedEventArgs e)
    {
        if (undo.Count == 0) return;
        var edit = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        UndoColor.IsEnabled = undo.Count > 0;
        loading = true;
        custom = edit.Custom;
        baseline = edit.Baseline;
        slot = edit.Slot;
        tone = edit.Tone;
        FillSchemes(edit.Scheme);
        PresetName.Text = edit.Name;
        loading = false;
        Preview();
    }

    private void StartPalette(TerminalPalette? palette = null)
    {
        baseline = palette ?? Colors();
        tone = Hsv.From(TerminalPalette.Parse(baseline.At(slot)));
    }

    private string ExampleName(int index) => index switch
    {
        0 => "기본 글자", 5 => "user@relayterm", 12 => "ERROR", 14 => "WARN", 17 => "INFO", _ => names[index]
    };

    private void AddSwatch(string label, bool basic)
    {
        int n = chips.Count;
        names.Add(label);
        var chip = new Border { Width = basic ? 21 : 36, Height = 21, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
        chip.SetResourceReference(Border.BorderBrushProperty, "Line");
        chips.Add(chip);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { chip } };
        if (basic) line.Children.Add(new TextBlock { Text = label, Margin = new Thickness(7,0,0,0) });
        var button = new Button { Content = line, Padding = new Thickness(2), Margin = new Thickness(3,1,3,1),
            Style = (Style)FindResource("HoverOnly"), Height = basic ? 36 : 29 };
        if (basic) button.SetResourceReference(BackgroundProperty, "Panel");
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => SelectSlot(n);
        swatches.Add(button);
        (basic ? Basics : Ansi).Children.Add(button);
    }

    private void InitializePalette()
    {
        foreach (var row in Sample.Children)
        {
            if (row is Button text) samples.Add(text);
            if (row is Panel group) samples.AddRange(group.Children.OfType<Button>());
        }
        foreach (var button in samples)
        {
            button.Style = (Style)FindResource("HoverOnly");
            button.Click += SampleClick;
        }
        BackSample.ToolTip = "배경색 편집";
        Pages.SelectionChanged += (_, e) =>
        {
            if (!loading && e.Source == Pages) Preview();
        };
        for (int i = 0; i < 3; i++)
        {
            var text = new TextBlock { Text = "Aa 한글", FontSize = 15, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center };
            var box = new Border { CornerRadius = new CornerRadius(3), Height = 31, Child = text };
            var label = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12, Margin = new Thickness(0,3,0,1) };
            var content = new StackPanel { Children = { box, label } };
            var button = new Button { Content = content, Margin = new Thickness(4,0,4,0), Padding = new Thickness(3) };
            button.SetResourceReference(BackgroundProperty, "Surface");
            button.SizeChanged += (_, _) => content.Width = Math.Max(0, button.ActualWidth - 10);
            button.Click += (_, _) => Recommend((string)button.Tag);
            button.MouseEnter += (_, _) =>
            {
                if (button.Tag is string hex) PaintSample(Colors().Replace(slot, hex));
            };
            button.MouseLeave += (_, _) => PaintSample(Colors());
            options.Add((button, box, text, label));
            Recommended.Children.Add(button);
        }
        var spectrum = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(1,0) };
        for (int i = 0; i <= 6; i++) spectrum.GradientStops.Add(new GradientStop(new Hsv(i * 60,1,1).Rgb(), i / 6d));
        Hue.Background = spectrum;
        foreach (var slider in new[] { Hue, Saturation, Brightness })
        {
            slider.PreviewMouseLeftButtonDown += BeginSlide;
            slider.MouseMove += DragSlide;
            slider.PreviewMouseLeftButtonUp += EndSlide;
            slider.ValueChanged += Slide;
        }
    }

    private void SampleClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        SelectSlot(Convert.ToInt32(button.Tag));
    }

    private void SelectSlot(int index)
    {
        slot = index;
        tone = Hsv.From(TerminalPalette.Parse(Colors().At(index)));
        PaletteTab.IsSelected = true;
        OpenPicker(true);
        PaintPalette(Colors());
    }

    private void PaintSample(TerminalPalette p)
    {
        PreviewFrame.Background = BrushOf(p.Background);
        var ink = BrushOf(p.Foreground);
        TextElement.SetForeground(Sample, ink);
        Caret.Background = ink;
        BackSample.BorderBrush = BrushOf(TerminalPalette.Contrast("#FFFFFF", p.Background) > 4.5 ? "#FFFFFF" : "#111923");
        ExtraSample.Visibility = slot >= 3 && !Examples.Contains(slot) ? Visibility.Visible : Visibility.Collapsed;
        ExtraSample.Tag = slot;
        ExtraSample.Content = names[slot] + "  Aa";
        foreach (var button in samples)
        {
            int index = Convert.ToInt32(button.Tag);
            button.BorderBrush = BackSample.BorderBrush;
            button.Background = index == 2 ? BrushOf(p.Selection) : Brushes.Transparent;
            button.Foreground = index is 0 or 2 ? ink : BrushOf(p.At(index));
            button.ToolTip = names[index] + "  " + p.At(index);
        }
    }

    private void PaintPalette(TerminalPalette palette)
    {
        PaintSample(palette);
        Remove.IsEnabled = Schemes.SelectedItem is string name && draft.Presets.ContainsKey(name);
        for (int n = 0; n < chips.Count; n++)
        {
            var value = palette.At(n);
            chips[n].Background = BrushOf(value);
            var button = swatches[n];
            button.ToolTip = names[n] + "  " + value;
            button.SetResourceReference(ForegroundProperty, slot == n ? "Teal" : "Ink");
            button.FontWeight = n == slot ? FontWeights.SemiBold : FontWeights.Normal;
        }
        if (!PaletteTab.IsSelected) return;
        string current = palette.At(slot), original = baseline.At(slot);
        var suggestions = palette.Suggestions(slot);
        var wasSuggested = suggestions.Any(s => s.Hex == original);
        PickerTitle.Text = names[slot] + " · 컬러피커" + (PickerPanel.Visibility == Visibility.Visible ? "  ▴" : "  ▾");
        BaseLabel.Text = wasSuggested ? "추천색" : "조정 전";
        RestoreTone.Content = wasSuggested ? "↶  추천색으로 복원" : "↶  조정 전 색으로 복원";
        RestoreTone.IsEnabled = !string.Equals(current, original, StringComparison.OrdinalIgnoreCase);
        CurrentChip.Background = EditedChip.Background = BrushOf(current);
        BaseChip.Background = BrushOf(original);
        BaseChip.ToolTip = original;
        EditedChip.ToolTip = current;
        bool ok = palette.Readable(slot);
        AdviceIcon.Text = ok ? "\uE73E" : "\uEA80";
        AdviceIcon.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Teal" : "NoticeInk");
        bool lighten = TerminalPalette.Contrast("#FFFFFF", palette.Against(slot)) >= 4.5;
        Advice.Text = ok ? $"{ExampleName(slot)} · 읽기 편한 조합이에요" :
            $"{ExampleName(slot)} · 글자가 흐리게 보여요. 밝기를 {(lighten ? "높이거나" : "낮추거나")} 아래 추천색을 골라 보세요.";
        Advice.ToolTip = $"명암비  {TerminalPalette.Contrast(current, palette.Against(slot)):F2} : 1";
        for (int i = 0; i < options.Count; i++)
        {
            var (button, box, text, label) = options[i];
            var (title, value) = suggestions[i];
            button.Tag = value;
            bool chosen = string.Equals(current, value, StringComparison.OrdinalIgnoreCase);
            button.SetResourceReference(BorderBrushProperty, chosen ? "Teal" : "Line");
            label.Text = (chosen ? "✓  " : "") + title;
            text.Text = slot switch { 2 => "선택한 글자", 12 or 14 or 17 => ExampleName(slot), _ => "Aa 한글" };
            box.Background = BrushOf(slot is 1 or 2 ? value : palette.Background);
            text.Foreground = BrushOf(slot is 1 or 2 ? palette.Foreground : value);
            button.ToolTip = title + "  " + value;
            AutomationProperties.SetName(button, names[slot] + " · " + title);
        }
        nextIssue = Examples.FirstOrDefault(n => n != slot && !palette.Readable(n), -1);
        Corrections.Visibility = !ok || nextIssue >= 0 ? Visibility.Visible : Visibility.Collapsed;
        NextIssue.Visibility = nextIssue < 0 ? Visibility.Collapsed : Visibility.Visible;
        if (nextIssue >= 0) NextIssue.Content = $"다음 수정 · {ExampleName(nextIssue)}  ›";
        SyncPicker(current);
    }

    private void Recommend(string value)
    {
        Remember();
        baseline = baseline.Replace(slot, value);
        tone = Hsv.From(TerminalPalette.Parse(value));
        OpenPicker(true);
        SetCustom(Colors().Replace(slot, value));
    }

    private void RestoreColor(object sender, RoutedEventArgs e) => Recommend(baseline.At(slot));

    private void CorrectColors(object sender, RoutedEventArgs e)
    {
        var before = Colors();
        var after = before.CorrectPreview(Examples.Append(slot));
        Remember();
        for (int n = 0; n < chips.Count; n++)
            if (before.At(n) != after.At(n)) baseline = baseline.Replace(n, after.At(n));
        tone = Hsv.From(TerminalPalette.Parse(after.At(slot)));
        SetCustom(after);
    }

    private void ShowNextIssue(object sender, RoutedEventArgs e) => SelectSlot(nextIssue);

    private void OpenPicker(bool open)
    {
        PickerPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PickerTitle.Text = names[slot] + " · 컬러피커" + (open ? "  ▴" : "  ▾");
    }

    private void TogglePicker(object sender, RoutedEventArgs e) => OpenPicker(PickerPanel.Visibility != Visibility.Visible);

    private void ToggleAnsi(object sender, RoutedEventArgs e)
    {
        bool open = AnsiPanel.Visibility != Visibility.Visible;
        AnsiPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AnsiToggle.Content = open ? "▾  ANSI 16색" : "›  ANSI 16색";
        if (open) AnsiPanel.BringIntoView();
    }

    private void TogglePresets(object sender, RoutedEventArgs e) => ShowPresets(PresetPanel.Visibility != Visibility.Visible);

    private void ShowPresets(bool open)
    {
        PresetPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Manage.Content = open ? "내 색상표  ▾" : "내 색상표  ›";
        if (open) PresetPanel.BringIntoView();
    }

    private void SyncPicker(string hex)
    {
        painting = true;
        try
        {
            Hue.Value = Math.Round(tone.Hue);
            Saturation.Value = Math.Round(tone.Saturation * 100);
            Brightness.Value = Math.Round(tone.Brightness * 100);
            HueText.Text = Hue.Value + "°";
            SatText.Text = Saturation.Value + "%";
            BrightText.Text = Brightness.Value + "%";
            if (!HexValue.IsKeyboardFocusWithin) HexValue.Text = hex.ToUpperInvariant();
            var pure = new Hsv(tone.Hue, 1, 1);
            HueBase.Background = Hue.Foreground = new SolidColorBrush(pure.Rgb());
            Brightness.Foreground = Saturation.Foreground = BrushOf(hex);
            Saturation.Background = new LinearGradientBrush((tone with { Saturation = 0 }).Rgb(),
                (tone with { Saturation = 1 }).Rgb(), 0);
            Brightness.Background = new LinearGradientBrush(System.Windows.Media.Colors.Black, (tone with { Brightness = 1 }).Rgb(), 0);
            PositionSpot();
        }
        finally { painting = false; }
    }

    private void PositionSpot()
    {
        Canvas.SetLeft(Spot, tone.Saturation * Plane.ActualWidth - Spot.Width / 2);
        Canvas.SetTop(Spot, (1 - tone.Brightness) * Plane.ActualHeight - Spot.Height / 2);
    }

    private void ResizePlane(object sender, SizeChangedEventArgs e) => PositionSpot();

    private void UpdateTone(Hsv next, bool singleStep)
    {
        if (tone == next) return;
        if (singleStep) Remember();
        tone = next;
        SetCustom(Colors().Replace(slot, TerminalPalette.Hex(tone.Rgb())));
    }

    // WPF's move-to-point only jumps once when the press starts outside the thumb.
    private void BeginSlide(object sender, MouseButtonEventArgs e)
    {
        var slider = (Slider)sender;
        var track = (Track)slider.Template.FindName("PART_Track", slider);
        // Preserve the exact value even when the thumb is rounded to a device pixel.
        thumbOffset = track.Thumb.IsMouseOver ? ValueAtPointer(slider, track, e) - slider.Value : 0;
        slider.Focus();
        // CaptureMouse can synchronously raise MouseMove before it returns.
        dragEdited = false;
        if (!slider.CaptureMouse()) return;
        DragSlide(slider, e);
        e.Handled = true;
    }

    private static double ValueAtPointer(Slider slider, Track track, MouseEventArgs e)
    {
        double width = track.ActualWidth - track.Thumb.ActualWidth;
        if (width <= 0) return slider.Value;
        double x = e.GetPosition(track).X - track.Thumb.ActualWidth / 2;
        return slider.Minimum + x / width * (slider.Maximum - slider.Minimum);
    }

    private void DragSlide(object sender, MouseEventArgs e)
    {
        var slider = (Slider)sender;
        if (!slider.IsMouseCaptured) return;
        var track = (Track)slider.Template.FindName("PART_Track", slider);
        double value = ValueAtPointer(slider, track, e) - thumbOffset;
        slider.Value = Math.Clamp(Math.Round(value), slider.Minimum, slider.Maximum);
        e.Handled = true;
    }

    private void EndSlide(object sender, MouseButtonEventArgs e)
    {
        var slider = (Slider)sender;
        if (!slider.IsMouseCaptured) return;
        slider.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void Slide(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (painting || loading) return;
        var slider = (Slider)sender;
        var next = slider == Hue ? tone with { Hue = e.NewValue } :
            slider == Saturation ? tone with { Saturation = e.NewValue / 100 } :
            tone with { Brightness = e.NewValue / 100 };
        UpdateTone(next, !slider.IsMouseCaptured || !dragEdited);
        dragEdited = slider.IsMouseCaptured;
    }

    private void BeginPlane(object sender, MouseButtonEventArgs e)
    {
        if (HexValue.IsKeyboardFocusWithin) Saturation.Focus();
        dragEdited = false;
        if (Plane.CaptureMouse())
        {
            DragPlane(sender, e);
            e.Handled = true;
        }
    }

    private void DragPlane(object sender, MouseEventArgs e)
    {
        if (!Plane.IsMouseCaptured || Plane.ActualWidth <= 0 || Plane.ActualHeight <= 0) return;
        var point = e.GetPosition(Plane);
        var next = new Hsv(tone.Hue, Math.Clamp(point.X / Plane.ActualWidth, 0, 1),
            Math.Clamp(1 - point.Y / Plane.ActualHeight, 0, 1));
        if (next == tone) return;
        UpdateTone(next, !dragEdited);
        dragEdited = true;
    }

    private void EndPlane(object sender, MouseButtonEventArgs e) => Plane.ReleaseMouseCapture();

    private void HexChanged(object sender, TextChangedEventArgs e)
    {
        if (painting || loading) return;
        string value = HexValue.Text;
        if (!value.StartsWith('#')) value = "#" + value;
        Color color;
        try { color = TerminalPalette.Parse(value); }
        catch (ArgumentException)
        {
            HexBox.SetResourceReference(Border.BorderBrushProperty, "Danger");
            HexValue.ToolTip = "여섯 자리 색상 코드를 입력하세요. 예시 #95CAFF";
            return;
        }
        HexBox.ClearValue(Border.BorderBrushProperty);
        HexValue.ToolTip = "#RRGGBB";
        var next = Hsv.From(color);
        if (tone == next) return;
        UpdateTone(next, !hexEditing);
        hexEditing = true;
    }

    private void FinishHex(object sender, KeyboardFocusChangedEventArgs e)
    {
        hexEditing = false;
        HexBox.ClearValue(Border.BorderBrushProperty);
        HexValue.ToolTip = "#RRGGBB";
        if (!loading) SyncPicker(Colors().At(slot));
    }

    private void HexKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Escape && hexEditing) UndoPalette(sender, e);
        Brightness.Focus();
        e.Handled = true;
    }
}
