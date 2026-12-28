namespace TsubasaDesk.Core.Engine;

/// <summary>How Tsubasa Desk hands traffic to Yamabiko for this connection.</summary>
public enum EngineConnectionMode
{
    /// <summary>The existing unprivileged local SOCKS/HTTP front end and optional system proxy.</summary>
    SystemProxy,
    /// <summary>The official core's Wintun adapter mode; all traffic is routed by the core.</summary>
    Tun
}
