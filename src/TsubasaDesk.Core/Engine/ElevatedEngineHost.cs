using System.IO.Pipes;
using System.Text;
using TsubasaDesk.Core.Diagnostics;
using TsubasaDesk.Core.Models;
using TsubasaDesk.Core.Networking;
using TsubasaDesk.Core.Routing;

namespace TsubasaDesk.Core.Engine;

/// <summary>
/// Headless side of the elevated engine host. The medium-integrity UI connects
/// to this process's named-pipe client and sends only validated profile data;
/// this side rebuilds the TOML itself and never accepts a raw config or path
/// outside the application's engine directory.
/// </summary>
public static class ElevatedEngineHost
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 2 || !IsSafePipeName(args[0]) || args[1].Length is < 16 or > 256)
            return 2;
        var pipeName = args[0];
        var nonce = args[1];
        try
        {
            using var killOnClose = KillOnCloseJob.TryCreateForCurrentProcess();
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(15000);
            using var reader = new StreamReader(pipe, Utf8, detectEncodingFromByteOrderMarks: false,
                bufferSize: 8192, leaveOpen: true);
            using var writer = new StreamWriter(pipe, Utf8, 8192, leaveOpen: true) { AutoFlush = true };
            var writeGate = new SemaphoreSlim(1, 1);

            async Task SendAsync(EngineHostMessage message)
            {
                await writeGate.WaitAsync();
                try { await writer.WriteLineAsync(EngineHostProtocol.Serialize(message)); }
                finally { writeGate.Release(); }
            }

            var hello = await reader.ReadLineAsync()?.WaitAsync(TimeSpan.FromSeconds(10))!;
            if (hello is null) return 3;
            var helloMessage = EngineHostProtocol.Deserialize(hello);
            if (helloMessage is not { Type: "hello" }
                || !string.Equals(helloMessage.Nonce, nonce, StringComparison.Ordinal))
                return 4;
            await SendAsync(new EngineHostMessage { Type = "hello", Ok = true });

            var elevationConfirmed = WindowsElevation.IsProcessElevated();
            YamabikoEngine? engine = null;
            AppLog? log = null;
            CancellationTokenSource? pumpStop = null;
            Task? pump = null;
            try
            {
                while (true)
                {
                    var line = await reader.ReadLineAsync();
                    if (line is null) break;
                    EngineHostMessage? message;
                    try { message = EngineHostProtocol.Deserialize(line); }
                    catch (Exception) { continue; }
                    if (message is null) continue;

                    if (message.Type == "shutdown")
                    {
                        await SendAsync(new EngineHostMessage { Type = "reply", Id = message.Id, Ok = true });
                        break;
                    }
                    if (message.Type == "stop")
                    {
                        var stopped = false;
                        string? error = null;
                        try
                        {
                            if (engine is not null) await engine.StopAsync();
                            stopped = true;
                        }
                        catch (Exception ex) { error = ex.Message; }
                        await SendAsync(new EngineHostMessage
                        {
                            Type = "reply", Id = message.Id, Ok = stopped, Error = error,
                            Snapshot = engine?.Snapshot()
                        });
                        continue;
                    }
                    if (message.Type != "start")
                    {
                        await SendAsync(new EngineHostMessage { Type = "reply", Id = message.Id, Ok = false, Error = "不支持的引擎宿主命令。" });
                        continue;
                    }

                    string? problem = null;
                    if (!elevationConfirmed) problem = "管理员引擎宿主没有获得管理员权限，已拒绝启动。";
                    else if (message.Profile is not { } profile) problem = "缺少节点配置。";
                    else if (message.ConnectionMode == EngineConnectionMode.Tun && profile.EffectiveRoutingMode == ProfileRoutingMode.Direct)
                        problem = "TUN 全流量不支持「全部直连」节点模式。";
                    else if (!IsAllowedEngineBinary(message.CoreBinaryPath))
                        problem = "核心路径不在本应用允许的目录内。";
                    else if (!IsSafeDataDirectory(message.DataDirectory))
                        problem = "数据目录无效。";
                    else
                    {
                        var validation = LinkCodec.Validate(profile);
                        if (validation.Count > 0) problem = validation[0];
                    }

                    if (problem is not null)
                    {
                        await SendAsync(new EngineHostMessage { Type = "reply", Id = message.Id, Ok = false, Error = problem });
                        continue;
                    }

                    try
                    {
                        pumpStop?.Cancel();
                        if (pump is not null) { try { await pump; } catch { } }
                        if (engine is null)
                        {
                            log ??= new AppLog(Path.Combine(message.DataDirectory!, "logs"));
                            engine = new YamabikoEngine(message.CoreBinaryPath!, Path.Combine(message.DataDirectory!, "runtime"), log);
                        }
                        var parsedRules = RoutingRuleSet.Parse(message.RulesText);
                        await engine.StartAsync(message.Profile!, parsedRules.Rules, message.ConnectionMode);
                        pumpStop = new CancellationTokenSource();
                        pump = PumpStateAsync(engine, SendAsync, pumpStop.Token);
                        await SendAsync(Reply(message.Id, engine));
                    }
                    catch (Exception ex)
                    {
                        await SendAsync(new EngineHostMessage
                        {
                            Type = "reply", Id = message.Id, Ok = false,
                            Error = ex.Message is { Length: > 0 } ? $"管理员核心启动失败：{ex.Message}" : "管理员核心启动失败。"
                        });
                    }
                }
            }
            finally
            {
                pumpStop?.Cancel();
                if (pump is not null) { try { await pump; } catch { } }
                if (engine is not null) { try { await engine.DisposeAsync(); } catch { } }
                pumpStop?.Dispose();
            }
            return 0;
        }
        catch
        {
            return 5;
        }
    }

    private static EngineHostMessage Reply(long id, YamabikoEngine engine) => new()
    {
        Type = "reply", Id = id, Ok = true, Snapshot = engine.Snapshot(),
        RoutingStats = engine.RoutingStats,
        RuleHits = engine.RuleHitCounts.ToDictionary(pair => pair.Key, pair => pair.Value)
    };

    private static async Task PumpStateAsync(YamabikoEngine engine, Func<EngineHostMessage, Task> send, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await send(new EngineHostMessage
                {
                    Type = "state", Snapshot = engine.Snapshot(), RoutingStats = engine.RoutingStats,
                    RuleHits = engine.RuleHitCounts.ToDictionary(pair => pair.Key, pair => pair.Value)
                });
            }
            catch { return; }
            try { await Task.Delay(180, token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static bool IsAllowedEngineBinary(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var app = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            var engineRoot = Path.Combine(app, "engine") + Path.DirectorySeparatorChar;
            return full.StartsWith(engineRoot, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(full).Equals("yamabiko.exe", StringComparison.OrdinalIgnoreCase)
                && File.Exists(full);
        }
        catch { return false; }
    }

    private static bool IsSafeDataDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try { return Path.IsPathFullyQualified(path); }
        catch { return false; }
    }

    private static bool IsSafePipeName(string value) =>
        value.Length is >= 8 and <= 160
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
