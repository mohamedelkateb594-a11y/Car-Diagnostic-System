using Contracts;
using VehicleData;
using VehicleData.Diagnostics;

namespace VehicleData.Tests;

public sealed class LiveDataBridgeTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static LiveDataPoint Point(string id, double value, int second = 0) =>
        new(id, "test " + id, value, "u", T0.AddSeconds(second), true);

    // Answers every requested id from the table; ids not in the table are left out of the answer.
    private static FakeDiagnosticService Reading(Dictionary<string, double> values) => new()
    {
        OnLive = (_, ids) => Task.FromResult(FakeDiagnosticService.Ok<IReadOnlyList<LiveDataPoint>>(
            ids.Where(values.ContainsKey).Select(id => Point(id, values[id])).ToList(), simulated: true)),
    };

    private static LiveDataEngine Engine(FakeDiagnosticService fake, LiveDataOptions? options = null) =>
        new(fake, () => TestDefinitions.Seed(), options);

    // ---- one poll ----

    [Fact]
    public async Task Values_come_back_tied_to_their_pid_definition_and_flagged_when_outside_the_recorded_range()
    {
        var fake = Reading(new() { ["obd2.01.05"] = 83, ["obd2.01.5C"] = 215, ["obd2.01.FE"] = 1 });

        var snapshot = await Engine(fake).ReadOnceAsync(Session, "obd2", new[] { "obd2.01.05", "obd2.01.5C", "obd2.01.FE" }, Ct);

        Assert.Equal(OperationStatus.Success, snapshot.Status);
        Assert.True(snapshot.IsSimulated);
        Assert.Empty(snapshot.MissingParameterIds);
        var coolant = snapshot.Readings.Single(r => r.Point.ParameterId == "obd2.01.05");
        Assert.Equal("Engine coolant temperature", coolant.Definition!.Name);
        Assert.False(coolant.OutsideDefinedRange);
        // The encoding reaches 215 but the recorded range of oil temperature ends at 210.
        Assert.True(snapshot.Readings.Single(r => r.Point.ParameterId == "obd2.01.5C").OutsideDefinedRange);
        var unknown = snapshot.Readings.Single(r => r.Point.ParameterId == "obd2.01.FE");
        Assert.Null(unknown.Definition);
        Assert.Null(unknown.OutsideDefinedRange);
    }

    [Fact]
    public async Task The_definition_repository_id_form_is_understood_too()
    {
        var fake = Reading(new() { ["PID:0x05"] = 83, ["PID:0x02:0x05"] = 83 });

        var snapshot = await Engine(fake).ReadOnceAsync(Session, "obd2", new[] { "PID:0x05", "PID:0x02:0x05" }, Ct);

        Assert.NotNull(snapshot.Readings[0].Definition);
        Assert.Null(snapshot.Readings[1].Definition); // the data has no service 02 PIDs
    }

    [Fact]
    public async Task A_value_that_is_not_a_finite_number_is_flagged()
    {
        var fake = Reading(new() { ["obd2.01.05"] = double.NaN });

        var snapshot = await Engine(fake).ReadOnceAsync(Session, "obd2", new[] { "obd2.01.05" }, Ct);

        Assert.True(snapshot.Readings.Single().OutsideDefinedRange);
    }

    [Fact]
    public async Task Without_definition_data_the_values_are_still_returned()
    {
        var fake = Reading(new() { ["obd2.01.05"] = 83 });
        var engine = new LiveDataEngine(fake, () => null);

        var snapshot = await engine.ReadOnceAsync(Session, "obd2", new[] { "obd2.01.05" }, Ct);

        var reading = snapshot.Readings.Single();
        Assert.Equal(83, reading.Point.Value);
        Assert.Null(reading.Definition);
        Assert.Null(reading.OutsideDefinedRange);
    }

    [Fact]
    public async Task A_parameter_the_service_leaves_out_is_reported_missing_and_the_rest_is_kept()
    {
        var fake = Reading(new() { ["obd2.01.05"] = 83 });

        var snapshot = await Engine(fake).ReadOnceAsync(Session, "obd2", new[] { "obd2.01.05", "obd2.01.0C" }, Ct);

        Assert.Equal(OperationStatus.PartialSuccess, snapshot.Status);
        Assert.Equal("MISSING_PARAMETERS", snapshot.ErrorCode);
        Assert.Equal(new[] { "obd2.01.0C" }, snapshot.MissingParameterIds.ToArray());
        Assert.Single(snapshot.Readings);
    }

    [Fact]
    public async Task Ids_are_trimmed_and_deduplicated_before_the_request()
    {
        var fake = Reading(new() { ["obd2.01.05"] = 83 });

        await Engine(fake).ReadOnceAsync(Session, "obd2", new[] { " obd2.01.05 ", "OBD2.01.05", "", "  " }, Ct);

        Assert.Equal(new[] { "obd2.01.05" }, Assert.Single(fake.LiveRequests));
    }

    [Fact]
    public async Task Requests_can_be_split_and_one_failing_group_does_not_lose_the_others()
    {
        var calls = 0;
        var fake = new FakeDiagnosticService
        {
            OnLive = (_, ids) => ++calls == 2
                ? Task.FromResult(FakeDiagnosticService.Err<IReadOnlyList<LiveDataPoint>>(OperationStatus.Timeout, "ECU_TIMEOUT", "no answer"))
                : Task.FromResult(FakeDiagnosticService.Ok<IReadOnlyList<LiveDataPoint>>(ids.Select(id => Point(id, 1)).ToList())),
        };
        var engine = Engine(fake, new LiveDataOptions { MaxParametersPerRequest = 2 });

        var snapshot = await engine.ReadOnceAsync(Session, "obd2", new[] { "a", "b", "c", "d", "e" }, Ct);

        Assert.Equal(new[] { 2, 2, 1 }, fake.LiveRequests.Select(r => r.Length).ToArray());
        Assert.Equal(OperationStatus.PartialSuccess, snapshot.Status);
        Assert.Equal("ECU_TIMEOUT", snapshot.ErrorCode);
        Assert.Equal(3, snapshot.Readings.Count);
        Assert.Equal(new[] { "c", "d" }, snapshot.MissingParameterIds.ToArray());
    }

    [Fact]
    public async Task Without_a_limit_everything_goes_in_one_request()
    {
        var fake = Reading(new() { ["a"] = 1, ["b"] = 2, ["c"] = 3 });

        await Engine(fake).ReadOnceAsync(Session, "obd2", new[] { "a", "b", "c" }, Ct);

        Assert.Equal(3, Assert.Single(fake.LiveRequests).Length);
    }

    [Fact]
    public async Task When_nothing_comes_back_the_services_status_and_code_are_reported()
    {
        var fake = new FakeDiagnosticService
        {
            OnLive = (_, _) => Task.FromResult(FakeDiagnosticService.Err<IReadOnlyList<LiveDataPoint>>(OperationStatus.NotConnected, "NO_SESSION", "gone")),
        };

        var snapshot = await Engine(fake).ReadOnceAsync(Session, "obd2", new[] { "a" }, Ct);

        Assert.Equal(OperationStatus.NotConnected, snapshot.Status);
        Assert.Equal("NO_SESSION", snapshot.ErrorCode);
        Assert.Empty(snapshot.Readings);
        Assert.Equal(new[] { "a" }, snapshot.MissingParameterIds.ToArray());
    }

    [Fact]
    public async Task An_exception_from_the_service_is_a_failed_snapshot_not_a_crash()
    {
        var fake = new FakeDiagnosticService { OnLive = (_, _) => throw new InvalidOperationException("boom") };

        var snapshot = await Engine(fake).ReadOnceAsync(Session, "obd2", new[] { "a" }, Ct);

        Assert.Equal(OperationStatus.Failed, snapshot.Status);
        Assert.Equal("LIVE_READ_FAILED", snapshot.ErrorCode);
        Assert.Equal("boom", snapshot.Message);
    }

    [Fact]
    public async Task Cancelling_a_poll_is_not_swallowed()
    {
        var fake = new FakeDiagnosticService { OnLive = (_, _) => throw new OperationCanceledException() };

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => Engine(fake).ReadOnceAsync(Session, "obd2", new[] { "a" }, Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task A_blank_ecu_id_is_rejected_without_calling_the_service(string ecuId)
    {
        var fake = Reading(new() { ["a"] = 1 });

        var snapshot = await Engine(fake).ReadOnceAsync(Session, ecuId, new[] { "a" }, Ct);

        Assert.Equal("INVALID_ARGUMENT", snapshot.ErrorCode);
        Assert.Empty(fake.LiveRequests);
    }

    [Fact]
    public async Task An_empty_parameter_list_is_rejected_without_calling_the_service()
    {
        var fake = Reading(new() { ["a"] = 1 });

        var snapshot = await Engine(fake).ReadOnceAsync(Session, "obd2", Array.Empty<string>(), Ct);

        Assert.Equal("INVALID_ARGUMENT", snapshot.ErrorCode);
        Assert.Empty(fake.LiveRequests);
    }

    // ---- chart history ----

    [Fact]
    public async Task The_history_keeps_the_latest_values_per_parameter_for_charts()
    {
        var value = 0;
        var fake = new FakeDiagnosticService
        {
            OnLive = (_, ids) =>
            {
                value++;
                return Task.FromResult(FakeDiagnosticService.Ok<IReadOnlyList<LiveDataPoint>>(
                    ids.Select(id => Point(id, value, value)).ToList()));
            },
        };
        var engine = Engine(fake, new LiveDataOptions { HistoryCapacity = 2 });

        for (var i = 0; i < 3; i++)
        {
            await engine.ReadOnceAsync(Session, "obd2", new[] { "obd2.01.05" }, Ct);
        }

        var series = engine.History.GetSeries("OBD2.01.05");
        Assert.Equal(new[] { 2.0, 3.0 }, series.Select(s => s.Value).ToArray());
        Assert.Equal(T0.AddSeconds(3), series[^1].TimestampUtc);
        Assert.Equal(new[] { "obd2.01.05" }, engine.History.ParameterIds.ToArray());
        Assert.Empty(engine.History.GetSeries("unknown"));

        engine.History.Clear();
        Assert.Empty(engine.History.ParameterIds);
    }

    // ---- streaming ----

    [Fact]
    public async Task A_stream_yields_snapshots_until_cancelled_and_ends_without_an_exception()
    {
        var value = 0;
        var fake = new FakeDiagnosticService
        {
            OnLive = (_, ids) => Task.FromResult(FakeDiagnosticService.Ok<IReadOnlyList<LiveDataPoint>>(
                ids.Select(id => Point(id, ++value)).ToList())),
        };
        var engine = Engine(fake, new LiveDataOptions { MinInterval = TimeSpan.FromMilliseconds(1) });
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
        var snapshots = new List<LiveDataSnapshot>();

        await foreach (var snapshot in engine.StreamAsync(
                           Session, "obd2", new[] { "obd2.01.0C" }, TimeSpan.FromMilliseconds(1), stop.Token))
        {
            snapshots.Add(snapshot);
            if (snapshots.Count == 3)
            {
                stop.Cancel();
            }
        }

        Assert.Equal(3, snapshots.Count);
        Assert.False(overall.IsCancellationRequested);
        Assert.Equal(new[] { 1.0, 2.0, 3.0 }, engine.History.GetSeries("obd2.01.0C").Select(s => s.Value).ToArray());
    }

    [Fact]
    public async Task A_stream_survives_a_failed_poll()
    {
        var calls = 0;
        var fake = new FakeDiagnosticService
        {
            OnLive = (_, ids) => ++calls == 2
                ? Task.FromResult(FakeDiagnosticService.Err<IReadOnlyList<LiveDataPoint>>(OperationStatus.Timeout, "ECU_TIMEOUT"))
                : Task.FromResult(FakeDiagnosticService.Ok<IReadOnlyList<LiveDataPoint>>(ids.Select(id => Point(id, calls)).ToList())),
        };
        var engine = Engine(fake, new LiveDataOptions { MinInterval = TimeSpan.FromMilliseconds(1) });
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var statuses = new List<OperationStatus>();

        await foreach (var snapshot in engine.StreamAsync(
                           Session, "obd2", new[] { "a" }, TimeSpan.FromMilliseconds(1), overall.Token))
        {
            statuses.Add(snapshot.Status);
            if (statuses.Count == 3)
            {
                break;
            }
        }

        Assert.Equal(new[] { OperationStatus.Success, OperationStatus.Timeout, OperationStatus.Success }, statuses.ToArray());
    }

    [Fact]
    public async Task A_stream_gives_up_after_the_configured_number_of_polls_in_a_row_with_no_value()
    {
        var fake = new FakeDiagnosticService
        {
            OnLive = (_, _) => Task.FromResult(FakeDiagnosticService.Err<IReadOnlyList<LiveDataPoint>>(OperationStatus.Timeout, "ECU_TIMEOUT")),
        };
        var engine = Engine(fake, new LiveDataOptions { MinInterval = TimeSpan.FromMilliseconds(1), MaxConsecutiveFailures = 3 });
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var snapshots = new List<LiveDataSnapshot>();

        await foreach (var snapshot in engine.StreamAsync(
                           Session, "obd2", new[] { "a" }, TimeSpan.FromMilliseconds(1), overall.Token))
        {
            snapshots.Add(snapshot);
        }

        Assert.Equal(4, snapshots.Count);
        Assert.All(snapshots.Take(3), s => Assert.Equal("ECU_TIMEOUT", s.ErrorCode));
        Assert.Equal("LIVE_STOPPED_AFTER_FAILURES", snapshots[^1].ErrorCode);
        Assert.Equal(3, fake.LiveRequests.Count);
    }

    [Fact]
    public async Task The_engine_built_from_the_data_service_follows_the_data_that_is_loaded_at_each_poll()
    {
        var dir = Path.Combine(Path.GetTempPath(), "live-" + Guid.NewGuid().ToString("N"));
        try
        {
            var data = new VehicleDataService(Path.Combine(dir, "defs.json"));
            var fake = Reading(new() { ["obd2.01.05"] = 83 });
            var engine = new LiveDataEngine(fake, data);

            var before = await engine.ReadOnceAsync(Session, "obd2", new[] { "obd2.01.05" }, Ct);
            data.LoadOrSeed(RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json"));
            var after = await engine.ReadOnceAsync(Session, "obd2", new[] { "obd2.01.05" }, Ct);

            Assert.Null(before.Readings.Single().Definition);
            Assert.NotNull(after.Readings.Single().Definition);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
