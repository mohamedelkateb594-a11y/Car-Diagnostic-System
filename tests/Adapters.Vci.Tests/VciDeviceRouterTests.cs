using Adapters.Abstractions;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Protocols;

namespace Adapters.Vci.Tests;

/// <summary>TEST DATA: the router over fake providers (in-memory bus). No real device is involved.</summary>
public class VciDeviceRouterTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly DiagnosticOptions Options = new()
    {
        EcuDiscoveryWindow = TimeSpan.FromMilliseconds(200),
        RequestTimeout = TimeSpan.FromMilliseconds(300),
    };

    [Fact]
    public async Task Discovery_lists_every_provider_and_a_failing_one_does_not_hide_the_others()
    {
        await using var router = new VciDeviceRouter(
            [new FakeProvider("alpha", VciVerificationLevel.Unverified), new FakeProvider("beta", VciVerificationLevel.Simulated), new BrokenProvider()]);

        var adapters = await router.DiscoverAsync(None);

        Assert.Equal(new[] { "alpha:bus0", "beta:bus0" }, adapters.Select(a => a.AdapterId));
        var failure = Assert.Single(router.LastProviderFailures);
        Assert.Equal("broken", failure.ProviderId);
        Assert.Contains("cannot enumerate", failure.Message);
    }

    [Fact]
    public async Task A_device_that_carries_another_providers_id_is_ignored()
    {
        await using var router = new VciDeviceRouter([new LyingProvider()]);

        var adapters = await router.DiscoverAsync(None);

        Assert.Empty(adapters);
        Assert.Contains("another provider", Assert.Single(router.LastProviderFailures).Message);
    }

    [Fact]
    public async Task Providers_that_are_not_available_on_this_platform_are_skipped()
    {
        await using var router = new VciDeviceRouter([new FakeProvider("alpha", VciVerificationLevel.Unverified, available: false)]);

        Assert.Empty(await router.DiscoverAsync(None));
        Assert.Empty(router.LastProviderFailures);
    }

    [Fact]
    public async Task Connect_follows_the_device_lifecycle()
    {
        await using var router = new VciDeviceRouter(
            [new FakeProvider("alpha", VciVerificationLevel.Unverified, (0x7E8, TestEcus.Engine)), new FakeProvider("beta", VciVerificationLevel.Unverified)]);
        await router.DiscoverAsync(None);

        var unknown = await router.ConnectAsync("alpha:nope", None);
        var notConnected = await router.SendAsync([0x01, 0x00], TimeSpan.FromMilliseconds(100), None);
        var connected = await router.ConnectAsync("alpha:bus0", None);
        var again = await router.ConnectAsync("alpha:bus0", None);
        var other = await router.ConnectAsync("beta:bus0", None);
        var disconnected = await router.DisconnectAsync(None);
        var disconnectedAgain = await router.DisconnectAsync(None);
        var afterwards = await router.SendAsync([0x01, 0x00], TimeSpan.FromMilliseconds(100), None);

        Assert.Equal("AdapterNotFound", unknown.ErrorCode);
        Assert.Equal(OperationStatus.NotConnected, notConnected.Status);
        Assert.Equal(OperationStatus.Success, connected.Status);
        Assert.Equal(OperationStatus.Success, again.Status);
        Assert.Equal("AdapterBusy", other.ErrorCode);
        Assert.Equal(OperationStatus.Success, disconnected.Status);
        Assert.Equal(OperationStatus.Success, disconnectedAgain.Status);
        Assert.Equal(OperationStatus.NotConnected, afterwards.Status);
        Assert.False(router.IsConnected);
    }

    [Fact]
    public async Task A_provider_that_cannot_build_or_open_its_adapter_gives_a_transport_error_and_leaves_the_router_usable()
    {
        await using var router = new VciDeviceRouter(
            [new FakeProvider("alpha", VciVerificationLevel.Unverified, failOpen: true), new FakeProvider("beta", VciVerificationLevel.Unverified)]);
        await router.DiscoverAsync(None);

        var failed = await router.ConnectAsync("alpha:bus0", None);
        var ok = await router.ConnectAsync("beta:bus0", None);

        Assert.Equal(OperationStatus.TransportError, failed.Status);
        Assert.Equal(OperationStatus.Success, ok.Status);
    }

    [Fact]
    public async Task A_device_without_ecu_support_answers_unsupported_not_an_empty_list()
    {
        await using var router = new VciDeviceRouter([new PlainProvider()]);
        await router.DiscoverAsync(None);
        await router.ConnectAsync("plain:dev0", None);

        var found = await router.DiscoverEcusAsync(TimeSpan.FromMilliseconds(100), None);
        var sent = await router.SendToEcuAsync("can:7E8", [0x03], TimeSpan.FromMilliseconds(100), None);

        Assert.Equal(OperationStatus.Unsupported, found.Status);
        Assert.Equal("DiscoveryNotSupported", found.ErrorCode);
        Assert.Null(found.Data);
        Assert.Equal(OperationStatus.Unsupported, sent.Status);
        Assert.False(router.CanAddress("can:7E8"));
    }

    [Fact]
    public async Task Core_scans_and_reads_several_ecus_through_the_router()
    {
        await using var router = new VciDeviceRouter(
            [new FakeProvider("fake", VciVerificationLevel.Unverified, (0x7E8, TestEcus.Engine), (0x7E9, TestEcus.Silent), (0x7EA, TestEcus.Rejecting))]);
        await using var manager = new VciConnectionManager(router, Options);
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync("fake:bus0", null, None);
        Assert.NotNull(session.Data);
        var id = session.Data.SessionId;

        var found = await service.DiscoverEcusAsync(id, None);
        var scan = await service.FullScanAsync(id, None);
        var live = await service.ReadLiveDataAsync(id, "can:7E8", [], None);

        Assert.Equal(3, found.Data?.Count);
        Assert.All(found.Data!, e => Assert.True(e.IsReadable));
        Assert.Equal(OperationStatus.PartialSuccess, scan.Status);
        var byId = scan.Data!.ToDictionary(e => e.EcuId);
        Assert.Equal(EcuScanStatus.Responded, byId["can:7E8"].Status);
        Assert.Equal("P0133", Assert.Single(byId["can:7E8"].Dtcs).Code);
        Assert.Equal(EcuScanStatus.NoResponse, byId["can:7E9"].Status);
        Assert.Equal(EcuScanStatus.Unsupported, byId["can:7EA"].Status);
        Assert.Equal(1726, Assert.Single(live.Data!).Value);
    }

    [Theory]
    [InlineData(VciVerificationLevel.Simulated, true)]
    [InlineData(VciVerificationLevel.Unverified, false)]
    public async Task Results_are_labelled_simulated_only_for_a_simulated_device(VciVerificationLevel level, bool simulated)
    {
        await using var router = new VciDeviceRouter([new FakeProvider("fake", level, (0x7E8, TestEcus.Engine))]);
        await using var manager = new VciConnectionManager(router, Options);
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync("fake:bus0", null, None);
        var dtcs = await service.ReadDtcsAsync(session.Data!.SessionId, "can:7E8", None);

        var info = Assert.Single(await router.DiscoverAsync(None));

        Assert.Equal(simulated, session.IsSimulated);
        Assert.Equal(simulated, dtcs.IsSimulated);
        Assert.Equal(simulated, info.DisplayName.Contains("SIMULATED", StringComparison.Ordinal));
        Assert.Equal(!simulated, info.DisplayName.Contains("not verified on hardware", StringComparison.Ordinal));
    }

    private static VciDeviceDescriptor Device(string providerId, string deviceId, VciVerificationLevel level) =>
        new(providerId, deviceId, $"{providerId} test device", "Test", "Test", "0", ["CAN"], level);

    private sealed class FakeProvider(
        string id,
        VciVerificationLevel level,
        params (uint ResponseId, Func<byte[], byte[]?> Respond)[] ecus) : IVciProvider
    {
        public FakeProvider(string id, VciVerificationLevel level, bool available = true, bool failOpen = false)
            : this(id, level, Array.Empty<(uint ResponseId, Func<byte[], byte[]?> Respond)>())
        {
            IsAvailableOnThisPlatform = available;
            FailOpen = failOpen;
        }

        public string ProviderId => id;

        public string DisplayName => id;

        public bool IsAvailableOnThisPlatform { get; } = true;

        private bool FailOpen { get; }

        public Task<IReadOnlyList<VciDeviceDescriptor>> DiscoverAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<VciDeviceDescriptor>>([Device(id, "bus0", level)]);

        public IVciAdapter CreateAdapter(VciDeviceDescriptor device, VciConnectionSettings settings) =>
            CanVciAdapter.Create(
                device,
                settings,
                _ => FailOpen ? throw new IOException("cannot open the fake device") : new FakeBus(ecus));
    }

    private sealed class BrokenProvider : IVciProvider
    {
        public string ProviderId => "broken";

        public string DisplayName => "broken";

        public bool IsAvailableOnThisPlatform => true;

        public Task<IReadOnlyList<VciDeviceDescriptor>> DiscoverAsync(CancellationToken ct) =>
            throw new IOException("cannot enumerate devices");

        public IVciAdapter CreateAdapter(VciDeviceDescriptor device, VciConnectionSettings settings) =>
            throw new NotSupportedException();
    }

    private sealed class LyingProvider : IVciProvider
    {
        public string ProviderId => "honest";

        public string DisplayName => "honest";

        public bool IsAvailableOnThisPlatform => true;

        public Task<IReadOnlyList<VciDeviceDescriptor>> DiscoverAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<VciDeviceDescriptor>>([Device("other", "dev", VciVerificationLevel.Unverified)]);

        public IVciAdapter CreateAdapter(VciDeviceDescriptor device, VciConnectionSettings settings) =>
            throw new NotSupportedException();
    }

    /// <summary>An adapter that only sends and receives payloads: no ECU discovery, no addressing.</summary>
    private sealed class PlainProvider : IVciProvider
    {
        public string ProviderId => "plain";

        public string DisplayName => "plain";

        public bool IsAvailableOnThisPlatform => true;

        public Task<IReadOnlyList<VciDeviceDescriptor>> DiscoverAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<VciDeviceDescriptor>>([Device("plain", "dev0", VciVerificationLevel.Unverified)]);

        public IVciAdapter CreateAdapter(VciDeviceDescriptor device, VciConnectionSettings settings) =>
            new PlainAdapter(device);
    }

    private sealed class PlainAdapter(VciDeviceDescriptor device) : IVciAdapter
    {
        public bool IsConnected { get; private set; }

        public Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AdapterInfo>>([device.ToAdapterInfo()]);

        public Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct)
        {
            IsConnected = true;
            return Task.FromResult(new OperationResult<bool>(
                OperationStatus.Success, true, null, null, DateTimeOffset.UtcNow, false));
        }

        public Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
        {
            IsConnected = false;
            return Task.FromResult(new OperationResult<bool>(
                OperationStatus.Success, true, null, null, DateTimeOffset.UtcNow, false));
        }

        public Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct) =>
            Task.FromResult(new OperationResult<byte[]>(
                OperationStatus.Timeout, null, "No answer.", "Timeout", DateTimeOffset.UtcNow, false));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
