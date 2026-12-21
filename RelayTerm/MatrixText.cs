using System.IO;
using System.Text;

namespace RelayTerm;

internal static class MatrixText
{
    // Carl Sagan, Pale Blue Dot — https://www.planetary.org/worlds/pale-blue-dot
    public const string DefaultText = "Look again at that dot. That's here. That's home. That's us.";

    private const int MaxBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static string FileName(string sessions) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sessions))!, "MatrixText.txt");

    public static byte[] Load(string sessions)
    {
        try { return ReadText(FileName(sessions)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Utf8.GetBytes(DefaultText);
        }
    }

    public static byte[] Import(string sessions, string source)
    {
        byte[] bytes = ReadText(source);
        string target = FileName(sessions);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
            created = false;
            return bytes;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    public static void Reset(string sessions)
    {
        try { File.Delete(FileName(sessions)); }
        catch (DirectoryNotFoundException) { }
    }

    public static char Digit(byte[] bytes, long index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (bytes.Length == 0) throw new ArgumentException("텍스트가 비어 있습니다.", nameof(bytes));
        int value = bytes[(index >> 3) % bytes.Length];
        return (value & (0x80 >> (int)(index & 7))) == 0 ? '0' : '1';
    }

    private static byte[] ReadText(string path)
    {
        const string limit = "UTF-8로 변환한 크기가 1 MiB 이하인 텍스트를 선택하세요.";
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        // UTF-32 ASCII has the largest source-to-UTF-8 size ratio.
        long length = input.Length;
        if (length > 4L * MaxBytes + 4) throw new InvalidDataException(limit);
        var data = new byte[(int)length];
        input.ReadExactly(data);
        ReadOnlySpan<byte> raw = data;
        (Encoding encoding, int skip) = raw switch
        {
            [0xFF, 0xFE, 0x00, 0x00, ..] => ((Encoding)new UTF32Encoding(false, false, true), 4),
            [0x00, 0x00, 0xFE, 0xFF, ..] => (new UTF32Encoding(true, false, true), 4),
            [0xFF, 0xFE, ..] => (new UnicodeEncoding(false, false, true), 2),
            [0xFE, 0xFF, ..] => (new UnicodeEncoding(true, false, true), 2),
            [0xEF, 0xBB, 0xBF, ..] => (Utf8, 3),
            _ => (Utf8, 0)
        };

        string text;
        try { text = encoding.GetString(raw[skip..]).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("UTF-8 또는 BOM이 있는 UTF-16·UTF-32 텍스트를 선택하세요.", ex);
        }
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("텍스트가 비어 있습니다.");
        foreach (char ch in text)
            if (char.IsControl(ch) && ch is not ('\t' or '\r' or '\n'))
                throw new InvalidDataException("바이너리나 제어 문자가 포함된 파일은 사용할 수 없습니다.");
        if (Utf8.GetByteCount(text) > MaxBytes) throw new InvalidDataException(limit);
        return Utf8.GetBytes(text);
    }
}
