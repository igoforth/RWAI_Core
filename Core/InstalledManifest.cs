using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICore;

// One downloaded file as the installer recorded it: its size (Content-Length, or the bytes written when the
// server sent none; a resumed .part counts the whole file), where it came from (the release tag, the model
// file name or the URL) and when.
public sealed record InstalledFile(long Bytes, string Source, DateTime InstalledAt);

// RWAI/installed.json: what the installer downloaded, by file name, written atomically after each file completes.
// It is the record the completeness checks compare file sizes against, so the catalog's estimates are never
// consulted once a download has happened; a file without an entry (an install made before the record existed)
// counts when it is present and not empty.
public sealed class InstalledManifest
{
    public const string FileName = "installed.json";

    private readonly Dictionary<string, InstalledFile> _files;

    public InstalledManifest()
        : this(new Dictionary<string, InstalledFile>(StringComparer.Ordinal))
    {
    }

    public InstalledManifest(IReadOnlyDictionary<string, InstalledFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        _files = new Dictionary<string, InstalledFile>(files, StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, InstalledFile> Files => _files;

    // A missing or unreadable record is an empty one; the install is then checked by presence alone.
    public static InstalledManifest Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new InstalledManifest();
            var files = JsonSerializer.Deserialize(File.ReadAllText(path), InstalledJsonContext.Default.DictionaryStringInstalledFile);
            return files is null ? new InstalledManifest() : new InstalledManifest(files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogTool.Warning($"The installed-files record could not be read and is ignored: {ex.Message}");
            return new InstalledManifest();
        }
    }

    // Written through a temporary file and a rename, so a crash mid-write leaves the previous record.
    public void Save(string path)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_files, InstalledJsonContext.Default.DictionaryStringInstalledFile));
        File.Move(temporary, path, overwrite: true);
    }

    public void Record(string filePath, long bytes, string source, DateTime installedAt) =>
        _files[Path.GetFileName(filePath)] = new InstalledFile(bytes, source, installedAt);

    // Where the file at the path came from (a release tag, a model file name), or null without a record of it.
    public string? SourceOf(string filePath) => _files.TryGetValue(Path.GetFileName(filePath), out var recorded) ? recorded.Source : null;

    // Drops the records of the named files; true when any was there.
    public bool Forget(params string[] fileNames)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        var any = false;
        foreach (var name in fileNames) any |= _files.Remove(name);
        return any;
    }

    // Whether the file at the path is the one that was downloaded: present at exactly the recorded size, or,
    // with no record of it, present and not empty.
    public bool Verifies(string filePath)
    {
        var file = new FileInfo(filePath);
        if (!file.Exists) return false;
        return _files.TryGetValue(file.Name, out var recorded) ? file.Length == recorded.Bytes : file.Length > 0;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, InstalledFile>))]
internal sealed partial class InstalledJsonContext : JsonSerializerContext;
