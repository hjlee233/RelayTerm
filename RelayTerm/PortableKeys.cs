using System.IO;
using System.Text.Json;

namespace RelayTerm;

// Only path references are stored. Scope them to the saved session and destination.
internal sealed class PortableKeys(string appRoot)
{
    private readonly string root = Path.GetFullPath(appRoot);
    private string MapFile => Path.Combine(root, "Config", "KeyLinks.json");
    private Dictionary<string, string> links = new();
    private string? loadError;

    private static string Id(Profile profile) =>
        $"{Path.Combine(profile.Folder, profile.Name)}|{profile.User}|{profile.Host}|{profile.Port}";

    public string? Reload()
    {
        try
        {
            links = Read();
            loadError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            loadError = "Config\\KeyLinks.json을 읽을 수 없습니다. 파일을 확인한 후 세션 목록을 새로 고치세요.";
        }
        return loadError;
    }

    private Dictionary<string, string> Read()
    {
        try
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(MapFile));
            if (data == null || data.Values.Any(string.IsNullOrWhiteSpace)) throw new JsonException();
            return data;
        }
        catch (FileNotFoundException) { return new(); }
    }

    public string? SavedPath(Profile profile) => links.GetValueOrDefault(Id(profile));

    public Profile Apply(Profile profile)
    {
        if (profile.Kind != ShellKind.Ssh || profile.IsQuick) return profile;
        if (loadError != null) throw new InvalidOperationException(loadError);
        if (SavedPath(profile) is not { } path) return profile;
        if (!Path.IsPathFullyQualified(path))
        {
            if (Path.IsPathRooted(path) || path.Split('\\','/').Contains(".."))
                throw new ArgumentException("잘못된 PEM 경로입니다. 세션을 우클릭해서 키를 다시 지정하세요.");
            path = Path.GetFullPath(path, root);
        }
        if (!Profile.LocalKeyExists(path))
            throw new InvalidOperationException($"지정된 PEM 키를 찾을 수 없습니다.\n{path}\n\n세션을 우클릭해서 키를 변경하거나 지정을 해제하세요.");
        return profile with { Identity = path };
    }

    public void Set(Profile profile, string? file)
    {
        if (profile.Kind != ShellKind.Ssh || profile.IsQuick)
            throw new ArgumentException("저장된 SSH 세션만 키를 지정할 수 있습니다.");
        var updated = Read();
        if (file == null) updated.Remove(Id(profile));
        else
        {
            if (!Profile.LocalKeyExists(file))
                throw new ArgumentException("로컬 드라이브에서 접근 가능한 개인 키를 선택하세요.");
            string relative = Path.GetRelativePath(root, file);
            updated[Id(profile)] = relative.StartsWith(@"..\", StringComparison.Ordinal) ? file : relative;
        }

        // Replace atomically in the same directory, keeping the previous map on write failure.
        string temporary = MapFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(updated, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, MapFile, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        links = updated;
        loadError = null;
    }
}
