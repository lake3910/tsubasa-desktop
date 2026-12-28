using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using TsubasaDesk.Core.Diagnostics;
using TsubasaDesk.Core.Models;
using TsubasaDesk.Core.Networking;
using TsubasaDesk.Core.Routing;

namespace TsubasaDesk.Core.Engine;

public sealed class EngineElevationException : Exception
{
    public EngineElevationException(string message) : base(message) { }
}

/// <summary>
/// Client for the TsubasaDesk.exe --engine-host process. A user cancelling UAC
/// is an ordinary failure that never leaves a core, adapter or proxy change.
/// </summary>
public sealed class ElevatedEngineClient : IEngineSession
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string _hostExecutable;
    private readonly string _coreBinaryPath;
    private readonly string _dataDirectory;
    private readonly AppLog? _log;
    private readonly bool _requestElevation;
    private readonly SemaphoreSlim _hostGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<EngineHostMessage>> _pending = new();
    private readonly object _gate = new();
    private NamedPipeServerStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private Process? _hostProcess;
    private Task? _readLoop;
    private long _nextId;
    private bool _disposed;
    private bool _shuttingDown;
    private bool _connected;
    private EngineSnapshot _snapshot = new(EnginePhase.Idle, false, "", "", 0, 0, 0, 0, "", "", null);
    private SmartProxyStats? _routingStats;
    private IReadOnlyDictionary<string, int> _ruleHits = new Dictionary<string, int>();

    public ElevatedEngineClient(string hostExecutable, string coreBinaryPath, string dataDirectory,
        AppLog? log = null, bool requestElevation = true)
    {
        if (string.IsNullOrWhiteSpace(hostExecutable)) throw new ArgumentException("宿主程序路径不能为空。", nameof(hostExecutable));
        if (string.IsNullOrWhiteSpace(coreBinaryPath)) throw new ArgumentException("核心路径不能为空。", nameof(coreBinaryPath));
        if (string.IsNullOrWhiteSpace(dataDirectory)) throw new ArgumentException("数据目录不能为空。", nameof(dataDirectory));
        _hostExecutable = Path.GetFullPath(hostExecutable);
        _coreBinaryPath = Path.GetFullPath(coreBinaryPath);
        _dataDirectory = Path.GetFullPath(dataDirectory);
        _log = log;
        _requestElevation = requestElevation;
    }

    public string BinaryPath => _coreBinaryPath;
    public bool IsActive => Snapshot().Phase is EnginePhase.Starting or EnginePhase.Running or EnginePhase.Stopping;
    public bool IsRunning => Snapshot().Phase is EnginePhase.Starting or EnginePhase.Running;
    public SmartProxyStats? RoutingStats { get { lock (_gate) return _routingStats; } }
    public IReadOnlyDictionary<string, int> RuleHitCounts { get { lock (_gate) return _ruleHits; } }
    public EngineSnapshot Snapshot() { lock (_gate) return _snapshot; }

    public async Task StartAsync(TunnelProfile profile, RoutingRuleSet? customRules = null,
        EngineConnectionMode connectionMode = EngineConnectionMode.SystemProxy)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(profile);
        var errors = LinkCodec.Validate(profile);
        if (errors.Count > 0) throw new InvalidOperationException(errors[0]);
        try
        {
            await EnsureHostAsync();
            var reply = await RequestAsync(new EngineHostMessage
            {
                Type = "start",
                Profile = profile.Clone(),
                RulesText = customRules?.ToText() ?? "",
                ConnectionMode = connectionMode,
                CoreBinaryPath = _coreBinaryPath,
                DataDirectory = _dataDirectory
            }, TimeSpan.FromSeconds(30));
            if (!reply.Ok)
                throw new InvalidOperationException(reply.Error ?? "管理员引擎宿主未能启动连接。");
            ApplyState(reply);
        }
        catch (InvalidOperationException) { throw; }
        catch (EngineElevationException) { throw; }
        catch (Exception ex)
        {
            throw new EngineElevationException("管理员引擎启动失败：" + ex.Message);
        }
    }

    public async Task StopAsync()
    {
        if (!_connected) return;
        try
        {
            var reply = await RequestAsync(new EngineHostMessage { Type = "stop" }, TimeSpan.FromSeconds(25));
            if (reply.Snapshot is not null) ApplyState(reply);
            else lock (_gate) { _snapshot = _snapshot with { Phase = EnginePhase.Idle, Secured = false, Error = "" }; _routingStats = null; }
        }
        catch (Exception ex)
        {
            _log?.Warn("管理员引擎停止超时，关闭宿主连接以确保核心退出：" + ex.Message);
            CloseTransport();
            lock (_gate)
            {
                if (_snapshot.Phase is EnginePhase.Starting or EnginePhase.Running or EnginePhase.Stopping)
                    _snapshot = _snapshot with { Phase = EnginePhase.Faulted, Secured = false, Error = "管理员引擎未在限定时间内停止，连接已断开。" };
                _routingStats = null;
            }
        }
    }

    private async Task EnsureHostAsync()
    {
        await _hostGate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connected && _hostProcess is { HasExited: false }) return;
            CloseTransport();
            var pipeName = "TsubasaDeskEngine-" + Guid.NewGuid().ToString("N");
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            Process? host = null;
            try
            {
                var argument = $"--engine-host {pipeName} {nonce}";
                var psi = new ProcessStartInfo
                {
                    FileName = _hostExecutable,
                    Arguments = argument,
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(_hostExecutable)!,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                if (_requestElevation) psi.Verb = "runas";
                try { host = Process.Start(psi); }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    throw new EngineElevationException("已取消管理员授权，未启动连接，也没有修改系统代理或网卡。");
                }
                catch (Win32Exception ex)
                {
                    throw new EngineElevationException("无法启动管理员引擎宿主：" + ex.Message);
                }
                if (host is null) throw new EngineElevationException("无法启动管理员引擎宿主。");
                using var connectTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                await server.WaitForConnectionAsync(connectTimeout.Token);
                var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
                    bufferSize: 8192, leaveOpen: true);
                var writer = new StreamWriter(server, Utf8, 8192, leaveOpen: true) { AutoFlush = true };
                await _writeGate.WaitAsync();
                try
                {
                    await writer.WriteLineAsync(EngineHostProtocol.Serialize(new EngineHostMessage
                        { Type = "hello", Nonce = nonce }));
                }
                finally { _writeGate.Release(); }
                using var helloTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var ackLine = await reader.ReadLineAsync(helloTimeout.Token);
                var ack = ackLine is null ? null : EngineHostProtocol.Deserialize(ackLine);
                if (ack is not { Type: "hello", Ok: true })
                    throw new EngineElevationException("管理员引擎宿主握手失败。");
                lock (_gate)
                {
                    _pipe = server;
                    _reader = reader;
                    _writer = writer;
                    _hostProcess = host;
                    _connected = true;
                    _shuttingDown = false;
                    _snapshot = _snapshot with { Phase = EnginePhase.Idle, Secured = false, Error = "" };
                }
                _readLoop = Task.Run(() => ReadLoopAsync(reader));
                _log?.Info("管理员引擎宿主已就绪（UAC 已确认）。");
            }
            catch (OperationCanceledException)
            {
                try { host?.Kill(); } catch { }
                try { server.Dispose(); } catch { }
                throw new EngineElevationException("等待管理员引擎宿主连接超时。");
            }
            catch
            {
                try { host?.Kill(); } catch { }
                try { server.Dispose(); } catch { }
                throw;
            }
        }
        finally { _hostGate.Release(); }
    }

    private async Task<EngineHostMessage> RequestAsync(EngineHostMessage message, TimeSpan timeout)
    {
        var id = Interlocked.Increment(ref _nextId);
        message.Id = id;
        var tcs = new TaskCompletionSource<EngineHostMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            StreamWriter? writer;
            lock (_gate) writer = _writer;
            if (writer is null) throw new EngineElevationException("管理员引擎宿主尚未连接。");
            await _writeGate.WaitAsync();
            try { await writer.WriteLineAsync(EngineHostProtocol.Serialize(message)); }
            finally { _writeGate.Release(); }
            return await tcs.Task.WaitAsync(timeout);
        }
        catch (TimeoutException) { throw new EngineElevationException("管理员引擎宿主未及时响应。"); }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task ReadLoopAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                EngineHostMessage? message;
                try { message = EngineHostProtocol.Deserialize(line); }
                catch (Exception) { continue; }
                if (message is null) continue;
                if (message.Type == "reply")
                {
                    if (_pending.TryRemove(message.Id, out var completion)) completion.TrySetResult(message);
                }
                else if (message.Type == "state") ApplyState(message);
            }
        }
        catch { }
        bool unexpected;
        lock (_gate)
        {
            _connected = false;
            unexpected = !_shuttingDown && _snapshot.Phase is EnginePhase.Starting or EnginePhase.Running or EnginePhase.Stopping;
            if (unexpected)
                _snapshot = _snapshot with
                {
                    Phase = EnginePhase.Faulted,
                    Secured = false,
                    Error = "管理员引擎宿主已退出，连接已断开。核心与网卡由宿主清理；如路由未恢复，请重新连接或重启。"
                };
            _routingStats = null;
        }
        foreach (var pending in _pending.ToArray())
            if (_pending.TryRemove(pending.Key, out var completion))
                completion.TrySetException(new EngineElevationException(
                    unexpected ? "管理员引擎宿主已退出。" : "管理员引擎宿主已关闭连接。"));
    }

    private void ApplyState(EngineHostMessage message)
    {
        lock (_gate)
        {
            if (message.Snapshot is not null) _snapshot = message.Snapshot;
            _routingStats = message.RoutingStats;
            _ruleHits = message.RuleHits is null
                ? new Dictionary<string, int>()
                : new Dictionary<string, int>(message.RuleHits);
        }
    }

    private void CloseTransport()
    {
        NamedPipeServerStream? pipe;
        StreamReader? reader;
        StreamWriter? writer;
        Process? host;
        lock (_gate)
        {
            _connected = false;
            pipe = _pipe; reader = _reader; writer = _writer; host = _hostProcess;
            _pipe = null; _reader = null; _writer = null; _hostProcess = null;
        }
        try { writer?.Dispose(); } catch { }
        try { reader?.Dispose(); } catch { }
        try { pipe?.Dispose(); } catch { }
        try { if (host is not null && !host.HasExited) host.WaitForExit(300); } catch { }
        try { host?.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate) _shuttingDown = true;
        try
        {
            if (_connected)
            {
                try { await RequestAsync(new EngineHostMessage { Type = "shutdown" }, TimeSpan.FromSeconds(4)); }
                catch { }
            }
        }
        finally
        {
            Process? host;
            lock (_gate) host = _hostProcess;
            CloseTransport();
            try { if (host is not null && !host.HasExited) await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            try { if (host is not null && !host.HasExited) host.Kill(); } catch { }
            try { host?.Dispose(); } catch { }
            _hostGate.Dispose();
            _writeGate.Dispose();
        }
    }
}
