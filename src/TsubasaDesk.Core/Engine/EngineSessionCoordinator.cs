using TsubasaDesk.Core.Diagnostics;
using TsubasaDesk.Core.Models;
using TsubasaDesk.Core.Routing;

namespace TsubasaDesk.Core.Engine;

/// <summary>
/// Keeps the ordinary in-process supervisor for UDP system-proxy use and
/// hands TUN / Fake-TCP connections to the elevated engine host.
/// </summary>
public sealed class EngineSessionCoordinator : IEngineSession
{
    private readonly YamabikoEngine _direct;
    private readonly ElevatedEngineClient _elevated;
    private IEngineSession? _active;
    private bool _starting;
    private bool _stopRequestedDuringStart;
    private EngineConnectionMode _startingMode;
    private DateTimeOffset? _startingAt;

    public EngineSessionCoordinator(string binaryPath, string runtimeDirectory, string dataDirectory,
        string hostExecutable, AppLog? log = null)
    {
        _direct = new YamabikoEngine(binaryPath, runtimeDirectory, log);
        _elevated = new ElevatedEngineClient(hostExecutable, binaryPath, dataDirectory, log);
    }

    public string BinaryPath => _direct.BinaryPath;
    public bool IsActive => _starting || _active?.IsActive == true;
    public bool IsRunning => _starting || _active?.IsRunning == true;
    public SmartProxyStats? RoutingStats => _active?.RoutingStats;
    public IReadOnlyDictionary<string, int> RuleHitCounts => _active?.RuleHitCounts ?? new Dictionary<string, int>();
    public EngineSnapshot Snapshot() => _active?.Snapshot()
        ?? (_starting
            ? new EngineSnapshot(EnginePhase.Starting, false, "", "", 0, 0, 0, 0, "",
                "正在请求管理员授权并启动引擎…", _startingAt, false, null, _startingMode)
            : _direct.Snapshot());

    public async Task StartAsync(TunnelProfile profile, RoutingRuleSet? customRules = null,
        EngineConnectionMode connectionMode = EngineConnectionMode.SystemProxy)
    {
        if (_active is not null && _active.IsActive)
            throw new InvalidOperationException("已有连接正在运行或正在停止。");
        if (EngineCompatibility.RequiresWinDivert(profile))
        {
            var winDivert = WinDivertServiceHealth.Check();
            if (!winDivert.IsUsable) throw new InvalidOperationException(winDivert.Message);
        }
        IEngineSession next = EngineCompatibility.RequiresElevation(connectionMode, profile) ? _elevated : _direct;
        _starting = true;
        _stopRequestedDuringStart = false;
        _startingMode = connectionMode;
        _startingAt = DateTimeOffset.UtcNow;
        try
        {
            await next.StartAsync(profile, customRules, connectionMode);
            if (_stopRequestedDuringStart)
            {
                await next.StopAsync();
                return;
            }
            _active = next;
        }
        finally { _starting = false; }
    }

    public async Task StopAsync()
    {
        if (_starting)
        {
            _stopRequestedDuringStart = true;
            return;
        }
        if (_active is null) return;
        await _active.StopAsync();
        _active = null;
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(); } catch { }
        try { await _elevated.DisposeAsync(); } catch { }
        try { await _direct.DisposeAsync(); } catch { }
    }
}
