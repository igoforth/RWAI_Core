using Verse;

namespace AICore;

// The fields for a server the player runs, as the Runtime card edits them: the address, the key (kept only as the
// player types it, never shown back) and the model, loaded from the server's record when the page opens and
// saved with a check of the endpoint when the player presses Check. Requests run on the thread pool against the
// live transport; the card reads the fields each frame under the lock.
public sealed class CustomServerSetup(Func<JsonRpcTransport?> transport)
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private readonly Lock gate = new();
    private bool loaded;
    private string? keyToSend;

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

    // Whether the server holds a key for this address; the key itself never comes back from the server.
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

    public ProviderStatusWire? Status => transport()?.Provider;

    // Fill the fields from the server's record once per page opening; call each frame, it returns at once after that.
    public void LoadOnce()
    {
        lock (gate)
        {
            if (loaded || Current == Phase.Loading) return;
            Current = Phase.Loading;
        }
        _ = Task.Run(async () =>
        {
            var config = await Attempt(t => t.ProviderConfigAsync(Token())).ConfigureAwait(false);
            lock (gate)
            {
                loaded = config is not null;
                Current = Phase.Idle;
                if (config is null) return;
                Address = config.Address;
                Model = config.Model;
                HasKey = config.HasKey;
            }
        }, CancellationToken.None);
    }

    // Save what the fields hold and reach the endpoint; the result lands in Checked, Models and Error.
    public void Check()
    {
        ProviderCheckParams parameters;
        lock (gate)
        {
            if (Current is Phase.Checking or Phase.Loading) return;
            Current = Phase.Checking;
            Error = "";
            parameters = new ProviderCheckParams(Address.Trim(), keyToSend, Model.Trim());
        }
        _ = Task.Run(async () =>
        {
            var result = await Attempt(t => t.ProviderCheckAsync(parameters, Token())).ConfigureAwait(false);
            lock (gate)
            {
                if (result is null)
                {
                    Current = Phase.Failed;
                    return;
                }
                Current = Phase.Checked;
                Checked = result.ProviderStatus;
                Models = result.Models;
                Address = result.Config.Address;
                Model = result.Config.Model;
                HasKey = result.Config.HasKey;
                keyToSend = null;
                Error = result.ProviderStatus.LastError;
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

    private async Task<T?> Attempt<T>(Func<JsonRpcTransport, Task<T>> request) where T : class
    {
        var live = transport();
        if (live is null || !live.IsConnected)
        {
            lock (gate) Error = "RWAI_ProviderServerNotRunning".Translate();
            return null;
        }
        try
        {
            return await request(live).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonRpcException or IOException or InvalidOperationException or OperationCanceledException)
        {
            LogTool.Warning($"custom server request failed: {ex.Message}");
            lock (gate) Error = ex.Message;
            return null;
        }
    }
}
