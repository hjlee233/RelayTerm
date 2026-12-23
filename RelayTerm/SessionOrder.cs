using System.IO;
using System.Globalization;
using System.Text.Json.Serialization;

namespace RelayTerm;

[JsonConverter(typeof(JsonStringEnumConverter<SessionSort>))]
internal enum SessionSort { Custom, Ascending, Descending, External }

// A null anchor appends to Parent. The empty folder path is the root.
internal sealed record SessionDrop(string Parent, object? Anchor = null, bool After = false)
{
    public static string ParentOf(object item) => item is Profile p ? p.Folder : Path.GetDirectoryName((string)item) ?? "";
}

internal sealed partial class SessionStore
{
    // Sorting is a view over the saved manual order, never a destructive rewrite of it.
    private sealed record TreeSorting(SessionSort Default, Dictionary<string, SessionSort> Overrides, string[] External)
    {
        public static readonly TreeSorting Empty = new(SessionSort.Custom, new(Names), []);

        public TreeSorting WithMode(string? folder, SessionSort mode)
        {
            if (folder == null) return this with { Default = mode, Overrides = new(Names) };
            var next = new Dictionary<string, SessionSort>(Overrides, Names);
            if (mode == Default) next.Remove(folder);
            else next[folder] = mode;
            return this with { Overrides = next };
        }

        public TreeSorting WithSource(Catalog source)
        {
            var keys = source.Folders.Cast<object>().Concat(source.Profiles).Select(TreeKeyOf);
            return this with { External = keys.Union(External, Names).ToArray() };
        }

        public TreeSorting RenameFolder(string from, string to)
        {
            string Move(string key) => key.StartsWith(from + @"\", StringComparison.OrdinalIgnoreCase)
                ? to + key[from.Length..] : key;
            var next = new Dictionary<string, SessionSort>(Names);
            foreach (var (folder, mode) in Overrides)
                next[Names.Equals(folder, from) ? to : Move(folder)] = mode;
            return this with { Overrides = next, External = External.Select(Move).ToArray() };
        }

        public TreeSorting? Normalize(IReadOnlyList<string> folders, HashSet<string> keys)
        {
            var known = new HashSet<string>(folders, Names) { "" };
            var fallback = Enum.IsDefined(Default) ? Default : SessionSort.Custom;
            var next = new Dictionary<string, SessionSort>(Names);
            if (Overrides != null)
                foreach (var (folder, mode) in Overrides)
                    if (known.Contains(folder) && mode != fallback && Enum.IsDefined(mode)) next[folder] = mode;
            var external = External?.Intersect(keys, Names).ToArray() ?? [];
            return fallback == SessionSort.Custom && next.Count == 0 && external.Length == 0
                ? null : new(fallback, next, external);
        }
    }

    private TreeSorting sorting = TreeSorting.Empty;
    private readonly Dictionary<string, int> externalPositions = new(Names);
    private static readonly StringComparer NaturalNames = StringComparer.Create(CultureInfo.CurrentCulture,
        CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    internal SessionSort? SortMode(string? folder) => folder == null
        ? sorting.Overrides.Count == 0 ? sorting.Default : null
        : sorting.Overrides.GetValueOrDefault(folder, sorting.Default);

    internal bool HasExternalOrder => externalPositions.Count > 0;

    internal void SortSessions(string? folder, SessionSort mode, Catalog? source = null)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentException("정렬 방식을 확인하세요.");
        if (folder != null) folder = Canonical(folder);
        var next = sorting.WithMode(folder, mode);
        if (mode == SessionSort.External && source != null)
        {
            var known = Folders.Cast<object>().Concat(Profiles)
                .Where(item => folder == null || Names.Equals(SessionDrop.ParentOf(item), folder))
                .Select(TreeKeyOf).ToHashSet(Names);
            if (!source.Folders.Cast<object>().Concat(source.Profiles).Any(item => known.Contains(TreeKeyOf(item))))
                throw new ArgumentException("선택한 외부 설정에서 경로와 이름이 일치하는 항목을 찾지 못했습니다.");
            next = next.WithSource(source);
        }
        if (mode == SessionSort.External && next.External.Length == 0)
            throw new ArgumentException("외부 설정의 원본 순서가 없습니다.");
        Commit(Folders, Profiles, sort: next);
    }

    internal IEnumerable<T> SortSiblings<T>(string parent, IEnumerable<T> rows, Func<T, object> tag)
    {
        string Label(T row) => tag(row) is Profile p ? p.Name : Path.GetFileName((string)tag(row));
        var mode = SortMode(parent);
        if (mode == SessionSort.Custom) return rows.OrderBy(row => TreePosition(tag(row)));
        if (mode == SessionSort.External)
            return rows.OrderBy(row => externalPositions.GetValueOrDefault(TreeKeyOf(tag(row)), int.MaxValue))
                .ThenBy(row => TreePosition(tag(row)));
        // NumericOrdering compares each digit run, including every octet of an IPv4 label.
        var grouped = rows.OrderBy(row => tag(row) is Profile);
        return mode == SessionSort.Descending
            ? grouped.ThenByDescending(Label, NaturalNames).ThenByDescending(Label, Names)
            : grouped.ThenBy(Label, NaturalNames).ThenBy(Label, Names);
    }

    // A session and folder may share a name. Only folder keys end in a separator.
    // Missing or obsolete hints never hide entries in older or hand-edited files.
    private readonly Dictionary<string, int> treeOrder = new(Names);
    internal static string TreeKeyOf(object item) => item is Profile p ? Path.Combine(p.Folder, p.Name) : (string)item + @"\";

    private void SetTreeOrder(Document doc)
    {
        sorting = doc.Sorting ?? TreeSorting.Empty;
        externalPositions.Clear();
        foreach (var key in sorting.External) externalPositions.TryAdd(key, externalPositions.Count);
        treeOrder.Clear();
        foreach (var key in doc.TreeOrder ?? [])
            if (!string.IsNullOrEmpty(key)) treeOrder.TryAdd(key, treeOrder.Count);
    }

    internal int TreePosition(object item) => treeOrder.GetValueOrDefault(TreeKeyOf(item), int.MaxValue);

    internal string? MoveError(IReadOnlyList<object> items, SessionDrop drop)
    {
        if (items.Count == 0 || items.Contains(drop.Anchor)) return "이동할 위치를 선택하세요.";
        if (items[0] is string folder && items.Count == 1)
        {
            if (folder.Length == 0 || Under(drop.Parent, folder)) return "자기 자신이나 하위 폴더로 이동할 수 없습니다.";
            var path = Path.Combine(drop.Parent, Path.GetFileName(folder));
            if (!Names.Equals(path, folder) && Folders.Contains(path, Names)) return "같은 이름의 폴더가 있습니다.";
        }
        else
        {
            var names = new HashSet<string>(Names);
            foreach (var item in items)
                if (item is not Profile p || !names.Add(p.Name)) return "같은 이름의 세션을 함께 이동할 수 없습니다.";
            var moving = items.ToHashSet();
            if (Profiles.Any(p => Names.Equals(p.Folder, drop.Parent) && names.Contains(p.Name) && !moving.Contains(p)))
                return "같은 이름의 세션이 있습니다.";
        }
        return null;
    }

    // Return the path changes only after the same atomic save as a normal edit.
    internal Dictionary<object, object> MoveItems(IReadOnlyList<object> items, SessionDrop drop)
    {
        if (MoveError(items, drop) is { } error) throw new ArgumentException(error);
        string parent = Canonical(drop.Parent);
        var moved = new Dictionary<object, object>();
        var ordered = Folders.Cast<object>().Concat(Profiles).OrderBy(TreePosition).ToList();
        var selected = items.ToHashSet();
        if (ordered.RemoveAll(selected.Contains) != items.Count)
            throw new InvalidOperationException("항목이 변경되었습니다. 목록을 새로 고치세요.");
        // Start from what the user sees, including hidden siblings during search.
        // Only the destination switches to manual order.
        var nextSort = sorting.WithMode(parent, SessionSort.Custom);
        if (SortMode(parent) != SessionSort.Custom)
        {
            bool Sibling(object item) => Names.Equals(SessionDrop.ParentOf(item), parent);
            var visibleOrder = SortSiblings(parent, ordered.Where(Sibling), item => item).ToArray();
            ordered.RemoveAll(Sibling);
            ordered.AddRange(visibleOrder);
        }
        int index = ordered.Count;
        if (drop.Anchor is { } anchor)
        {
            index = ordered.IndexOf(anchor);
            if (index < 0 || !Names.Equals(SessionDrop.ParentOf(anchor), parent))
                throw new InvalidOperationException("이동할 위치를 다시 확인하세요.");
            if (drop.After) index++;
        }
        if (items[0] is string from)
        {
            var path = Path.Combine(parent, Path.GetFileName(from));
            if (from != path)
            {
                nextSort = nextSort.RenameFolder(from, path);
                foreach (var folder in Folders.Where(f => Under(f, from)))
                    moved[folder] = path + folder[from.Length..];
                foreach (var p in Profiles.Where(p => Under(p.Folder, from)))
                    moved[p] = p with { Folder = path + p.Folder[from.Length..] };
            }
        }
        else
        {
            foreach (Profile p in items)
                if (p.Folder != parent) moved[p] = p with { Folder = parent };
        }
        ordered.InsertRange(index, items);
        var next = ordered.Select(item => moved.GetValueOrDefault(item, item)).ToArray();
        var renamed = moved.ToDictionary(item => TreeKeyOf(item.Key), item => TreeKeyOf(item.Value), Names);
        Commit(next.OfType<string>().ToArray(), next.OfType<Profile>().ToArray(), order: next.Select(TreeKeyOf),
            sort: nextSort, rename: key => renamed.GetValueOrDefault(key, key));
        return moved;
    }
}
