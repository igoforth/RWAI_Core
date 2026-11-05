using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using AICore.Diagnostics;

namespace AICore.Providers;

// One sign-in from the browser's point of view: a loopback listener that waits for the callback. Start binds
// 127.0.0.1 on a free port and returns the page to open; WaitAsync exchanges the code the moment the callback lands
// and returns the credentials; Cancel tears the listener down. The redirect path is fixed (/auth/callback), only the
// port varies between sign-ins, as the flow requires. Exactly one GET on the callback path whose state is this
// attempt's completes the sign-in; every other request (a favicon, a HEAD, a prefetch with another state, a repeat
// after the first) is answered without touching the transaction.
public sealed class ChatGptLogin(HttpClient http, string host, ChatGptCredentials? previous = null, string registered = "", Action<string>? onRegistration = null)
{
    private const string PageHead = """<!doctype html><html><head><meta charset="utf-8"><title>RimWorldAI</title></head><body style="font-family:sans-serif;margin:3em"><h1>RimWorldAI</h1><p>""";
    private const string PageTail = "</p><p>You can close this tab and return to the game.</p></body></html>";
    private readonly TaskCompletionSource<AuthCallback> callback = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock gate = new();
    private HttpListener? listener;

    public AuthAttempt? Attempt { get; private set; }

    // The page the browser opens; empty before Start.
    public string BrowserLink => Attempt?.AuthorizeLink() ?? "";

    public int Port { get; private set; }

    public bool Listening
    {
        get
        {
            lock (gate) return listener is { IsListening: true };
        }
    }

    public string Start()
    {
        for (var tries = 0; ; tries++)
        {
            var port = FreePort();
            var candidate = new HttpListener();
            candidate.Prefixes.Add($"http://127.0.0.1:{port.ToString(System.Globalization.CultureInfo.InvariantCulture)}/");
            try
            {
                candidate.Start();
            }
            catch (HttpListenerException) when (tries < 4)
            {
                candidate.Close();
                continue;
            }
            lock (gate) listener = candidate;
            Port = port;
            break;
        }
        Attempt = AuthAttempt.New($"http://127.0.0.1:{Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}{ChatGptAuth.CallbackPath}", host, previous, registered);
        DevLog.Provider.Debug($"ChatGPT sign-in listening on {Attempt.Redirect}; client_id {(Attempt.Registering ? "dynamic_agent_client (first registration)" : Attempt.ClientId)}");
        _ = Task.Run(ServeAsync, CancellationToken.None);
        return BrowserLink;
    }

    // The credentials once the browser came back: the code is exchanged the moment the callback lands, and the
    // listener closes afterwards.
    public async Task<ChatGptCredentials> WaitAsync(TimeSpan? timeout, CancellationToken token)
    {
        if (Attempt is null) throw new InvalidOperationException("login has not started");
        try
        {
            AuthCallback landed;
            try
            {
                landed = await callback.Task.WaitAsync(timeout ?? ChatGptAuth.CallbackTimeout, token).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                throw new ChatGptAuthException("the browser did not come back in time", ex, "timeout");
            }
            return await CompleteAsync(landed, token).ConfigureAwait(false);
        }
        finally
        {
            Close();
        }
    }

    // Exchange and validate the callback; apart from WaitAsync so a test can drive it without a browser.
    public async Task<ChatGptCredentials> CompleteAsync(AuthCallback landed, CancellationToken token)
    {
        var attempt = Attempt ?? throw new InvalidOperationException("login has not started");
        var clientId = ChatGptAuth.CheckCallback(landed, attempt);
        // a one-time code can still fail after the registration succeeded: keep the issued id first
        if (attempt.Registering) onRegistration?.Invoke(clientId);
        var body = await ChatGptAuth.ExchangeCodeAsync(http, attempt, clientId, landed.Code, token).ConfigureAwait(false);
        var jwks = await ChatGptAuth.FetchJwksAsync(http, token).ConfigureAwait(false);
        var claims = ChatGptAuth.VerifyIdToken(ChatGptAuth.Text(body["id_token"]), jwks, clientId, attempt.Nonce);
        if (previous is not null && !string.Equals(ChatGptAuth.Text(claims["sub"]), previous.Subject, StringComparison.Ordinal))
            throw new ChatGptAuthException("the browser signed in to a different ChatGPT account", "account_mismatch");
        return ChatGptAuth.CredentialsFromTokenResponse(body, claims, clientId, host);
    }

    public void Cancel()
    {
        _ = callback.TrySetCanceled();
        Close();
    }

    public void Close()
    {
        HttpListener? closing;
        lock (gate)
        {
            closing = listener;
            listener = null;
        }
        if (closing is null) return;
        try
        {
            closing.Close();
        }
        catch (ObjectDisposedException)
        {
            // already closed
        }
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListener? current;
            lock (gate) current = listener;
            if (current is null) return;
            HttpListenerContext context;
            try
            {
                context = await current.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            try
            {
                Handle(context);
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException or ProtocolViolationException)
            {
                // the browser went away mid-reply, or asked with a verb that takes no body
            }
        }
    }

    private void Handle(HttpListenerContext context)
    {
        var request = context.Request;
        var path = request.Url?.AbsolutePath ?? "";
        if (!string.Equals(request.HttpMethod, "GET", StringComparison.Ordinal) || !string.Equals(path, ChatGptAuth.CallbackPath, StringComparison.Ordinal))
        {
            DevLog.Provider.Debug($"ChatGPT sign-in listener ignored {request.HttpMethod} {(path.Length > 0 ? path : "?")}");
            Respond(context.Response, 404, "This is not the sign-in page.");
            return;
        }
        var landed = AuthCallback.Parse(request.Url?.Query ?? "");
        if (Attempt is null || !ChatGptAuth.ConstantTimeEquals(landed.State, Attempt.State))
        {
            DevLog.Provider.Debug($"ChatGPT sign-in listener ignored a callback with another state");
            Respond(context.Response, 400, "This sign-in link belongs to another attempt. Return to the game and sign in again.");
            return;
        }
        if (callback.Task.IsCompleted)
        {
            DevLog.Provider.Debug($"ChatGPT sign-in listener ignored a repeated callback");
            Respond(context.Response, 404, "This sign-in was already received.");
            return;
        }
        DevLog.Provider.Debug($"ChatGPT sign-in callback received: {(landed.Error.Length > 0 ? "error " + landed.Error : "code")}, client_id {(landed.ClientId.Length > 0 ? "present" : "absent")}");
        _ = callback.TrySetResult(landed);
        Respond(context.Response, 200, landed.Error.Length == 0 ? "Sign-in received." : "Sign-in was not completed.");
    }

    private static void Respond(HttpListenerResponse response, int status, string message)
    {
        var body = Encoding.UTF8.GetBytes(PageHead + message + PageTail);
        response.StatusCode = status;
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = body.Length;
        response.KeepAlive = false;
        using var output = response.OutputStream;
        output.Write(body, 0, body.Length);
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
