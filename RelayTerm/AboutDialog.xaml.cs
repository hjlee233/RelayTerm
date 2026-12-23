using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;

namespace RelayTerm;

internal partial class AboutDialog : Window
{
    private static readonly Assembly AppAssembly = typeof(AboutDialog).Assembly;
    // The SDK appends the source revision after '+' even in a single-file publish.
    internal static string AppVersion { get; } =
        AppAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? AppAssembly.GetName().Version!.ToString(3);

    internal AboutDialog(Window owner, bool portable)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        VersionLabel.Text = $"버전 {AppVersion}";
        ModeLabel.Text = portable ? "포터블" : "일반";
        RuntimeLabel.Text = $"Windows {RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}  ·  {RuntimeInformation.FrameworkDescription}";
        CopyrightLabel.Text = AppAssembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright;
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
