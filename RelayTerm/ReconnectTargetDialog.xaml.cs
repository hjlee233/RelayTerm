using System.Windows;

namespace RelayTerm;

internal partial class ReconnectTargetDialog : Window
{
    internal bool UseSaved { get; private set; }

    internal ReconnectTargetDialog(Window owner, string session, string previous, string? saved)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        Heading.Text = session;
        OldAddress.Text = previous;
        if (saved == null)
        {
            Detail.Text = "목록에 같은 경로의 세션이 없습니다. 이전 주소로 연결해도 세션을 다시 저장하지 않습니다.";
            NewTarget.Visibility = Saved.Visibility = Visibility.Collapsed;
        }
        else
        {
            Detail.Text = "세션의 접속 대상이 변경됐습니다. 이번에 연결할 주소를 선택하세요.";
            NewAddress.Text = saved;
        }
        Loaded += (_, _) => Cancel.Focus();
    }

    private void Choose(object sender, RoutedEventArgs e)
    {
        UseSaved = sender == Saved;
        DialogResult = true;
    }
}
