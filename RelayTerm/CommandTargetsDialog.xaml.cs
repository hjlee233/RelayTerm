using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace RelayTerm;

internal partial class CommandTargetsDialog : Window
{
    private readonly List<(CheckBox Box, string Label, bool Unknown)> items = [];
    private readonly Action<string>? copy;
    private readonly string? source;

    internal bool Discard { get; private set; }
    internal bool Selected(int index) => items[index].Box.IsChecked == true;

    internal CommandTargetsDialog(Window owner, Scope scope, string? source = null, Action<string>? copy = null)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        this.source = source;
        this.copy = copy;
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        if (source == null)
        {
            Heading.Text = "일괄 전송 대상  ·  " + (scope == Scope.All ? "모든 세션" :
                scope == Scope.Visible ? "보이는 세션" : "현재 탭 설정");
            Hint.Text = "체크를 해제한 탭은 닫을 때까지 ‘보이는 세션’과 ‘모든 세션’에서 제외됩니다. " +
                        "‘현재 세션’으로 직접 보내는 명령은 계속 전달됩니다.";
        }
        else
        {
            Title = Heading.Text = "명령 전송 실패";
            Height = 560;
            Hint.Text = "일부 입력이 전달됐을 수 있습니다. 터미널을 확인한 뒤 재전송할 탭만 선택하세요. " +
                        "다음 명령을 보내면 이 기록은 지워집니다.";
            CheckAll.Visibility = Visibility.Collapsed;
            Forget.Visibility = CopyList.Visibility = Original.Visibility = Visibility.Visible;
            OriginalRow.Height = new GridLength(1, GridUnitType.Star);
            SourceText.Text = source;
            Apply.Content = "선택한 탭에 재전송";
            Dismiss.Content = "닫기";
            Loaded += (_, _) => Dismiss.Focus();
        }
    }

    internal void AddTarget(string label, bool selected, bool available, bool unknown)
    {
        var text = new TextBlock { Text = label + (available ? "" : "   ·   재전송 불가"), TextWrapping = TextWrapping.Wrap };
        var box = new CheckBox { Content = text, IsChecked = selected, IsEnabled = available, Margin = new Thickness(0, 7, 0, 7) };
        System.Windows.Automation.AutomationProperties.SetName(box, text.Text);
        items.Add((box, label, unknown));
        Rows.Children.Add(box);
        if (unknown)
        {
            Notice.Visibility = Visibility.Visible;
            if (source == null) OmitUnknown.Visibility = Visibility.Visible;
        }
        box.Checked += CountChanged;
        box.Unchecked += CountChanged;
        UpdateCount();
    }

    private void CountChanged(object sender, RoutedEventArgs e) => UpdateCount();
    private void UpdateCount()
    {
        int selected = items.Count(item => item.Box.IsChecked == true);
        CountLabel.Text = $"{selected}개 선택  /  {items.Count}개";
        Apply.IsEnabled = source == null || selected > 0;
    }

    private void SelectAll(object sender, RoutedEventArgs e)
    {
        foreach (var item in items) if (item.Box.IsEnabled) item.Box.IsChecked = true;
    }

    private void ExcludeUnknown(object sender, RoutedEventArgs e)
    {
        foreach (var item in items) if (item.Unknown) item.Box.IsChecked = false;
    }

    private void CopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            copy!(sender == CopyList ? string.Join(Environment.NewLine, items.Select(item => item.Label)) : source!);
            CountLabel.Text = sender == CopyList ? "실패 목록을 복사했습니다." : "명령을 복사했습니다.";
        }
        catch (ExternalException) { CountLabel.Text = "복사 실패 · 다시 시도하세요."; }
    }

    private void ForgetClick(object sender, RoutedEventArgs e) { Discard = true; DialogResult = false; }
    private void ApplyClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
