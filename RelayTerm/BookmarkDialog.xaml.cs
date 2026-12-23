using System.Windows;

namespace RelayTerm;

internal partial class BookmarkDialog : Window
{
    private readonly IReadOnlyList<SftpBookmark> items;
    private readonly int index;
    internal SftpBookmark? Result { get; private set; }

    internal BookmarkDialog(Window owner, IReadOnlyList<SftpBookmark> items, int index, string path = "")
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        this.items = items;
        this.index = index;
        var current = index >= 0 ? items[index] : null;
        Title = current == null ? "북마크 추가" : "북마크 편집";
        Remove.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
        Label.Text = current?.Name ?? (path == "/" ? "/" : path.Split('/')[^1]);
        LocationBox.Text = current?.Path ?? path;
        Loaded += (_, _) => { Label.Focus(); Label.SelectAll(); };
    }

    private void Delete(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Save(object sender, RoutedEventArgs e)
    {
        string path = LocationBox.Text.Trim();
        if (path.Length > 1) path = path.TrimEnd('/');
        var item = new SftpBookmark(Label.Text.Trim(), path);
        try
        {
            item.Validate();
            if (items.Where((_, i) => i != index).Any(other => other.Path == item.Path))
                throw new ArgumentException("이미 등록된 경로입니다.");
            if (index < 0 && items.Count >= SftpBookmark.Limit)
                throw new ArgumentException($"북마크는 최대 {SftpBookmark.Limit}개까지 등록할 수 있습니다.");
        }
        catch (ArgumentException ex) { Error.Text = ex.Message; return; }
        Result = item;
        DialogResult = true;
    }
}
