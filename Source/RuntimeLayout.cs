namespace AICore;

// Paths inside the RWAI runtime directory:
//   bin/python, bin/llamafile, models/<model>.gguf, AIServer.pyz, .version, ledgers/<world>.db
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
    public string ModelPath(ModelSpec model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Path.Combine(Models, model.FileName);
    }

    // True when every runtime file is present and the model for this tier is there at a plausible size.
    // CUSTOM accepts any .gguf the player dropped into models/. Partial downloads are ".part" files and
    // never match, so the size floor only guards against truncated files from older installers.
    public bool IsComplete(ModelSpec model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!Directory.Exists(Bin) || !Directory.Exists(Models)) return false;
        if (!File.Exists(Python) || !File.Exists(Llamafile) || !File.Exists(Server) || !File.Exists(Version)) return false;

        if (model.Size == AICoreSettings.ModelSize.CUSTOM)
            return Directory.EnumerateFiles(Models, "*.gguf").Any();

        var modelFile = new FileInfo(ModelPath(model));
        return modelFile.Exists && modelFile.Length >= model.ExpectedBytes * 9 / 10;
    }
}
