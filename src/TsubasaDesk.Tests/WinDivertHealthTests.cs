using TsubasaDesk.Core.Engine;
using TsubasaDesk.Core.Models;

namespace TsubasaDesk.Tests;

public sealed class WinDivertHealthTests
{
    [Fact]
    public void Absent_service_is_usable_because_WinDivert_registers_it_on_demand()
    {
        var check = WinDivertServiceHealth.Evaluate(null);

        Assert.Equal(WinDivertServiceState.Absent, check.State);
        Assert.True(check.IsUsable);
    }

    [Fact]
    public void Service_pointing_at_a_missing_driver_is_broken_and_explains_the_fix()
    {
        const string stale = @"\??\D:\OldAccelerator\client\WinDivert64.sys";

        var check = WinDivertServiceHealth.Evaluate(stale, _ => false);

        Assert.Equal(WinDivertServiceState.Broken, check.State);
        Assert.False(check.IsUsable);
        Assert.Contains("D:\\OldAccelerator\\client\\WinDivert64.sys", check.ImagePath);
        Assert.Contains("sc.exe delete WinDivert", check.Message);
    }

    [Fact]
    public void Existing_systemroot_and_quoted_driver_paths_are_healthy()
    {
        var systemRoot = WinDivertServiceHealth.Evaluate(@"\SystemRoot\System32\drivers\WinDivert64.sys", _ => true);
        var quoted = WinDivertServiceHealth.Evaluate(@"""C:\Program Files\Example\WinDivert64.sys""", _ => true);

        Assert.Equal(WinDivertServiceState.Healthy, systemRoot.State);
        Assert.Contains("System32", systemRoot.ImagePath);
        Assert.Equal(WinDivertServiceState.Healthy, quoted.State);
        Assert.Equal(@"C:\Program Files\Example\WinDivert64.sys", quoted.ImagePath);
    }

    [Fact]
    public void A_service_value_without_an_absolute_driver_path_is_broken()
    {
        var check = WinDivertServiceHealth.Evaluate("WinDivert64.sys", _ => true);

        Assert.Equal(WinDivertServiceState.Broken, check.State);
        Assert.False(check.IsUsable);
    }

    [Theory]
    [InlineData("faketcp", true)]
    [InlineData("faketcp-auto", true)]
    [InlineData("udp", false)]
    [InlineData("tcp", false)]
    public void Only_fake_tcp_transports_require_windivert(string transport, bool expected)
    {
        var profile = new TunnelProfile { Transport = transport };

        Assert.Equal(expected, EngineCompatibility.RequiresWinDivert(profile));
    }
}
