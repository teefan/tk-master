using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using TkMaster.Models;

namespace TkMaster.Services;

public sealed class RpfmException : Exception
{
    public RpfmException(string message) : base(message) { }
}

public sealed class RpfmStatus
{
    public bool Connected { get; set; }
    public bool ServerReachable { get; set; }
    public string? Version { get; set; }
    public bool StartedByUs { get; set; }
    public string Game { get; set; } = "";
    public bool SchemaLoaded { get; set; }
    public bool VanillaLoaded { get; set; }
    public bool AssemblyKitLoaded { get; set; }
    public string? Error { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>
/// Owns the connection to rpfm_server: starts it (via Flatpak or whatever the config says) when needed,
/// keeps one JSON-RPC 2.0 WebSocket session open, and selects Total War: THREE KINGDOMS.
/// </summary>
public sealed class RpfmClient : IAsyncDisposable
{
    private const string GameKey = "three_kingdoms";
    private readonly AppPaths _paths;
    private readonly ConfigStore _config;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly object _statusLock = new();
    private readonly object _logLock = new();

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private TaskCompletionSource<int>? _sessionTcs;
    private Process? _serverProcess;
    private int _nextId;
    private volatile bool _ready;
    private RpfmStatus _status = new();

    public RpfmClient(AppPaths paths, ConfigStore config)
    {
        _paths = paths;
        _config = config;
    }

    /// <summary>Serialize high-level operations (multi-step flows like diagnostics or loc fix) with this.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public RpfmStatus Status
    {
        get { lock (_statusLock) return CloneStatus(_status); }
    }

    private static RpfmStatus CloneStatus(RpfmStatus s) => new()
    {
        Connected = s.Connected, ServerReachable = s.ServerReachable, Version = s.Version, StartedByUs = s.StartedByUs,
        Game = s.Game, SchemaLoaded = s.SchemaLoaded, VanillaLoaded = s.VanillaLoaded, AssemblyKitLoaded = s.AssemblyKitLoaded,
        Error = s.Error, UpdatedAt = s.UpdatedAt,
    };

    private void SetStatus(Action<RpfmStatus> mutate)
    {
        lock (_statusLock)
        {
            mutate(_status);
            _status.UpdatedAt = DateTime.UtcNow;
        }
    }

    // ------------------------------------------------------------------ lifecycle

    public async Task EnsureReadyAsync(CancellationToken ct = default)
    {
        if (_ready && _ws is { State: WebSocketState.Open }) return;
        await _connectLock.WaitAsync(ct);
        try
        {
            if (_ready && _ws is { State: WebSocketState.Open }) return;
            await ConnectCoreAsync(ct);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task<RpfmStatus> ForceReconnectAsync(CancellationToken ct = default)
    {
        await _connectLock.WaitAsync(ct);
        try
        {
            await TeardownConnectionAsync(sendDisconnect: _ready);
            await ConnectCoreAsync(ct);
        }
        catch (Exception ex)
        {
            SetStatus(s => { s.Connected = false; s.Error = ex.Message; });
            throw;
        }
        finally
        {
            _connectLock.Release();
        }
        return Status;
    }

    private async Task TeardownConnectionAsync(bool sendDisconnect)
    {
        var ws = _ws;
        _ready = false;
        if (ws is { State: WebSocketState.Open } && sendDisconnect)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await CallRawAsync("session.disconnect", null, cts.Token);
            }
            catch { /* best effort */ }
        }
        try { _receiveCts?.Cancel(); } catch { }
        try { ws?.Abort(); ws?.Dispose(); } catch { }
        _ws = null;
        _receiveCts = null;
        FailAllPending("RPFM connection was closed.");
    }

    private async Task ConnectCoreAsync(CancellationToken ct)
    {
        await TeardownConnectionAsync(sendDisconnect: false);
        var cfg = _config.Current;

        var version = await ProbeVersionAsync(ct);
        if (version is null)
        {
            StartServerProcess(cfg);
            var deadline = DateTime.UtcNow.AddSeconds(45);
            while (DateTime.UtcNow < deadline && version is null)
            {
                await Task.Delay(400, ct);
                version = await ProbeVersionAsync(ct);
            }
            if (version is null)
                throw new RpfmException("RPFM server did not start. Is the RPFM Flatpak installed? (flatpak install --user ./rpfm-v5.3.4.flatpak) See the server log in the app data folder.");
        }

        var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
        await ws.ConnectAsync(new Uri(cfg.RpfmWsUrl), ct);
        _ws = ws;
        _receiveCts = new CancellationTokenSource();
        _sessionTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _receiveTask = Task.Run(() => ReceiveLoopAsync(ws, _receiveCts.Token), CancellationToken.None);

        // Wait for the session.connected notification.
        var sessionId = await WaitWithTimeout(_sessionTcs.Task, TimeSpan.FromSeconds(10), ct);

        // Select the game; this loads schema + dependency cache.
        var job = await CallRawAsync("session.set_game", new { game = GameKey, rebuild_dependencies = true }, ct);
        var statusEl = await WaitJobAsync(job, ct, TimeSpan.FromSeconds(180));
        var st = statusEl.Deserialize<SessionStatusDto>(JsonDefaults.SnakeCase) ?? new SessionStatusDto();

        // No cache yet? Generate it (reads the vanilla packs once, ~5 s on NVMe).
        if (st.Dependencies is null || !st.Dependencies.VanillaLoaded)
        {
            AppLog.Info("3K dependency cache missing/outdated — generating it via RPFM.");
            var cacheJob = await CallRawAsync("dependencies.generate_cache", new { }, ct);
            var cacheEl = await WaitJobAsync(cacheJob, ct, TimeSpan.FromSeconds(900));
            st = cacheEl.Deserialize<SessionStatusDto>(JsonDefaults.SnakeCase) ?? st;
        }

        _ready = true;
        SetStatus(s =>
        {
            s.Connected = true; s.ServerReachable = true; s.Version = version; s.StartedByUs = _serverProcess is not null;
            s.Game = st.Game; s.SchemaLoaded = st.SchemaLoaded;
            s.VanillaLoaded = st.Dependencies?.VanillaLoaded ?? false;
            s.AssemblyKitLoaded = st.Dependencies?.AssemblyKitLoaded ?? false;
            s.Error = st.Dependencies?.Error;
        });
        AppLog.Info($"RPFM {version} connected (session {sessionId}), game={st.Game}, vanillaLoaded={st.Dependencies?.VanillaLoaded}.");
    }

    private void StartServerProcess(AppConfig cfg)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = cfg.RpfmCommand,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
            };
            foreach (var arg in cfg.RpfmArgs) psi.ArgumentList.Add(arg);
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => AppendServerLog(e.Data);
            proc.ErrorDataReceived += (_, e) => AppendServerLog(e.Data);
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _serverProcess = proc;
            AppLog.Info($"Started RPFM server: {cfg.RpfmCommand} {string.Join(' ', cfg.RpfmArgs)} (pid {proc.Id})");
        }
        catch (Exception ex)
        {
            throw new RpfmException($"Could not start RPFM server ({cfg.RpfmCommand}): {ex.Message}");
        }
    }

    private void AppendServerLog(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        try
        {
            lock (_logLock)
                File.AppendAllText(_paths.RpfmServerLog, line + Environment.NewLine);
        }
        catch { /* ignore */ }
    }

    private async Task<string?> ProbeVersionAsync(CancellationToken ct)
    {
        try
        {
            var cfg = _config.Current;
            using var resp = await _http.GetAsync(cfg.RpfmHttpBase.TrimEnd('/') + "/version", ct);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : "unknown";
        }
        catch { return null; }
    }

    private static async Task<T> WaitWithTimeout<T>(Task<T> task, TimeSpan timeout, CancellationToken ct)
    {
        var done = await Task.WhenAny(task, Task.Delay(timeout, ct));
        if (done != task) throw new RpfmException("Timed out waiting for the RPFM server.");
        return await task;
    }

    // ------------------------------------------------------------------ status

    /// <summary>Cheap status refresh that never starts the server and never throws.</summary>
    public async Task<RpfmStatus> RefreshStatusAsync()
    {
        if (!(_ready && _ws is { State: WebSocketState.Open }))
        {
            var version = await ProbeVersionAsync(CancellationToken.None);
            SetStatus(s =>
            {
                s.Connected = false;
                s.ServerReachable = version is not null;
                if (version is not null) s.Version = version;
            });
            return Status;
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var el = await CallRawAsync("session.status", new { }, cts.Token);
            var st = el.Deserialize<SessionStatusDto>(JsonDefaults.SnakeCase) ?? new SessionStatusDto();
            SetStatus(s =>
            {
                s.Connected = true; s.ServerReachable = true;
                s.Game = st.Game; s.SchemaLoaded = st.SchemaLoaded;
                s.VanillaLoaded = st.Dependencies?.VanillaLoaded ?? false;
                s.AssemblyKitLoaded = st.Dependencies?.AssemblyKitLoaded ?? false;
                s.Error = st.Dependencies?.Error;
            });
        }
        catch (Exception ex)
        {
            SetStatus(s => { s.Error = ex.Message; });
        }
        return Status;
    }

    // ------------------------------------------------------------------ JSON-RPC

    public async Task<JsonElement> CallAsync(string method, object? parameters = null, CancellationToken ct = default)
    {
        await EnsureReadyAsync(ct);
        return await CallRawAsync(method, parameters, ct);
    }

    private async Task<JsonElement> CallRawAsync(string method, object? parameters, CancellationToken ct)
    {
        var ws = _ws;
        if (ws is null || ws.State != WebSocketState.Open)
            throw new RpfmException("Not connected to the RPFM server.");

        var id = Interlocked.Increment(ref _nextId);
        var envelope = new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters is not null) envelope["params"] = parameters;
        var payload = JsonSerializer.Serialize(envelope, JsonDefaults.SnakeCase);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await _sendLock.WaitAsync(ct);
            try
            {
                await ws.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, ct);
            }
            finally
            {
                _sendLock.Release();
            }
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            return await tcs.Task;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[1024 * 1024];
        using var ms = new MemoryStream();
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                WebSocketReceiveResult res;
                try
                {
                    res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                }
                catch (OperationCanceledException) { break; }
                catch (WebSocketException) { break; }
                catch (ObjectDisposedException) { break; }

                if (res.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buffer, 0, res.Count);
                if (!res.EndOfMessage) continue;

                var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                ms.SetLength(0);
                HandleMessage(text);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("RPFM receive loop ended: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_ws, ws))
            {
                _ready = false;
                SetStatus(s => s.Connected = false);
                FailAllPending("RPFM server connection closed.");
            }
        }
    }

    private void HandleMessage(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number &&
                _pending.TryRemove(idEl.GetInt32(), out var tcs))
            {
                if (root.TryGetProperty("error", out var err)) tcs.TrySetException(new RpfmException(FormatError(err)));
                else tcs.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
                return;
            }
            if (root.TryGetProperty("method", out var methodEl))
            {
                var method = methodEl.GetString();
                if (method == "session.connected" && root.TryGetProperty("params", out var p) &&
                    p.TryGetProperty("session_id", out var sid) && sid.ValueKind == JsonValueKind.Number)
                {
                    _sessionTcs?.TrySetResult(sid.GetInt32());
                }
                // job.updated notifications are ignored: jobs are followed by polling.
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Bad RPFM message: " + ex.Message);
        }
    }

    private static string FormatError(JsonElement err)
    {
        var msg = err.TryGetProperty("message", out var m) ? m.GetString() ?? "Unknown RPFM error" : "Unknown RPFM error";
        if (err.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.String)
        {
            var d = details.GetString();
            if (!string.IsNullOrEmpty(d) && !msg.Contains(d)) msg = $"{msg}: {d}";
        }
        return msg;
    }

    private void FailAllPending(string reason)
    {
        foreach (var kv in _pending)
            if (_pending.TryRemove(kv.Key, out var tcs)) tcs.TrySetException(new RpfmException(reason));
    }

    // ------------------------------------------------------------------ jobs

    /// <summary>Calls a job method and waits for its result. Returns the job's result element.</summary>
    public async Task<JsonElement> CallJobAsync(string method, object? parameters, TimeSpan timeout, CancellationToken ct = default)
    {
        await EnsureReadyAsync(ct);
        var started = await CallRawAsync(method, parameters, ct);
        return await WaitJobAsync(started, ct, timeout);
    }

    private async Task<JsonElement> WaitJobAsync(JsonElement started, CancellationToken ct, TimeSpan timeout)
    {
        if (!started.TryGetProperty("job", out var jobEl) || jobEl.ValueKind != JsonValueKind.Number)
        {
            // Some methods answer synchronously; accept that too.
            return started;
        }
        var jobId = jobEl.GetInt64();
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var st = await CallRawAsync("job.status", new { job = jobId }, ct);
            var state = st.TryGetProperty("state", out var s) ? s.GetString() : null;
            if (state == "finished")
                return st.TryGetProperty("result", out var result) ? result.Clone() : default;
            if (state == "failed")
            {
                var message = st.TryGetProperty("error", out var err) ? FormatError(err) : "Job failed";
                throw new RpfmException(message);
            }
            if (state == "cancelled") throw new RpfmException("RPFM job was cancelled.");
            if (DateTime.UtcNow > deadline) throw new RpfmException("Timed out waiting for the RPFM job.");
            await Task.Delay(250, ct);
        }
    }

    // ------------------------------------------------------------------ helpers

    public static object PackSource(string packKey) => new Dictionary<string, string> { ["pack"] = packKey };

    public static string JsonValueToString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "",
        _ => el.GetRawText(),
    };

    public async ValueTask DisposeAsync()
    {
        try { await TeardownConnectionAsync(sendDisconnect: _ready); } catch { }
        if (_serverProcess is not null)
        {
            try
            {
                // The standalone rpfm_server exits on its own after the last session disconnects.
                await Task.Delay(800);
                if (!_serverProcess.HasExited) _serverProcess.Kill(entireProcessTree: true);
            }
            catch { /* ignore */ }
            _serverProcess.Dispose();
            _serverProcess = null;
        }
        _http.Dispose();
    }
}
