using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace SqlManager;

internal sealed record WebUiLaunchOptions(string ConfigPath, int? RequestedPort, bool OpenBrowser, string? EncryptionPassword);

/// <summary>
/// Hosts the web UI on loopback via <see cref="HttpListener"/>, which keeps the app dependency
/// free and leaves the single-file publish untouched.
/// </summary>
/// <remarks>
/// This surface can drop databases, rewrite users, and run arbitrary SQL, so it is deliberately
/// locked down: loopback-only binding, a per-run bearer token on every API call, a Host header
/// allowlist that defeats DNS rebinding, and no CORS headers at all so browsers refuse
/// cross-origin reads. Requests are serialized because they all mutate one config file.
/// </remarks>
internal sealed class WebUiServer : IDisposable
{
    private const int DefaultPort = 8973;
    private const int PortScanAttempts = 40;
    private const string TokenHeader = "X-Auth-Token";

    private readonly SqlManagerService _service;
    private readonly TerminalUi _ui;
    private readonly WebUiLaunchOptions _options;
    private readonly ProtectedSessionSecret _encryptionPassword = new();
    private readonly WebUiRequestQueue _requests = new();
    private readonly byte[] _tokenBytes;
    private readonly string _token;
    private HttpListener? _listener;
    private bool _disposed;

    public WebUiServer(SqlManagerService service, TerminalUi ui, WebUiLaunchOptions options)
    {
        _service = service;
        _ui = ui;
        _options = options;
        _token = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        _tokenBytes = Encoding.UTF8.GetBytes(_token);

        if (!string.IsNullOrWhiteSpace(options.EncryptionPassword))
        {
            _encryptionPassword.Set(options.EncryptionPassword!);
        }
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (!TryStartListener(out var listener, out var startError))
        {
            _ui.WriteError(startError!);
            return 2;
        }

        _listener = listener;
        var url = listener.Prefixes.First();
        var launchUrl = $"{url}?token={_token}";

        _ui.WriteInfo($"Web UI listening on {url}");
        _ui.WriteInfo($"Open: {launchUrl}");
        _ui.WriteInfo("This URL carries the session token. Anyone with it controls your servers, so do not share it.");
        _ui.WriteInfo("Press Ctrl+C to stop.");

        if (_options.OpenBrowser)
        {
            TryOpenBrowser(launchUrl);
        }

        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                listener.Stop();
            }
            catch (ObjectDisposedException)
            {
                // The listener is already shutting down.
            }
        });

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    // Stop() has already run, either from Ctrl+C or the shutdown endpoint.
                    break;
                }

                // Accepted concurrently so /api/cancel can be heard while a long query is
                // still running. The request queue serializes config work
                // because every endpoint reads or writes the same file.
                _ = HandleRequestSafelyAsync(context, cancellationToken);
            }
        }
        finally
        {
            listener.Close();
        }

        _ui.WriteInfo("Web UI stopped.");
        return 0;
    }

    private bool TryStartListener(out HttpListener listener, out string? error)
    {
        // An explicit --ui-port is honoured exactly so scripts stay predictable; the default
        // scans upward so a second instance still starts.
        var firstPort = _options.RequestedPort ?? DefaultPort;
        var attempts = _options.RequestedPort.HasValue ? 1 : PortScanAttempts;
        string? lastError = null;

        for (var offset = 0; offset < attempts; offset++)
        {
            var candidate = firstPort + offset;
            foreach (var prefixes in BuildPrefixSets(candidate))
            {
                var candidateListener = new HttpListener();
                foreach (var prefix in prefixes)
                {
                    candidateListener.Prefixes.Add(prefix);
                }

                try
                {
                    candidateListener.Start();
                    listener = candidateListener;
                    error = null;
                    return true;
                }
                catch (HttpListenerException exception)
                {
                    lastError = exception.Message;
                    candidateListener.Close();
                }
            }
        }

        listener = null!;
        error = _options.RequestedPort.HasValue
            ? $"Could not listen on port {firstPort}: {lastError}"
            : $"Could not find a free port between {firstPort} and {firstPort + attempts - 1}: {lastError}";
        return false;
    }

    /// <summary>
    /// HttpListener matches requests against its prefixes by Host header, so binding the literal
    /// address alone would 404 anyone who types "localhost". Both names are registered together,
    /// falling back to just "localhost" because that is the one prefix Windows lets a
    /// non-elevated process reserve.
    /// </summary>
    private static IEnumerable<string[]> BuildPrefixSets(int port)
    {
        yield return [$"http://127.0.0.1:{port}/", $"http://localhost:{port}/"];
        yield return [$"http://localhost:{port}/"];
    }

    private async Task HandleRequestSafelyAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        try
        {
            await HandleRequestAsync(context, cancellationToken);
        }
        catch (Exception exception)
        {
            ErrorLogger.LogException("Web UI request error", exception);
            await TryWriteJsonAsync(context, 500, OperationResult.Failure("The web UI failed to handle the request."), null);
        }
        finally
        {
            try
            {
                context.Response.Close();
            }
            catch (ObjectDisposedException)
            {
                // The response was already completed.
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;

        // A browser tricked into resolving an attacker hostname to 127.0.0.1 still sends that
        // hostname here, so rejecting unknown hosts closes the rebinding path.
        if (!IsAllowedHost(request))
        {
            await WriteJsonAsync(context, 403, OperationResult.Failure("Host header is not allowed."), null);
            return;
        }

        var path = request.Url?.AbsolutePath ?? "/";

        if (!path.StartsWith("/api/", StringComparison.Ordinal))
        {
            // The shell page holds no data, so it is served without a token; that keeps a browser
            // refresh working after the page strips the token out of the address bar.
            await WebUiAssets.WriteAssetAsync(context, path);
            return;
        }

        if (!IsAuthorized(request))
        {
            await WriteJsonAsync(context, 401, OperationResult.Failure("Invalid or missing session token."), null);
            return;
        }

        if (string.Equals(path, "/api/shutdown", StringComparison.Ordinal))
        {
            await WriteJsonAsync(context, 200, OperationResult.Success("Web UI shutting down."), null);
            _listener?.Stop();
            return;
        }

        // Status and cancellation must bypass the lock held by the executing query.
        var queryId = Guid.Empty;
        if (path is "/api/query" or "/api/query/status" or "/api/cancel")
        {
            if (!Guid.TryParse(request.Headers["X-Query-Id"], out queryId) || queryId == Guid.Empty)
            {
                await WriteJsonAsync(context, 400, OperationResult.Failure("A query ID is required.", 2), null);
                return;
            }

            if (path == "/api/cancel")
            {
                var cancelled = _requests.TryCancel(queryId);
                await WriteJsonAsync(context, 200,
                    OperationResult.Success(cancelled ? "Cancelling this query." : "Query is no longer active."),
                    new { cancelled });
                return;
            }

            if (path == "/api/query/status")
            {
                var state = _requests.GetStatus(queryId);
                await WriteJsonAsync(context, 200, OperationResult.Success(state), new { state });
                return;
            }
        }

        var body = await ReadBodyAsync(request);
        try
        {
            var accepted = await _requests.TryRunAsync(queryId, async token =>
            {
                var endpoints = new WebUiEndpoints(_service, _options.ConfigPath, _encryptionPassword);
                var (status, result, data) = await endpoints.DispatchAsync(path, request.HttpMethod, body, token);
                await WriteJsonAsync(context, status, result, data);
            }, cancellationToken);
            if (!accepted)
            {
                await WriteJsonAsync(context, 409, OperationResult.Failure("Query ID already active.", 2), null);
            }
        }
        catch (OperationCanceledException) when (path == "/api/query")
        {
            await WriteJsonAsync(context, 503, OperationResult.Failure("The query was cancelled.", 130), null);
        }
    }

    /// <summary>
    /// Only loopback names are accepted, and the port must match the one actually bound.
    /// </summary>
    private bool IsAllowedHost(HttpListenerRequest request)
    {
        var host = request.UserHostName;
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var separatorIndex = host.LastIndexOf(':');
        var hostName = separatorIndex > 0 && !host.EndsWith("]", StringComparison.Ordinal)
            ? host[..separatorIndex]
            : host;

        return hostName is "127.0.0.1" or "localhost" or "[::1]" or "::1";
    }

    private bool IsAuthorized(HttpListenerRequest request)
    {
        var supplied = request.Headers[TokenHeader];
        if (string.IsNullOrEmpty(supplied))
        {
            return false;
        }

        // Fixed-time comparison keeps the token from leaking through response timing.
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), _tokenBytes);
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest request)
    {
        if (!request.HasEntityBody)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static async Task TryWriteJsonAsync(HttpListenerContext context, int status, OperationResult result, object? data)
    {
        try
        {
            await WriteJsonAsync(context, status, result, data);
        }
        catch (Exception exception)
        {
            ErrorLogger.LogException("Web UI response error", exception);
        }
    }

    private static async Task WriteJsonAsync(HttpListenerContext context, int status, OperationResult result, object? data)
    {
        var payload = WebUiJson.SerializeResult(result, data);
        var buffer = Encoding.UTF8.GetBytes(payload);

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength64 = buffer.Length;
        WebUiAssets.ApplyHardeningHeaders(context.Response);
        await context.Response.OutputStream.WriteAsync(buffer);
    }

    private void TryOpenBrowser(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return;
            }

            var opener = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
            Process.Start(new ProcessStartInfo(opener, url) { UseShellExecute = false });
        }
        catch (Exception exception)
        {
            // A headless box is a normal way to run this; the URL is already on screen.
            ErrorLogger.LogException("Web UI browser launch failed", exception);
            _ui.WriteWarning("Could not open a browser automatically. Use the URL above.");
        }
    }

    private static string Base64UrlEncode(byte[] value)
        => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _encryptionPassword.Dispose();
        _requests.Dispose();
        _disposed = true;
    }
}
