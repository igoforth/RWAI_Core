namespace AICore;

// Paths inside the RWAI runtime directory:
//   bin/llamafile, bin/claude/, models/<model>.gguf, installed.json, providers/, ledgers/<world>.db, logs/, tmp/
public sealed class RuntimeLayout(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    public string Bin => Path.Combine(Root, "bin");
    public string Models => Path.Combine(Root, "models");
    public string Ledgers => Path.Combine(Root, "ledgers");
    public string Logs => Path.Combine(Root, "logs");
    public string Tmp => Path.Combine(Root, "tmp");
    // the hosted providers' records: owner-only credentials, the custom server's address and key
    public string Providers => Path.Combine(Root, "providers");
    public string Llamafile => Path.Combine(Bin, RuntimeCatalog.Llamafile.FileName);
    public string Installed => Path.Combine(Root, InstalledManifest.FileName);

    public string ModelPath(ModelSpec model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Path.Combine(Models, model.FileName);
    }

    public string ModelPath(string fileName) => Path.Combine(Models, fileName);

    // True when llamafile and the model for this tier are the files the installer downloaded: each at the size
    // installed.json records for it, or present and not empty when the record has no entry for it. CUSTOM accepts
    // any non-empty .gguf the player dropped into models/. Partial downloads are ".part" files and never match. The
    // catalog's estimates play no part here.
    public bool IsComplete(ModelSpec model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var installed = InstalledManifest.Load(Installed);
        if (!RuntimeFilesVerify(installed)) return false;

        if (model.Size == ModelSize.CUSTOM)
            return Directory.EnumerateFiles(Models, "*.gguf").Any(path => new FileInfo(path).Length > 0);

        return installed.Verifies(ModelPath(model));
    }

    // llamafile, which the local model needs; a hosted provider needs no file at all.
    public bool HasRuntimeFiles => RuntimeFilesVerify(InstalledManifest.Load(Installed));

    private bool RuntimeFilesVerify(InstalledManifest installed) =>
        Directory.Exists(Bin) && Directory.Exists(Models) && installed.Verifies(Llamafile);

    // The files an earlier layout kept here, removed when found: the Python interpreter, the server archive and its
    // version pin, and the interpreter's unpacked folders.
    public static IReadOnlyList<string> SupersededFiles { get; } = ["bin/python", "bin/python.exe", "AIServer.pyz", ".version"];

    public void RemoveSuperseded()
    {
        try
        {
            foreach (var relative in SupersededFiles)
            {
                var path = Path.Combine(Root, relative);
                if (File.Exists(path)) File.Delete(path);
            }
            if (!Directory.Exists(Root)) return;
            foreach (var folder in Directory.EnumerateDirectories(Root, "python-*"))
                Directory.Delete(folder, recursive: true);
            var installed = InstalledManifest.Load(Installed);
            if (installed.Forget("python", "python.exe", "AIServer.pyz")) installed.Save(Installed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogTool.Warning($"Could not remove the superseded runtime files: {ex.Message}");
        }
    }
}
