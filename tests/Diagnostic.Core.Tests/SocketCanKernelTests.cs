using System.ComponentModel;
using System.Diagnostics;
using Adapters.Mock;
using Adapters.Vci;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>
/// Real Linux kernel I/O on the virtual CAN interface vcan0. Without vcan0 the tests are skipped. On GitHub Actions the
/// tests try to create vcan0 with sudo (the hosted kernel may not ship the module). With REQUIRE_VCAN=1 a missing
/// vcan0 is a failure.
/// </summary>
[Trait("Category", "SocketCan")]
public class SocketCanKernelTests
{
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(300);
    private static readonly Lazy<bool> Available = new(EnsureVcan);

    private static byte[]? Engine(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x03] => [0x43, 0x01, 0x01, 0x33],
        [0x07] => [0x47, 0x00],
        _ => null,
    };

    private static bool Exists() => new SocketCanProvider().Enumerate().Any(s => s.Id == "socketcan:vcan0");

    private static bool EnsureVcan()
    {
        if (Exists())
        {
            return true;
        }

        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            return false;
        }

        return Run("modprobe vcan") && Run("ip link add dev vcan0 type vcan") && Run("ip link set up vcan0") && Exists();
    }

    private static bool Run(string command)
    {
        try
        {
            var info = new ProcessStartInfo("sudo", $"-n {command}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(info);
            return process is not null && process.WaitForExit(15_000) && process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static void RequireVcan()
    {
        if (Environment.GetEnvironmentVariable("REQUIRE_VCAN") == "1")
        {
            Assert.True(Available.Value, "vcan0 is required but missing.");
        }

        Assert.SkipUnless(Available.Value, "vcan0 is not available on this machine.");
    }

    [Fact]
    public async Task Frames_cross_the_kernel_between_two_sockets()
    {
        RequireVcan();
        await using var sender = new SocketCanChannel("vcan0");
        await using var receiver = new SocketCanChannel("vcan0");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await sender.SendAsync(new CanFrame(0x123, false, [1, 2, 3]), timeout.Token);
        var standard = await receiver.ReceiveAsync(timeout.Token);
        await sender.SendAsync(new CanFrame(0x18DAF110, true, [9]), timeout.Token);
        var extended = await receiver.ReceiveAsync(timeout.Token);

        Assert.Equal(0x123u, standard.Id);
        Assert.False(standard.IsExtended);
        Assert.Equal(new byte[] { 1, 2, 3 }, standard.Data);
        Assert.Equal(0x18DAF110u, extended.Id);
        Assert.True(extended.IsExtended);
    }

    [Fact]
    public async Task A_cancelled_receive_ends_and_does_not_take_a_later_frame()
    {
        RequireVcan();
        await using var sender = new SocketCanChannel("vcan0");
        await using var receiver = new SocketCanChannel("vcan0");
        using var shortWait = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receiver.ReceiveAsync(shortWait.Token));
        await sender.SendAsync(new CanFrame(0x321, false, [7]), CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var frame = await receiver.ReceiveAsync(timeout.Token);

        Assert.Equal(0x321u, frame.Id);
    }

    [Fact]
    public async Task The_diagnostic_stack_scans_a_simulated_ecu_over_the_kernel_bus()
    {
        RequireVcan();
        await using var ecuSocket = new SocketCanChannel("vcan0");
        var ecu = new SimulatedCanEcu(0x7E0, 0x7E8, Engine);
        using var stop = new CancellationTokenSource();
        var toEcu = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await ecu.SendAsync(await ecuSocket.ReceiveAsync(stop.Token), stop.Token);
            }
        });
        var fromEcu = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await ecuSocket.SendAsync(await ecu.ReceiveAsync(stop.Token), stop.Token);
            }
        });

        try
        {
            await using var manager = new VciConnectionManager(
                new AutoCanVciAdapter([new SocketCanProvider()], Window),
                new DiagnosticOptions { EcuDiscoveryWindow = Window });
            var service = new DiagnosticService(manager);

            var session = await service.StartSessionAsync("socketcan:vcan0", null, CancellationToken.None);
            Assert.NotNull(session.Data);
            var scan = await service.FullScanAsync(session.Data.SessionId, CancellationToken.None);

            Assert.Equal(OperationStatus.Success, scan.Status);
            Assert.NotNull(scan.Data);
            var found = Assert.Single(scan.Data);
            Assert.Equal("can:7E8", found.EcuId);
            Assert.Equal("P0133", Assert.Single(found.Dtcs).Code);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(toEcu, fromEcu).WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
        }
    }
}
