using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace RelayTerm;

internal partial class ColorPicker : Window
{
    private readonly Slider[] sliders = new Slider[3];
    private readonly TextBlock[] labels = new TextBlock[3];
    private bool syncing;
    internal string Value => Hex.Text.ToUpperInvariant();

    internal ColorPicker(Window owner, string title, string value)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        Title = title;
        foreach (var color in new[] { "#EC5C59", "#FF9944", "#F5C842", "#4CCC83", "#34C9CB", "#4698FF", "#A27BFF", "#EE72AA",
                                     "#000000", "#111923", "#263447", "#526075", "#8696AA", "#BAC9D9", "#D7E0EC", "#FFFFFF" })
        {
            var chip = new Border { Background = new SolidColorBrush(TerminalPalette.Parse(color)),
                Width = 33, Height = 22, CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1) };
            chip.SetResourceReference(Border.BorderBrushProperty, "Line");
            var button = new Button { Content = chip, Padding = new Thickness(2), Height = 29, ToolTip = color,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            AutomationProperties.SetName(button, color);
            button.Click += (_, _) => Hex.Text = color;
            Quick.Children.Add(button);
        }
        for (int i = 0; i < 3; i++)
        {
            string name = "RGB"[i].ToString();
            var slider = sliders[i] = new Slider { Minimum = 0, Maximum = 255, IsSnapToTickEnabled = true, TickFrequency = 1 };
            AutomationProperties.SetName(slider, name);
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var number = labels[i] = new TextBlock { Width = 36, TextAlignment = TextAlignment.Right };
            DockPanel.SetDock(number, Dock.Right);
            row.Children.Add(new TextBlock { Text = name, Width = 24 });
            row.Children.Add(number);
            row.Children.Add(slider);
            Channels.Children.Add(row);
            slider.ValueChanged += (_, _) =>
            {
                if (!syncing) Hex.Text = $"#{(int)sliders[0].Value:X2}{(int)sliders[1].Value:X2}{(int)sliders[2].Value:X2}";
            };
        }
        Hex.TextChanged += (_, _) =>
        {
            syncing = true;
            try
            {
                var c = TerminalPalette.Parse(Hex.Text);
                Swatch.Background = new SolidColorBrush(c);
                byte[] parts = [c.R, c.G, c.B];
                for (int i = 0; i < 3; i++)
                {
                    sliders[i].Value = parts[i];
                    labels[i].Text = parts[i].ToString();
                }
                Ok.IsEnabled = true;
                Hint.SetResourceReference(TextBlock.ForegroundProperty, "Mute");
            }
            catch (ArgumentException)
            {
                Ok.IsEnabled = false;
                Hint.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            }
            finally { syncing = false; }
        };
        Hex.Text = value;
        Loaded += (_, _) => { Hex.Focus(); Hex.SelectAll(); };
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
