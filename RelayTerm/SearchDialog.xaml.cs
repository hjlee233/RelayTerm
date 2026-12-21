using System.Windows;
using System.Windows.Input;

namespace RelayTerm;

internal partial class SearchDialog : Window
{
    private readonly TerminalSearchBuffer buffer;
    private List<int> results = [];
    private int position;

    internal SearchDialog(TerminalSearchBuffer buffer)
    {
        this.buffer = buffer;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Query.TextChanged += (_, _) => FindMatches();
        CaseSensitive.Checked += (_, _) => FindMatches();
        CaseSensitive.Unchecked += (_, _) => FindMatches();
        Loaded += (_, _) => { Reload(); FocusQuery(); };
    }

    internal void FocusQuery()
    {
        Query.Focus();
        Query.SelectAll();
    }

    // Keep the text stable while traversing results, even if a log is streaming.
    internal void Reload()
    {
        Output.Text = buffer.Snapshot();
        Info.Text = Output.Text.Length == 0
            ? "이 탭에 표시된 출력이 없습니다."
            : $"최근 출력  ·  {DateTime.Now:HH:mm:ss} 기준";
        FindMatches();
    }

    private void FindMatches()
    {
        string query = Query.Text;
        Hint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        results = TerminalSearchBuffer.Matches(Output.Text, query, CaseSensitive.IsChecked == true);
        Previous.IsEnabled = Next.IsEnabled = results.Count > 0;
        position = results.Count - 1;
        if (results.Count > 0) Reveal();
        else
        {
            Count.Text = query.Length == 0 ? "" : "결과 없음";
            Output.Select(0, 0);
            Output.ScrollToEnd();
        }
    }

    private void Reveal()
    {
        Count.Text = $"{position + 1:N0} / {results.Count:N0}";
        int start = results[position];
        Output.Select(start, Query.Text.Length);
        int line = Output.GetLineIndexFromCharacterIndex(start);
        if (line >= 0) Output.ScrollToLine(Math.Max(0, line - 3));
        var bounds = Output.GetRectFromCharacterIndex(start);
        if (!bounds.IsEmpty && (bounds.Left < 0 || bounds.Left + 80 > Output.ViewportWidth))
            Output.ScrollToHorizontalOffset(Math.Max(0, Output.HorizontalOffset + bounds.Left - 50));
    }

    private void Move(int delta)
    {
        if (results.Count == 0) return;
        position = (position + delta + results.Count) % results.Count;
        Reveal();
    }

    private void GoPrevious(object sender, RoutedEventArgs e) => Move(-1);
    private void GoNext(object sender, RoutedEventArgs e) => Move(1);
    private void RefreshOutput(object sender, RoutedEventArgs e) => Reload();
    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        switch (Keyboard.Modifiers, e.Key)
        {
            case (ModifierKeys.None, Key.Escape): Close(); break;
            case (ModifierKeys.Control, Key.F): FocusQuery(); break;
            case (ModifierKeys.None, Key.F5): Reload(); break;
            case (ModifierKeys.None, Key.F3): Move(1); break;
            case (ModifierKeys.Shift, Key.F3): Move(-1); break;
            case (ModifierKeys.None, Key.Enter) when Query.IsKeyboardFocusWithin: Move(1); break;
            case (ModifierKeys.Shift, Key.Enter) when Query.IsKeyboardFocusWithin: Move(-1); break;
            default: return;
        }
        e.Handled = true;
    }
}
