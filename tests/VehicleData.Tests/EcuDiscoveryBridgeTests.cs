using Contracts;
using VehicleData;
using VehicleData.Diagnostics;

namespace VehicleData.Tests;

public sealed class EcuDiscoveryBridgeTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid Session = Guid.NewGuid();

    private static DiscoveredEcu Ecu(string request, string response) =>
        new("can:" + response, "SIMULATED test ECU", request, response, false);

    private static FakeDiagnosticService Answering(params DiscoveredEcu[] ecus) => new()
    {
        OnDiscover = () => Task.FromResult(FakeDiagnosticService.Ok<IReadOnlyList<DiscoveredEcu>>(ecus, simulated: true)),
    };

    private static EcuSearchHit SeedEcu(string nameFragment) =>
        Assert.Single(TestDefinitions.Seed().SearchEcus(nameFragment, null, null, null, null));

    [Fact]
    public async Task An_ecu_with_the_same_addresses_as_a_definition_gets_that_definition()
    {
        var engine = SeedEcu("engine");
        var fake = Answering(Ecu(engine.RequestCanId!, engine.ResponseCanId!));

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, TestDefinitions.Seed(), null, Ct);

        Assert.Equal(OperationStatus.Success, report.Status);
        Assert.True(report.IsSimulated);
        Assert.True(report.DefinitionsLoaded);
        var found = Assert.Single(report.Ecus);
        Assert.Equal(EcuMatchKind.RequestAndResponse, found.Match);
        Assert.Equal(engine.EcuDefinitionId, found.Definition!.EcuDefinitionId);
    }

    [Fact]
    public async Task The_functional_request_address_is_matched_by_the_response_address_never_to_the_broadcast_definition()
    {
        var engine = SeedEcu("engine");
        var fake = Answering(Ecu("7DF", engine.ResponseCanId!));

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, TestDefinitions.Seed(), null, Ct);

        var found = Assert.Single(report.Ecus);
        Assert.Equal(EcuMatchKind.ResponseOnly, found.Match);
        Assert.Equal("Engine ECU (OBD-II)", found.Definition!.Name);
    }

    [Fact]
    public async Task Addresses_are_compared_without_regard_to_case_prefix_or_leading_zeros()
    {
        var engine = SeedEcu("engine");
        var fake = Answering(Ecu("0x0" + engine.RequestCanId!.ToLowerInvariant(), "00" + engine.ResponseCanId!.ToLowerInvariant()));

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, TestDefinitions.Seed(), null, Ct);

        Assert.Equal(EcuMatchKind.RequestAndResponse, Assert.Single(report.Ecus).Match);
    }

    [Fact]
    public async Task An_unknown_address_gets_no_definition_and_nothing_is_guessed()
    {
        var fake = Answering(Ecu("700", "708"), Ecu("", ""));

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, TestDefinitions.Seed(), null, Ct);

        Assert.Equal(2, report.Ecus.Count);
        Assert.All(report.Ecus, e =>
        {
            Assert.Equal(EcuMatchKind.None, e.Match);
            Assert.Null(e.Definition);
        });
    }

    [Fact]
    public async Task The_defined_ecus_that_did_not_answer_are_listed_and_the_broadcast_is_not_one_of_them()
    {
        var engine = SeedEcu("engine");
        var fake = Answering(Ecu(engine.RequestCanId!, engine.ResponseCanId!));

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, TestDefinitions.Seed(), null, Ct);

        Assert.Contains(report.DefinedButNotAnswered, h => h.Name == "Transmission ECU (OBD-II)");
        Assert.DoesNotContain(report.DefinedButNotAnswered, h => h.Name == "Engine ECU (OBD-II)");
        Assert.DoesNotContain(report.DefinedButNotAnswered, h => h.Name.Contains("broadcast", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Without_definition_data_every_ecu_is_listed_unmatched_and_the_report_says_so()
    {
        var fake = Answering(Ecu("7E0", "7E8"));

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, null, null, Ct);

        Assert.False(report.DefinitionsLoaded);
        Assert.Equal(EcuMatchKind.None, Assert.Single(report.Ecus).Match);
        Assert.Empty(report.DefinedButNotAnswered);
    }

    [Fact]
    public async Task A_vehicle_specific_ecu_is_matched_only_after_the_vehicle_is_chosen()
    {
        // Invented test vehicle: generic ECU 7E0/7E8 plus a Body ECU 7A0/7A8 defined for TestMake Alpha.
        var set = TestDefinitions.Load();
        var fake = Answering(Ecu("7E0", "7E8"), Ecu("7A0", "7A8"));

        var without = await EcuDiscovery.DiscoverAsync(fake, Session, set, null, Ct);
        var with = await EcuDiscovery.DiscoverAsync(fake, Session, set, new VehicleSelection("TestMake", "Alpha", 2018, null), Ct);

        Assert.Equal(EcuMatchKind.None, without.Ecus[1].Match);
        Assert.Equal(EcuMatchKind.RequestAndResponse, with.Ecus[1].Match);
        Assert.Equal("Body ECU", with.Ecus[1].Definition!.Name);
        Assert.Equal("v:1", with.Ecus[1].Definition!.VehicleDefinitionId);
    }

    [Fact]
    public async Task A_defined_vehicle_ecu_that_stays_silent_is_reported_as_not_answered()
    {
        var set = TestDefinitions.Load();
        var fake = Answering(Ecu("7E0", "7E8"));

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, set, new VehicleSelection("TestMake", null, null, null), Ct);

        var silent = Assert.Single(report.DefinedButNotAnswered);
        Assert.Equal("Body ECU", silent.Name);
    }

    [Fact]
    public void A_selection_is_built_from_a_found_vehicle_variant()
    {
        var variant = new VehicleVariantInfo("v:1", "TestMake", "Alpha", 2016, 2020, "T15", null, 1.0, MatchBasis.MakeModel, "s", VerificationLevel.SampleUnverified);

        var selection = VehicleSelection.From(variant);

        Assert.Equal(new VehicleSelection("TestMake", "Alpha", 2016, "T15"), selection);
        Assert.False(selection.IsEmpty);
        Assert.True(new VehicleSelection(null, " ", null, null).IsEmpty);
    }

    // ---- the service cannot or does not answer ----

    [Fact]
    public async Task A_service_that_does_not_discover_is_reported_not_treated_as_a_failure_of_the_scan()
    {
        var report = await EcuDiscovery.DiscoverAsync(new FakeDiagnosticService(), Session, TestDefinitions.Seed(), null, Ct);

        Assert.Equal(OperationStatus.Unsupported, report.Status);
        Assert.Equal("NotImplemented", report.ErrorCode);
        Assert.Empty(report.Ecus);
    }

    [Theory]
    [InlineData(OperationStatus.NotConnected)]
    [InlineData(OperationStatus.Timeout)]
    [InlineData(OperationStatus.TransportError)]
    public async Task A_failure_status_is_passed_through_with_its_code(OperationStatus status)
    {
        var fake = new FakeDiagnosticService
        {
            OnDiscover = () => Task.FromResult(FakeDiagnosticService.Err<IReadOnlyList<DiscoveredEcu>>(status, "X_CODE", "details")),
        };

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, TestDefinitions.Seed(), null, Ct);

        Assert.Equal(status, report.Status);
        Assert.Equal("X_CODE", report.ErrorCode);
        Assert.Equal("details", report.Message);
        Assert.Empty(report.Ecus);
    }

    [Fact]
    public async Task A_partial_answer_keeps_the_ecus_that_did_answer()
    {
        var fake = new FakeDiagnosticService
        {
            OnDiscover = () => Task.FromResult(new OperationResult<IReadOnlyList<DiscoveredEcu>>(
                OperationStatus.PartialSuccess, new[] { Ecu("7E0", "7E8") }, "one bus error", "PARTIAL", DateTimeOffset.UtcNow, false)),
        };

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, null, null, Ct);

        Assert.Equal(OperationStatus.PartialSuccess, report.Status);
        Assert.Single(report.Ecus);
        Assert.Equal("PARTIAL", report.ErrorCode);
    }

    [Fact]
    public async Task An_exception_from_the_service_becomes_a_failed_report()
    {
        var fake = new FakeDiagnosticService { OnDiscover = () => throw new InvalidOperationException("adapter unplugged") };

        var report = await EcuDiscovery.DiscoverAsync(fake, Session, TestDefinitions.Seed(), null, Ct);

        Assert.Equal(OperationStatus.Failed, report.Status);
        Assert.Equal("DISCOVERY_FAILED", report.ErrorCode);
        Assert.Equal("adapter unplugged", report.Message);
    }

    [Fact]
    public async Task Cancelling_is_not_swallowed()
    {
        var fake = new FakeDiagnosticService { OnDiscover = () => throw new OperationCanceledException() };

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => EcuDiscovery.DiscoverAsync(fake, Session, TestDefinitions.Seed(), null, Ct));
    }
}
