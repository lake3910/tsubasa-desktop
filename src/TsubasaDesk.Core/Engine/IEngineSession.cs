using TsubasaDesk.Core.Models;
using TsubasaDesk.Core.Routing;

namespace TsubasaDesk.Core.Engine;

/// <summary>
/// A connection session, whether supervised in this process or by the elevated
/// engine host. The UI uses only this contract, so TUN/Fake-TCP keep the same
/// telemetry, reconnect and shutdown behavior as the ordinary local session.
/// </summary>
public interface IEngineSession : IAsyncDisposable
{
    string BinaryPath { get; }
    bool IsActive { get; }
    bool IsRunning { get; }
    SmartProxyStats? RoutingStats { get; }
    IReadOnlyDictionary<string, int> RuleHitCounts { get; }
    EngineSnapshot Snapshot();

    Task StartAsync(TunnelProfile profile, RoutingRuleSet? customRules = null,
        EngineConnectionMode connectionMode = EngineConnectionMode.SystemProxy);

    Task StopAsync();
}
