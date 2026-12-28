using System.Text.Json;
using System.Text.Json.Serialization;
using TsubasaDesk.Core.Models;
using TsubasaDesk.Core.Routing;

namespace TsubasaDesk.Core.Engine;

internal sealed class EngineHostMessage
{
    public string Type { get; set; } = "";
    public long Id { get; set; }
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Nonce { get; set; }
    public TunnelProfile? Profile { get; set; }
    public string? RulesText { get; set; }
    public EngineConnectionMode ConnectionMode { get; set; }
    public string? CoreBinaryPath { get; set; }
    public string? DataDirectory { get; set; }
    public EngineSnapshot? Snapshot { get; set; }
    public SmartProxyStats? RoutingStats { get; set; }
    public Dictionary<string, int>? RuleHits { get; set; }
}

internal static class EngineHostProtocol
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static string Serialize(EngineHostMessage message) =>
        JsonSerializer.Serialize(message, JsonOptions);

    public static EngineHostMessage? Deserialize(string line) =>
        JsonSerializer.Deserialize<EngineHostMessage>(line, JsonOptions);
}
