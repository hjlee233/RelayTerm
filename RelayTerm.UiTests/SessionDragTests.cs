using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RelayTerm;

internal static partial class TabTests
{
    private static void CheckSessionDrag(SessionStore store)
    {
        var original = File.ReadAllBytes(store.FilePath);
        var tree = Find<TreeView>("Sessions");
        var root = Find<Border>("SessionRootDrop");
        var mark = Find<Border>("SessionDropMark");
        var a = new Profile("a", "Lab", ShellKind.Ssh, "a.invalid");
        var b = a with { Name = "b", Host = "b.invalid" };
        TreeViewItem Row(object tag) => Visuals<TreeViewItem>(tree).Single(r => Equals(r.Tag, tag));
        Point At(object tag, double fraction = 0.5)
        {
            window.UpdateLayout();
            var row = Row(tag);
            var header = (Border)row.Template.FindName("Row", row);
            var point = header.TranslatePoint(new Point(55, header.ActualHeight * fraction), tree);
            Check(ReferenceEquals(Call("SessionRowAt", point, true), header), $"hit test header for {(tag as Profile)?.Name ?? tag}");
            return point;
        }
        void Begin(object tag)
        {
            var point = At(tag);
            Check((bool)Call("BeginSessionDrag", Row(tag), point), "capture session tree");
        }
        void Move(Point point)
        {
            Call("TrackSessionDrag", point);
            window.UpdateLayout();
        }
        void Finish(Point point)
        {
            Call("FinishSessionDrag", point);
            window.UpdateLayout();
            Check(!tree.IsMouseCaptured && !mark.IsVisible && !root.IsVisible, "release capture and hide drop indicators");
        }
        try
        {
            store.Import(new Catalog([a, b], []) { Folders = ["Lab", @"Lab\Sub", "Empty"] }, ImportMode.Replace);
            Call("FillTree", new object[] { null });
            Begin(b);
            var before = At(a, 0.15);
            Move(before);
            Check(mark.IsVisible && mark.Height == 2 && root.IsVisible, "session insertion line and root target");
            Finish(before);
            Check(Equals(((TreeViewItem)Row("Lab").Items[1]).Tag, b), "reorder siblings");
            Begin("Lab");
            Move(At(@"Lab\Sub"));
            Check(!mark.IsVisible && tree.Cursor == Cursors.No, "reject descendant drop");
            Call("CancelSessionDrag");
            Check(!tree.IsMouseCaptured && !root.IsVisible, "cancel drag restores tree");
            Begin("Empty");
            var after = At("Lab", 0.95);
            Move(after);
            Check(mark.Height == 2, "folder lower edge inserts after full subtree");
            Finish(after);
            Begin(b);
            var into = At("Empty");
            Move(into);
            Check(mark.IsVisible && mark.Height > 2, "highlight empty folder");
            Finish(into);
            b = b with { Folder = "Empty" };
            Check(Equals(((TreeViewItem)tree.SelectedItem).Tag, b), "moved session remains selected");
            Call("PickSession", Row(a), ModifierKeys.Control);
            Begin(b);
            Move(At("Lab"));
            var top = root.TranslatePoint(new Point(40, 10), tree);
            Move(top);
            Finish(top);
            a = a with { Folder = "" };
            b = b with { Folder = "" };
            Check(((List<Profile>)Call("SelectedProfiles")).SequenceEqual(new[] { a, b }),
                "move multiple sessions to root in visual order and retain selection");
            Begin("Empty");
            var first = At("Lab", 0.1);
            Move(first);
            Finish(first);
            Call("Reload");
            window.UpdateLayout();
            Check(tree.Items.Cast<TreeViewItem>().Select(r => r.Tag).SequenceEqual(new object[] { "Empty", "Lab", a, b }),
                "manual root order survives reload");
            Begin("Lab");
            var outside = new Point(-10, 0);
            Move(outside);
            Finish(outside);
            Check(tree.Items[1] == Row("Lab"), "outside drop has no effect");
            Begin(b);
            var child = At(@"Lab\Sub");
            Move(child);
            Finish(child);
            b = b with { Folder = @"Lab\Sub" };
            Begin(b);
            var parent = At("Lab");
            Move(parent);
            Finish(parent);
            b = b with { Folder = "Lab" };
            Check(Equals(((TreeViewItem)Row("Lab").Items[1]).Tag, b), "lift session into parent folder");
            Begin(b);
            var blank = new Point(60, tree.ActualHeight - 25);
            Move(blank);
            Check(mark.IsVisible && mark.Height == 2, "empty space below tree accepts root drop");
            Finish(blank);
            b = b with { Folder = "" };
            Check(Equals(((TreeViewItem)tree.SelectedItem).Tag, b), "blank area moves to root");
            Row("Lab").IsExpanded = false;
            var search = Find<TextBox>("Search");
            search.Text = "Lab";
            Begin(@"Lab\Sub");
            Move(At("Lab", 0.1));
            Finish(At("Lab", 0.1));
            Check(search.Text == "" && tree.Items.Cast<TreeViewItem>().Select(r => r.Tag)
                .SequenceEqual(new object[] { "Empty", "Sub", "Lab", a, b }),
                "moving a filtered folder preserves hidden siblings and selects in the full tree");
            CheckSessionSorting(store);
        }
        finally
        {
            Call("CancelSessionDrag");
            File.WriteAllBytes(store.FilePath, original);
            store.Load();
            Call("FillTree", new object[] { null });
        }
    }

    private static void CheckSessionSorting(SessionStore store)
    {
        var tree = Find<TreeView>("Sessions");
        var search = Find<TextBox>("Search");
        TreeViewItem Folder(string path) => Visuals<TreeViewItem>(tree).Single(row => Equals(row.Tag, path));
        string[] Names(string path) => Folder(path).Items.Cast<TreeViewItem>().Select(t => t.Tag)
            .OfType<Profile>().Select(p => p.Name).ToArray();
        MenuItem Choice(string scope, string label) => Menu(Folder("운영").ContextMenu, scope)
            .Items.OfType<MenuItem>().Single(i => Equals(i.Header, label));
        void Sort(string scope, string label)
        {
            var item = Choice(scope, label);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.UpdateLayout();
            Check(Choice(scope, label).IsChecked, $"sort choice checked for {scope} / {label}");
        }
        var profiles = new[] { "운영", @"운영\하위", "품질" }.SelectMany(folder =>
            new[] { 10, 100, 2 }.Select(n => new Profile($"10.0.0.{n}", folder, ShellKind.Ssh, "test.invalid"))).ToArray();
        store.Import(new Catalog(profiles, []) { Folders = ["운영", @"운영\하위", "품질"] }, ImportMode.Replace);
        store.MoveItems([profiles[1]], new("운영", profiles[0]));
        Call("FillTree", "운영");
        window.UpdateLayout();
        var external = new[] { "10.0.0.10", "10.0.0.100", "10.0.0.2" };
        var ascending = new[] { "10.0.0.2", "10.0.0.10", "10.0.0.100" };
        Sort("이 폴더만 정렬", "이름 오름차순");
        Check(Names("운영").SequenceEqual(ascending) && Names(@"운영\하위").SequenceEqual(external) &&
            Names("품질").SequenceEqual(external) && !Choice("전체 목록 정렬", "이름 오름차순").IsChecked,
            "folder sort affects direct siblings only");
        Sort("전체 목록 정렬", "이름 내림차순");
        Check(Names("운영").SequenceEqual(ascending.Reverse()) && Names(@"운영\하위").SequenceEqual(ascending.Reverse()) &&
            Names("품질").SequenceEqual(ascending.Reverse()), "global name sort includes nested folders");
        Sort("이 폴더만 정렬", "사용자 지정 순서");
        Check(Names("운영").SequenceEqual(new[] { external[1], external[0], external[2] }),
            "custom sort restores dragged order");
        search.Text = "운영";
        window.UpdateLayout();
        Sort("전체 목록 정렬", "외부 설정 순서");
        Check(search.Text == "운영" && Names("운영").SequenceEqual(external), "sorting preserves filter");
        search.Clear();
        Call("Reload");
        window.UpdateLayout();
        Check(Names("품질").SequenceEqual(external) && Choice("전체 목록 정렬", "외부 설정 순서").IsChecked,
            "global sort includes filtered-out rows and persists after reload");
    }
}
