using VehicleData;

namespace VehicleData.Tests;

public sealed class PidCatalogTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    // ---- the real seed data ----

    [Fact]
    public void A_seed_pid_has_its_unit_range_formula_and_documented_source()
    {
        var pid = Assert.IsType<PidDefinition>(TestDefinitions.Seed().Find(1, 5));

        Assert.Equal("Engine coolant temperature", pid.Name);
        Assert.Equal(1, pid.NumBytes);
        Assert.Equal("A-40", pid.Formula);
        Assert.Equal(-40, pid.DefinedMin);
        Assert.Equal(215, pid.DefinedMax);
        Assert.Equal("sae-j1979-pids", pid.SourceId);
        Assert.Equal(VerificationLevel.CrossChecked, pid.Verification);
    }

    [Fact]
    public void Raw_bytes_are_decoded_with_the_recorded_formula()
    {
        var set = TestDefinitions.Seed();

        var coolant = set.Decode(1, 5, new byte[] { 0x7B });
        Assert.Equal(PidDecodeStatus.Ok, coolant.Status);
        Assert.Equal(83, coolant.Value);
        Assert.False(coolant.OutsideDefinedRange);

        var rpm = set.Decode(1, 12, new byte[] { 0x1A, 0xF8 });
        Assert.Equal(PidDecodeStatus.Ok, rpm.Status);
        Assert.Equal(1726, rpm.Value);
    }

    [Fact]
    public void A_wrong_byte_count_or_an_unknown_pid_is_never_decoded()
    {
        var set = TestDefinitions.Seed();

        Assert.Equal(PidDecodeStatus.WrongLength, set.Decode(1, 12, new byte[] { 0x1A }).Status);
        Assert.Equal(PidDecodeStatus.UnknownPid, set.Decode(1, 255, new byte[] { 1 }).Status);
        Assert.Null(set.Decode(1, 12, new byte[] { 0x1A }).Value);
    }

    [Fact]
    public void A_value_outside_the_recorded_range_is_returned_with_a_warning()
    {
        var set = TestDefinitions.Seed();

        // Oil temperature: the encoding reaches 215 but the recorded range ends at 210.
        var oil = set.Decode(1, 92, new byte[] { 0xFF });

        Assert.Equal(PidDecodeStatus.Ok, oil.Status);
        Assert.Equal(215, oil.Value);
        Assert.True(oil.OutsideDefinedRange);

        // The rounded maximum of a fuel trim (99.2) is not a false alarm.
        Assert.False(set.Decode(1, 6, new byte[] { 0xFF }).OutsideDefinedRange);
    }

    [Fact]
    public void Every_seed_pid_can_be_decoded_for_the_smallest_and_largest_response()
    {
        var set = TestDefinitions.Seed();
        var all = set.List();

        Assert.NotEmpty(all);
        foreach (var pid in all)
        {
            Assert.Equal(PidDecodeStatus.Ok, set.Decode(pid.Service, pid.Pid, new byte[pid.NumBytes]).Status);
            var max = Enumerable.Repeat((byte)0xFF, pid.NumBytes).ToArray();
            Assert.Equal(PidDecodeStatus.Ok, set.Decode(pid.Service, pid.Pid, max).Status);
            Assert.False(string.IsNullOrWhiteSpace(pid.Unit), $"PID {pid.Pid} has no unit");
            Assert.NotNull(pid.DefinedMin);
            Assert.NotNull(pid.DefinedMax);
        }
    }

    [Fact]
    public void The_list_is_ordered_and_can_be_filtered_by_name()
    {
        var set = TestDefinitions.Seed();

        var all = set.List();
        Assert.Equal(all.OrderBy(p => p.Service).ThenBy(p => p.Pid).Select(p => p.Pid), all.Select(p => p.Pid));
        Assert.All(set.List("TEMPERATURE"), p => Assert.Contains("temperature", p.Name, StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(set.List("temperature"));
        Assert.Empty(set.List("no such parameter"));
    }

    // ---- loading the range ----

    [Fact]
    public async Task The_range_and_byte_count_reach_the_parameter_list()
    {
        var repo = new JsonVehicleDefinitionRepository(TestDefinitions.Load());

        var parameters = await repo.GetParametersAsync("e:1", Ct);

        var pid = Assert.Single(parameters, p => p.ParameterId == "PID:0x05");
        Assert.Equal(-40, pid.MinValue);
        Assert.Equal(215, pid.MaxValue);
        Assert.Equal(1, pid.ByteLength);
        Assert.Equal("A-40", pid.DecodeFormula);
    }

    [Fact]
    public void A_pid_without_a_range_is_allowed()
    {
        var noRange = TestDefinitions.CoolantPid.Replace(",\"min_value\":-40,\"max_value\":215", string.Empty);
        Assert.DoesNotContain("min_value", noRange);

        var pid = Assert.IsType<PidDefinition>(TestDefinitions.Load(noRange).Find(1, 5));

        Assert.Null(pid.DefinedMin);
        Assert.Null(pid.DefinedMax);
        Assert.False(TestDefinitions.Load(noRange).Decode(1, 5, new byte[] { 0xFF }).OutsideDefinedRange);
    }

    [Theory]
    [InlineData(",\"min_value\":-40", "")] // only the maximum is left
    [InlineData(",\"max_value\":215", "")] // only the minimum is left
    [InlineData("\"min_value\":-40,\"max_value\":215", "\"min_value\":300,\"max_value\":215")] // inverted
    public void A_half_given_or_inverted_range_makes_the_whole_file_invalid(string from, string to)
    {
        Assert.Contains(from, TestDefinitions.CoolantPid);
        var pid = TestDefinitions.CoolantPid.Replace(from, to);

        var ex = Assert.Throws<VehicleDefinitionFormatException>(() => TestDefinitions.Load(pid));

        Assert.Equal("DEFS_INVALID", ex.Code);
    }
}
