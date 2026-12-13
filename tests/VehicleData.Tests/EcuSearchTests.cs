using VehicleData;

namespace VehicleData.Tests;

public sealed class EcuSearchTests
{
    [Fact]
    public void The_seed_has_the_three_generic_obd_ecus_and_they_apply_to_any_vehicle()
    {
        var hits = TestDefinitions.Seed().SearchEcus(null, null, null, null, null);

        Assert.Equal(new[] { "e:1", "e:2", "e:3" }, hits.Select(h => h.EcuDefinitionId).ToArray());
        Assert.All(hits, h =>
        {
            Assert.Null(h.VehicleDefinitionId);
            Assert.False(string.IsNullOrWhiteSpace(h.SourceId));
        });
    }

    [Fact]
    public void Text_matches_name_protocol_and_can_ids_without_regard_to_case()
    {
        var set = TestDefinitions.Seed();

        Assert.Equal("Transmission ECU (OBD-II)", Assert.Single(set.SearchEcus("7e1", null, null, null, null)).Name);
        Assert.Equal("Engine ECU (OBD-II)", Assert.Single(set.SearchEcus("ENGINE", null, null, null, null)).Name);
        Assert.Equal(3, set.SearchEcus("iso15765", null, null, null, null).Count);
        Assert.Empty(set.SearchEcus("no such ecu", null, null, null, null));
    }

    [Fact]
    public void A_vehicle_filter_keeps_the_generic_ecus_because_they_fit_every_obd_vehicle()
    {
        Assert.Equal(3, TestDefinitions.Seed().SearchEcus(null, "Toyota", "Corolla", 2021, null).Count);
    }

    [Fact]
    public void The_limit_is_applied_and_validated()
    {
        var set = TestDefinitions.Seed();

        Assert.Equal(2, set.SearchEcus(null, null, null, null, null, limit: 2).Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => set.SearchEcus(null, null, null, null, null, limit: 0));
    }

    [Fact]
    public void A_vehicle_specific_ecu_is_returned_only_for_a_matching_vehicle()
    {
        var set = TestDefinitions.Load();

        var match = set.SearchEcus(null, "testmake", "ALPHA", 2018, "t15");
        Assert.Equal(2, match.Count);
        var body = Assert.Single(match, h => h.Name == "Body ECU");
        Assert.Equal("e:2", body.EcuDefinitionId);
        Assert.Equal("v:1", body.VehicleDefinitionId);
        Assert.Equal("TestMake Alpha 2016\u20132020 T15", body.VehicleText);
        Assert.Equal("UDS", body.Protocol);
        Assert.Equal("7A0", body.RequestCanId);
        Assert.Contains("UDS 0x22", body.Services);
        Assert.Contains("0xF190 VIN", body.Dids);
        Assert.Equal(VerificationLevel.SampleUnverified, body.Verification);

        foreach (var (make, model, year, engine) in new (string?, string?, int?, string?)[]
                 {
                     ("Other", null, null, null),
                     (null, "Beta", null, null),
                     (null, null, 2030, null),
                     (null, null, 2010, null),
                     (null, null, null, "XX"),
                 })
        {
            var hits = set.SearchEcus(null, make, model, year, engine);
            var only = Assert.Single(hits);
            Assert.Equal("Engine ECU (OBD-II)", only.Name);
        }
    }

    [Fact]
    public void Text_and_vehicle_filters_combine()
    {
        var set = TestDefinitions.Load();

        Assert.Equal("Body ECU", Assert.Single(set.SearchEcus("body", "TestMake", null, null, null)).Name);
        Assert.Empty(set.SearchEcus("body", "Other", null, null, null));
    }
}
