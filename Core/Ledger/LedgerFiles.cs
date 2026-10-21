using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace AICore.Ledger;

// One database per world under RWAI/ledgers/. The file name is the world seed made safe for a path plus a short
// hash of the full seed; two worlds that share a seed share a file and still keep their own timelines.
public sealed class LedgerFiles(string root)
{
    public string Root { get; } = Path.GetFullPath(root);

    public string PathFor(string worldKey) => Path.Combine(Root, FileName(worldKey));

    public static string FileName(string worldKey)
    {
        ArgumentNullException.ThrowIfNull(worldKey);
        var safe = new StringBuilder();
        foreach (var c in worldKey)
        {
            if (safe.Length == 32) break;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_') _ = safe.Append(c);
        }
        if (safe.Length == 0) _ = safe.Append("world");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(worldKey)))[..8];
        return $"{safe}-{hash}.db";
    }

    public LedgerFile Open(string worldKey)
    {
        _ = Directory.CreateDirectory(Root);
        return LedgerFile.Open(PathFor(worldKey));
    }
}

// An opened database file: checked once with quick_check and brought to the current schema. A file that fails to
// open or check is moved aside with a ".corrupt-<timestamp>" suffix (with its WAL and shm) and a fresh one takes
// its place, so a damaged ledger costs its history, never the game. A file whose schema is newer than this build
// is neither touched nor replaced: Open throws and the host runs without a ledger.
public sealed class LedgerFile
{
    private LedgerFile(string path, bool quarantined)
    {
        Path = path;
        Quarantined = quarantined;
    }

    public string Path { get; }

    // True when this open replaced a damaged file.
    public bool Quarantined { get; }

    public static LedgerFile Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        path = System.IO.Path.GetFullPath(path);
        _ = Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        try
        {
            OpenAndCheck(path);
            return new LedgerFile(path, quarantined: false);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException)
        {
            LogTool.Error($"Ledger {path} failed its open check and is being quarantined: {ex.Message}");
            Quarantine(path);
            OpenAndCheck(path);
            return new LedgerFile(path, quarantined: true);
        }
    }

    internal SqliteConnection OpenConnection(bool readOnly, int cacheKib)
    {
        var connection = new SqliteConnection(ConnectionString(Path, readOnly));
        try
        {
            connection.Open();
            LedgerSchema.Configure(connection, cacheKib);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string ConnectionString(string path, bool readOnly) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        // Pooling would keep the file open after the last connection is disposed; the writer and reader own theirs.
        Pooling = false,
    }.ToString();

    private static void OpenAndCheck(string path)
    {
        using var connection = new SqliteConnection(ConnectionString(path, readOnly: false));
        connection.Open();
        LedgerSchema.Configure(connection, LedgerSchema.WriterCacheKib);
        if (!LedgerSchema.QuickCheck(connection))
            throw new InvalidDataException("quick_check reported damage");
        try
        {
            LedgerSchema.Migrate(connection);
        }
        catch (SqliteException ex)
        {
            // a sound file whose migration failed (locked, disk full) is left as it is: the ledger stays unavailable this
            // time and the step runs again at the next open, rather than the history being quarantined
            throw new InvalidOperationException($"migrating ledger {path} failed: {ex.Message}", ex);
        }
    }

    private static void Quarantine(string path)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var file = path + suffix;
            if (File.Exists(file)) File.Move(file, $"{path}.corrupt-{stamp}{suffix}", overwrite: true);
        }
    }
}
