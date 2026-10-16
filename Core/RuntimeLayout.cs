namespace AICore;

// Paths inside the RWAI runtime directory:
//   bin/python, bin/llamafile, models/<model>.gguf, AIServer.pyz, .version, installed.json, ledgers/<world>.db
public sealed class RuntimeLayout(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    public string Bin => Path.Combine(Root, "bin");
    public string Models => Path.Combine(Root, "models");
    public string Ledgers => Path.Combine(Root, "ledgers");
    public string Python => Path.Combine(Bin, RuntimeCatalog.PythonFileName);
    public string Llamafile => Path.Combine(Bin, RuntimeCatalog.Llamafile.FileName);
    public string Server => Path.Combine(Root, RuntimeCatalog.Server.FileName);
    public string Version => Path.Combine(Root, RuntimeCatalog.VersionFileName);
    public string Installed => Path.Combine(Root, InstalledManifest.FileName);
    public string ModelPath(ModelSpec model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Path.Combine(Models, model.FileName);
    }

    // True when every runtime file and the model for this tier are the files the installer downloaded: each at
    // the size installed.json records for it, or present and not empty when the record has no entry for it.
    // CUSTOM accepts any non-empty .gguf the player dropped into models/. Partial downloads are ".part" files
    // and never match. The catalog's estimates play no part here.
    public bool IsComplete(ModelSpec model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var installed = InstalledManifest.Load(Installed);
        if (!RuntimeFilesVerify(installed)) return false;

        if (model.Size == ModelSize.CUSTOM)
            return Directory.EnumerateFiles(Models, "*.gguf").Any(path => new FileInfo(path).Length > 0);

        return installed.Verifies(ModelPath(model));
    }

    // The python, llamafile, server archive and version pin: what every provider needs, model or not.
    public bool HasRuntimeFiles => RuntimeFilesVerify(InstalledManifest.Load(Installed));

    private bool RuntimeFilesVerify(InstalledManifest installed) =>
        Directory.Exists(Bin) && Directory.Exists(Models)
        && installed.Verifies(Python) && installed.Verifies(Llamafile) && installed.Verifies(Server) && File.Exists(Version);
}
