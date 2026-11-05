using AICore.Providers;
using Verse;

namespace AICore;

// The fields for a server the player runs, as the Runtime card edits them: the address, the key (kept only as the
// player types it, never shown back) and the model, loaded from the provider's record when the page opens and
// saved with a check of the endpoint when the player presses Check; and what is known about the saved server
// whatever provider is chosen (the record on disk, and the live status while this provider is the one running),
// kept across provider switches. Requests run on the thread pool against the provider; the card reads the fields each
// frame under the lock.
public sealed class CustomServerSetup(Func<ICustomServerSetup?> provider, Func<bool>? active = null)
{
    public const string WireName = "custom";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private readonly Lock gate = new();
    private bool loaded;
    private string? keyToSend;
    private string? knownAddress;
    private string? knownModel;

    public enum Phase
    {
        Idle,
        Loading,
        Checking,
        Checked,
        Failed,
    }

    public Phase Current { get; private set; }

    public string Address { get; set; } = "";

    public string Model { get; set; } = "";

    // Whether the record holds a key for this address; the key itself never comes back from the record.
    public bool HasKey { get; private set; }

    // What the player typed for the key since the page opened, shown masked; null means keep the saved key.
    public string? Key
    {
        get => keyToSend;
        set => keyToSend = value;
    }

    public IReadOnlyList<ProviderModelWire> Models { get; private set; } = [];

    public ProviderStatusWire? Checked { get; private set; }

    public string Error { get; private set; } = "";

    // The provider's live status while it is the one running, else null.
    public ProviderStatusWire? Live => active?.Invoke() == true ? provider()?.Status.ToWire() : null;

    // The saved server's address and model as the record last read; empty while none is saved.
    public string KnownAddress
    {
        get
        {
            lock (gate) return knownAddress ?? provider()?.Record.Address ?? "";
        }
    }

    public string KnownModel
    {
        get
        {
            lock (gate) return knownModel ?? provider()?.Record.Model ?? "";
        }
    }

    public bool SetUp => KnownAddress.Length > 0;

    // Fill the fields from the record once per page opening; call each frame, it returns at once after that.
    public void LoadOnce()
    {
        lock (gate)
        {
            if (loaded || Current == Phase.Loading) return;
            Current = Phase.Loading;
        }
        _ = Task.Run(async () =>
        {
            var record = await Attempt(async p =>
            {
                await p.LoadAsync(Token()).ConfigureAwait(false);
                return p.Record;
            }).ConfigureAwait(false);
            lock (gate)
            {
                loaded = record is not null;
                Current = Phase.Idle;
                if (record is null) return;
                Address = record.Address;
                Model = record.Model;
                HasKey = record.HasKey;
                knownAddress = record.Address;
                knownModel = record.Model;
            }
        }, CancellationToken.None);
    }

    // Save what the fields hold and reach the endpoint; the result lands in Checked, Models and Error.
    public void Check()
    {
        string address;
        string? key;
        string model;
        lock (gate)
        {
            if (Current is Phase.Checking or Phase.Loading) return;
            Current = Phase.Checking;
            Error = "";
            address = Address.Trim();
            key = keyToSend;
            model = Model.Trim();
        }
        _ = Task.Run(async () =>
        {
            var target = provider();
            var status = await Attempt(p => p.ConfigureAsync(address, key, model, Token())).ConfigureAwait(false);
            lock (gate)
            {
                if (status is null || target is null)
                {
                    Current = Phase.Failed;
                    return;
                }
                Current = Phase.Checked;
                Checked = status.ToWire();
                Models = target.Models;
                var record = target.Record;
                Address = record.Address;
                Model = record.Model;
                HasKey = record.HasKey;
                knownAddress = record.Address;
                knownModel = record.Model;
                keyToSend = null;
                Error = status.LastError;
            }
        }, CancellationToken.None);
    }

    public void Forget()
    {
        lock (gate)
        {
            loaded = false;
            keyToSend = null;
            Checked = null;
            Models = [];
            Error = "";
            Current = Phase.Idle;
        }
    }

    private static CancellationToken Token() => new CancellationTokenSource(RequestTimeout).Token;

    private async Task<T?> Attempt<T>(Func<ICustomServerSetup, Task<T>> request) where T : class
    {
        var live = provider();
        if (live is null)
        {
            lock (gate) Error = "RWAI_ProviderServerNotRunning".Translate();
            return null;
        }
        try
        {
            return await request(live).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ProviderException or IOException or InvalidOperationException or OperationCanceledException)
        {
            LogTool.Warning($"custom server request failed: {ex.Message}");
            lock (gate) Error = ex.Message;
            return null;
        }
    }
}
