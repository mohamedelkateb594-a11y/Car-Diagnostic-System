using Contracts;
using VehicleData;
using VehicleData.Diagnostics;

namespace VehicleData.Tests;

public sealed class DtcDiagnosticsBridgeTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static DtcRecord Dtc(string code, string? description = null) =>
        new(code, description, "stored", "obd2", null, true, false);

    private static LiveDataPoint Point(string id, double value) => new(id, id, value, "u", T0, true);

    private static FakeDiagnosticService WithCodes(params DtcRecord[] codes) => new()
    {
        OnDtcs = () => Task.FromResult(FakeDiagnosticService.Ok<IReadOnlyList<DtcRecord>>(codes, simulated: true)),
    };

    private static Task<DtcDiagnosticReport> Read(
        FakeDiagnosticService fake, VehicleDefinitionSet? definitions = null, DtcReadOptions? options = null) =>
        DtcDiagnostics.ReadAsync(fake, Session, "obd2", definitions ?? TestDefinitions.Seed(), options, Ct);

    // ---- codes ----

    [Fact]
    public async Task A_code_without_a_description_gets_the_recorded_definition_with_its_source()
    {
        var report = await Read(WithCodes(Dtc("P0300")), options: new DtcReadOptions { IncludeFreezeFrames = false });

        Assert.Equal(OperationStatus.Success, report.Status);
        Assert.True(report.IsSimulated);
        var dtc = Assert.Single(report.Dtcs);
        Assert.Equal("Random/multiple cylinder misfire detected", dtc.DisplayDescription);
        Assert.Equal(DtcDescriptionSource.Definitions, dtc.DescriptionSource);
        Assert.Equal(DtcSubsystem.IgnitionOrMisfire, dtc.Explanation!.Subsystem);
        Assert.Equal("dtc-p0300", dtc.Explanation.DefinitionSourceId);
    }

    [Fact]
    public async Task The_description_the_service_gives_is_kept_and_never_replaced()
    {
        var report = await Read(WithCodes(Dtc("P0300", "Engine's own text")), options: new DtcReadOptions { IncludeFreezeFrames = false });

        var dtc = Assert.Single(report.Dtcs);
        Assert.Equal("Engine's own text", dtc.DisplayDescription);
        Assert.Equal(DtcDescriptionSource.Service, dtc.DescriptionSource);
    }

    [Fact]
    public async Task A_manufacturer_code_and_a_malformed_code_get_no_invented_description()
    {
        var report = await Read(WithCodes(Dtc("P1234"), Dtc("ZZZZZ")), options: new DtcReadOptions { IncludeFreezeFrames = false });

        Assert.Equal(DtcScope.ManufacturerSpecific, report.Dtcs[0].Explanation!.Scope);
        Assert.Null(report.Dtcs[0].DisplayDescription);
        Assert.Equal(DtcDescriptionSource.None, report.Dtcs[0].DescriptionSource);
        Assert.Null(report.Dtcs[1].Explanation);
        Assert.Null(report.Dtcs[1].DisplayDescription);
    }

    [Fact]
    public async Task Without_definition_data_the_codes_are_still_listed_with_their_structure()
    {
        var fake = WithCodes(Dtc("P0300"));
        var report = await DtcDiagnostics.ReadAsync(fake, Session, "obd2", null, new DtcReadOptions { IncludeFreezeFrames = false }, Ct);

        Assert.False(report.DefinitionsLoaded);
        var dtc = Assert.Single(report.Dtcs);
        Assert.Equal(DtcSystem.Powertrain, dtc.Explanation!.System);
        Assert.False(dtc.Explanation.DefinitionDataLoaded);
        Assert.Null(dtc.DisplayDescription);
    }

    [Fact]
    public async Task No_codes_is_a_success_with_an_empty_list()
    {
        var report = await Read(WithCodes());

        Assert.Equal(OperationStatus.Success, report.Status);
        Assert.Empty(report.Dtcs);
    }

    // ---- freeze frames ----

    [Fact]
    public async Task A_freeze_frame_is_linked_to_its_code_and_its_values_are_tied_to_the_definitions()
    {
        var fake = WithCodes(Dtc("P0300"));
        fake.OnFreeze = code => Task.FromResult(FakeDiagnosticService.Ok<FreezeFrameRecord?>(
            new FreezeFrameRecord(code, new[] { Point("obd2.01.05", 83), Point("obd2.01.5C", 215) }, T0), simulated: true));

        var report = await Read(fake);

        var dtc = Assert.Single(report.Dtcs);
        Assert.Equal(FreezeFrameState.Available, dtc.FreezeFrameState);
        Assert.Equal("P0300", dtc.FreezeFrame!.TriggerDtc);
        Assert.Equal(T0, dtc.FreezeFrame.CapturedAtUtc);
        Assert.True(dtc.FreezeFrame.IsSimulated);
        Assert.Equal("Engine coolant temperature", dtc.FreezeFrame.Values[0].Definition!.Name);
        Assert.False(dtc.FreezeFrame.Values[0].OutsideDefinedRange);
        Assert.True(dtc.FreezeFrame.Values[1].OutsideDefinedRange);
    }

    [Fact]
    public async Task A_frame_triggered_by_another_code_is_not_attached_to_this_one()
    {
        var fake = WithCodes(Dtc("P0171"));
        fake.OnFreeze = _ => Task.FromResult(FakeDiagnosticService.Ok<FreezeFrameRecord?>(
            new FreezeFrameRecord("P0300", new[] { Point("obd2.01.05", 83) }, T0)));

        var report = await Read(fake);

        var dtc = Assert.Single(report.Dtcs);
        Assert.Equal(FreezeFrameState.NotStored, dtc.FreezeFrameState);
        Assert.Null(dtc.FreezeFrame);
    }

    [Fact]
    public async Task A_frame_without_a_trigger_code_is_accepted_for_the_code_that_was_asked()
    {
        var fake = WithCodes(Dtc("P0171"));
        fake.OnFreeze = _ => Task.FromResult(FakeDiagnosticService.Ok<FreezeFrameRecord?>(
            new FreezeFrameRecord(null, new[] { Point("obd2.01.05", 83) }, null)));

        var dtc = Assert.Single((await Read(fake)).Dtcs);

        Assert.Equal(FreezeFrameState.Available, dtc.FreezeFrameState);
        Assert.Null(dtc.FreezeFrame!.TriggerDtc);
    }

    [Fact]
    public async Task Every_freeze_frame_outcome_has_its_own_state_and_the_codes_stay_listed()
    {
        var fake = WithCodes(Dtc("P0001"), Dtc("P0002"), Dtc("P0003"), Dtc("P0004"));
        fake.OnFreeze = code => code switch
        {
            "P0001" => Task.FromResult(FakeDiagnosticService.Ok<FreezeFrameRecord?>(null)),
            "P0002" => Task.FromResult(FakeDiagnosticService.Err<FreezeFrameRecord?>(OperationStatus.Unsupported, "NO_MODE_02")),
            "P0003" => Task.FromResult(FakeDiagnosticService.Err<FreezeFrameRecord?>(OperationStatus.Timeout, "ECU_TIMEOUT")),
            _ => throw new InvalidOperationException("boom"),
        };

        var report = await Read(fake);

        Assert.Equal(4, report.Dtcs.Count);
        Assert.Equal(FreezeFrameState.NotStored, report.Dtcs[0].FreezeFrameState);
        Assert.Equal(FreezeFrameState.NotSupported, report.Dtcs[1].FreezeFrameState);
        Assert.Equal(FreezeFrameState.Failed, report.Dtcs[2].FreezeFrameState);
        Assert.Equal("ECU_TIMEOUT", report.Dtcs[2].FreezeFrameErrorCode);
        Assert.Equal(FreezeFrameState.Failed, report.Dtcs[3].FreezeFrameState);
        Assert.Equal("FREEZE_READ_FAILED", report.Dtcs[3].FreezeFrameErrorCode);
    }

    [Fact]
    public async Task The_number_of_freeze_frame_requests_is_capped_and_can_be_switched_off()
    {
        var capped = WithCodes(Dtc("P0001"), Dtc("P0002"), Dtc("P0003"));
        capped.OnFreeze = _ => Task.FromResult(FakeDiagnosticService.Ok<FreezeFrameRecord?>(null));
        var off = WithCodes(Dtc("P0001"));

        var cappedReport = await Read(capped, options: new DtcReadOptions { MaxFreezeFrames = 2 });
        await Read(off, options: new DtcReadOptions { IncludeFreezeFrames = false });

        Assert.Equal(2, capped.FreezeRequests);
        Assert.Equal(FreezeFrameState.NotRequested, cappedReport.Dtcs[2].FreezeFrameState);
        Assert.Equal(0, off.FreezeRequests);
    }

    // ---- the read itself ----

    [Fact]
    public async Task A_failed_read_passes_the_services_status_and_code_through()
    {
        var fake = new FakeDiagnosticService
        {
            OnDtcs = () => Task.FromResult(FakeDiagnosticService.Err<IReadOnlyList<DtcRecord>>(OperationStatus.NotConnected, "NO_SESSION", "gone")),
        };

        var report = await Read(fake);

        Assert.Equal(OperationStatus.NotConnected, report.Status);
        Assert.Equal("NO_SESSION", report.ErrorCode);
        Assert.Empty(report.Dtcs);
    }

    [Fact]
    public async Task An_exception_becomes_a_failed_report_and_a_blank_ecu_is_rejected()
    {
        var throwing = new FakeDiagnosticService { OnDtcs = () => throw new InvalidOperationException("boom") };

        var failed = await Read(throwing);
        var blank = await DtcDiagnostics.ReadAsync(WithCodes(Dtc("P0300")), Session, " ", null, null, Ct);

        Assert.Equal("DTC_READ_FAILED", failed.ErrorCode);
        Assert.Equal("INVALID_ARGUMENT", blank.ErrorCode);
    }

    [Fact]
    public async Task Cancelling_is_not_swallowed()
    {
        var fake = new FakeDiagnosticService { OnDtcs = () => throw new OperationCanceledException() };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Read(fake));
    }

    // ---- verifying a clear ----

    [Fact]
    public void A_clear_is_verified_by_the_second_read_not_by_the_request()
    {
        var outcome = DtcClearCheck.Compare(
            new[] { Dtc("P0300"), Dtc("p0171"), Dtc("P0300") },
            new[] { Dtc(" P0171 "), Dtc("U0100") });

        Assert.Equal(new[] { "P0300" }, outcome.Cleared.ToArray());
        Assert.Equal(new[] { "P0171" }, outcome.StillPresent.ToArray());
        Assert.Equal(new[] { "U0100" }, outcome.NewlyAppeared.ToArray());
        Assert.False(outcome.AllCleared);
    }

    [Fact]
    public void A_clear_is_complete_only_when_nothing_is_left_and_nothing_new_appeared()
    {
        Assert.True(DtcClearCheck.Compare(new[] { Dtc("P0300") }, Array.Empty<DtcRecord>()).AllCleared);
        Assert.True(DtcClearCheck.Compare(Array.Empty<DtcRecord>(), Array.Empty<DtcRecord>()).AllCleared);
        Assert.False(DtcClearCheck.Compare(new[] { Dtc("P0300") }, new[] { Dtc("P0300") }).AllCleared);
        Assert.False(DtcClearCheck.Compare(Array.Empty<DtcRecord>(), new[] { Dtc("P0300") }).AllCleared);
    }
}
