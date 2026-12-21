namespace RelayTerm;

public enum Scope { Current, Visible, All }

public sealed record Endpoint(int Id, bool Visible, bool Running);

public static class Dispatch
{
    public static int[] Targets(IEnumerable<Endpoint> tabs, int? activeId, Scope scope) =>
        tabs.Where(tab => tab.Running && (scope switch
        {
            Scope.Current => tab.Visible && tab.Id == activeId,
            Scope.Visible => tab.Visible,
            Scope.All => true,
            _ => false
        })).Select(tab => tab.Id).ToArray();

    public static string Format(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("명령을 입력하세요.");
        if (text.Any(c => c is '\u2028' or '\u2029' || char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            throw new ArgumentException("제어 문자가 포함된 명령은 전송할 수 없습니다.");
        var normalized = text.ReplaceLineEndings("\r");
        return normalized.EndsWith('\r') ? normalized : normalized + "\r";
    }
}
