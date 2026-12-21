using System.Windows;

namespace RelayTerm;

internal sealed class TerminalSearch
{
    private readonly TerminalSearchBuffer buffer = new();
    private SearchDialog? dialog;

    internal void Observe(string output) => buffer.Observe(output);
    internal string CurrentLine() => buffer.CurrentLine();

    internal void Show(Window owner, string title)
    {
        if (dialog == null)
        {
            dialog = new SearchDialog(buffer)
            {
                Owner = owner, Icon = owner.Icon, Title = $"터미널 출력 검색 · {title}"
            };
            dialog.Closed += (_, _) => dialog = null;
            dialog.Show();
        }
        else
        {
            if (dialog.WindowState == WindowState.Minimized) dialog.WindowState = WindowState.Normal;
            dialog.Activate();
            dialog.Reload();
            dialog.FocusQuery();
        }
    }

    internal void Clear()
    {
        buffer.Clear();
        dialog?.Reload();
    }

    internal void Close()
    {
        buffer.Clear(close: true);
        dialog?.Close();
    }
}
