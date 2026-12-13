using VehicleData;

namespace VehicleData.Tests;

public sealed class DtcExplainerTests
{
    [Fact]
    public void A_generic_code_gets_its_structure_and_the_recorded_definition_with_source()
    {
        var explanation = Assert.IsType<DtcExplanation>(TestDefinitions.Seed().Explain(" p0300 "));

        Assert.Equal("P0300", explanation.Code);
        Assert.Equal(DtcSystem.Powertrain, explanation.System);
        Assert.Equal(DtcScope.Generic, explanation.Scope);
        Assert.Equal(DtcSubsystem.IgnitionOrMisfire, explanation.Subsystem);
        Assert.Equal("Random/multiple cylinder misfire detected", explanation.Definition);
        Assert.Equal("dtc-p0300", explanation.DefinitionSourceId);
        Assert.Equal(VerificationLevel.CrossChecked, explanation.DefinitionVerification);
        Assert.True(explanation.DefinitionDataLoaded);
    }

    [Fact]
    public void A_manufacturer_specific_code_has_no_invented_definition()
    {
        var explanation = Assert.IsType<DtcExplanation>(TestDefinitions.Seed().Explain("P1234"));

        Assert.Equal(DtcScope.ManufacturerSpecific, explanation.Scope);
        Assert.Null(explanation.Subsystem);
        Assert.Null(explanation.Definition);
        Assert.Null(explanation.DefinitionSourceId);
        Assert.Null(explanation.DefinitionVerification);
        Assert.True(explanation.DefinitionDataLoaded);
    }

    [Fact]
    public void Codes_flagged_manufacturer_specific_in_the_data_are_not_given_a_generic_definition()
    {
        var body = Assert.IsType<DtcExplanation>(TestDefinitions.Seed().Explain("B0001"));
        var chassis = Assert.IsType<DtcExplanation>(TestDefinitions.Seed().Explain("C0035"));

        Assert.Equal(DtcSystem.Body, body.System);
        Assert.Null(body.Definition);
        Assert.Equal(DtcSystem.Chassis, chassis.System);
        Assert.Null(chassis.Definition);
    }

    [Theory]
    [InlineData("P0171", DtcSystem.Powertrain, DtcScope.Generic, DtcSubsystem.FuelAirMetering)]
    [InlineData("P0201", DtcSystem.Powertrain, DtcScope.Generic, DtcSubsystem.InjectorCircuit)]
    [InlineData("P0420", DtcSystem.Powertrain, DtcScope.Generic, DtcSubsystem.AuxiliaryEmissionControls)]
    [InlineData("P0500", DtcSystem.Powertrain, DtcScope.Generic, DtcSubsystem.SpeedAndIdleControl)]
    [InlineData("P0562", DtcSystem.Powertrain, DtcScope.Generic, DtcSubsystem.ComputerOutputCircuit)]
    [InlineData("P0700", DtcSystem.Powertrain, DtcScope.Generic, DtcSubsystem.Transmission)]
    [InlineData("P0A00", DtcSystem.Powertrain, DtcScope.Generic, DtcSubsystem.HybridPropulsion)]
    public void The_third_character_of_a_generic_powertrain_code_gives_the_subsystem(
        string code, DtcSystem system, DtcScope scope, DtcSubsystem subsystem)
    {
        var explanation = Assert.IsType<DtcExplanation>(((VehicleDefinitionSet?)null).Explain(code));

        Assert.Equal(system, explanation.System);
        Assert.Equal(scope, explanation.Scope);
        Assert.Equal(subsystem, explanation.Subsystem);
    }

    [Theory]
    [InlineData("P2000", DtcScope.Generic)]
    [InlineData("P3100", DtcScope.ManufacturerSpecific)]
    [InlineData("P3500", DtcScope.Generic)]
    [InlineData("P3A00", DtcScope.Reserved)]
    [InlineData("B0100", DtcScope.Generic)]
    [InlineData("B1000", DtcScope.ManufacturerSpecific)]
    [InlineData("B2000", DtcScope.ManufacturerSpecific)]
    [InlineData("B3000", DtcScope.Reserved)]
    [InlineData("U0100", DtcScope.Generic)]
    [InlineData("U2000", DtcScope.ManufacturerSpecific)]
    public void The_second_character_gives_the_scope(string code, DtcScope scope)
    {
        var explanation = Assert.IsType<DtcExplanation>(((VehicleDefinitionSet?)null).Explain(code));

        Assert.Equal(scope, explanation.Scope);
    }

    [Fact]
    public void Without_definition_data_only_the_structure_is_given_and_it_says_so()
    {
        var explanation = Assert.IsType<DtcExplanation>(((VehicleDefinitionSet?)null).Explain("P0300"));

        Assert.Equal(DtcSystem.Powertrain, explanation.System);
        Assert.Null(explanation.Definition);
        Assert.False(explanation.DefinitionDataLoaded);
    }

    [Theory]
    [InlineData("X0300")]
    [InlineData("P4000")]
    [InlineData("P03")]
    [InlineData("P030G")]
    [InlineData("")]
    [InlineData(null)]
    public void A_malformed_code_is_not_explained(string? code)
    {
        Assert.Null(TestDefinitions.Seed().Explain(code));
    }
}
