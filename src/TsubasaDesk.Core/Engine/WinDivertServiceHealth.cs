using Microsoft.Win32;

namespace TsubasaDesk.Core.Engine;

public enum WinDivertServiceState
{
    Absent,
    Healthy,
    Broken,
    Unreadable
}

public sealed record WinDivertServiceCheck(WinDivertServiceState State, string? ImagePath, string Message)
{
    public bool IsUsable => State is WinDivertServiceState.Absent or WinDivertServiceState.Healthy;
}

/// <summary>
/// WinDivert keeps a "WinDivert" kernel-driver service. A registration left by
/// another installation can point at a removed driver file; starting it then
/// fails before Yamabiko can handshake. This read-only check is used before
/// launching a Fake-TCP connection so that case becomes an immediate, clear
/// error instead of an endless "handshaking" state.
/// </summary>
public static class WinDivertServiceHealth
{
    public const string ServiceRegistryPath = @"SYSTEM\CurrentControlSet\Services\WinDivert";

    public static WinDivertServiceCheck Check(Func<string, bool>? fileExists = null)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServiceRegistryPath, writable: false);
            if (key is null) return Evaluate(null, fileExists);
            return Evaluate(key.GetValue("ImagePath") as string, fileExists);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return new WinDivertServiceCheck(WinDivertServiceState.Unreadable, null,
                "无法读取 WinDivert 驱动服务状态，未启动 Fake-TCP，也没有修改系统设置：" + ex.Message);
        }
    }

    public static WinDivertServiceCheck Evaluate(string? rawImagePath, Func<string, bool>? fileExists = null)
    {
        if (string.IsNullOrWhiteSpace(rawImagePath))
            return new WinDivertServiceCheck(WinDivertServiceState.Absent, null, "");
        var normalized = NormalizeImagePath(rawImagePath);
        if (normalized.Length == 0)
            return new WinDivertServiceCheck(WinDivertServiceState.Broken, rawImagePath,
                "旧的 WinDivert 驱动服务没有有效的 ImagePath，无法启动 Fake-TCP。请以管理员身份删除过期的 WinDivert 服务注册后重试。");
        Func<string, bool> exists = fileExists ?? File.Exists;
        if (exists(normalized))
            return new WinDivertServiceCheck(WinDivertServiceState.Healthy, normalized, "");
        return new WinDivertServiceCheck(WinDivertServiceState.Broken, normalized,
            $"检测到旧的 WinDivert 驱动服务指向不存在的文件：{normalized}。请以管理员身份在终端运行 `sc.exe delete WinDivert` 后重试；本次未启动 Fake-TCP，也没有修改系统设置。");
    }

    internal static string NormalizeImagePath(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0) return "";
        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            if (end <= 1) return "";
            text = text[1..end];
        }
        if (text.StartsWith(@"\??\", StringComparison.Ordinal)) text = text[4..];
        else if (text.StartsWith(@"\\?\", StringComparison.Ordinal)) text = text[4..];
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (text.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            text = Path.Combine(windows, text[@"\SystemRoot\".Length..]);
        else if (text.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase))
            text = Path.Combine(windows, text);
        text = Environment.ExpandEnvironmentVariables(text);
        try { return Path.IsPathFullyQualified(text) ? Path.GetFullPath(text) : ""; }
        catch { return ""; }
    }
}
