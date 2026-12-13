namespace VehicleData;

public enum DtcSystem
{
    Powertrain,
    Body,
    Chassis,
    Network,
}

public enum DtcScope
{
    /// <summary>Defined by the standard: the meaning is the same on every vehicle.</summary>
    Generic,

    /// <summary>Defined by each manufacturer: the meaning differs between makes and models.</summary>
    ManufacturerSpecific,

    /// <summary>Range reserved by the standard.</summary>
    Reserved,
}

/// <summary>Sub-system of a generic powertrain (P0xxx) code, from the third character of the code.</summary>
public enum DtcSubsystem
{
    FuelAirAndAuxiliaryEmission,
    FuelAirMetering,
    InjectorCircuit,
    IgnitionOrMisfire,
    AuxiliaryEmissionControls,
    SpeedAndIdleControl,
    ComputerOutputCircuit,
    Transmission,
    HybridPropulsion,
}

/// <summary>
/// What can be said about a trouble code. <see cref="System"/>, <see cref="Scope"/> and <see cref="Subsystem"/> come
/// from the structure of the code. <see cref="Definition"/> is the text recorded in the data, with its source; it is
/// null when the data has no generic definition (never an invented one). It is a definition, not a diagnosis.
/// </summary>
/// <param name="DefinitionDataLoaded">False when no definition data was available, so a null definition means
/// "could not look it up", not "no definition exists".</param>
public sealed record DtcExplanation(
    string Code,
    DtcSystem System,
    DtcScope Scope,
    DtcSubsystem? Subsystem,
    string? Definition,
    string? DefinitionSourceId,
    VerificationLevel? DefinitionVerification,
    bool DefinitionDataLoaded);

/// <summary>
/// Explains a trouble code: the system and scope encoded in the code (SAE J2012 layout as commonly published; not
/// checked against the paywalled standard text) and the recorded definition when there is one.
/// </summary>
public static class DtcExplainer
{
    /// <summary>Null for a malformed code. <paramref name="definitions"/> may be null: only the structure is given then.</summary>
    public static DtcExplanation? Explain(this VehicleDefinitionSet? definitions, string? code)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        if (!VehicleDefinitionLoader.IsDtcCode(normalized))
        {
            return null;
        }

        var text = normalized!;
        var system = text[0] switch
        {
            'P' => DtcSystem.Powertrain,
            'B' => DtcSystem.Body,
            'C' => DtcSystem.Chassis,
            _ => DtcSystem.Network,
        };

        var scope = ScopeOf(text[0], text[1], text[2]);
        var subsystem = text[0] == 'P' && text[1] == '0' ? SubsystemOf(text[2]) : null;

        // Same rule as FindDtcAsync: entries flagged manufacturer-specific wording are not returned as a generic definition.
        var row = definitions?.Dtcs.FirstOrDefault(x => x.IsGeneric && x.Code == text);
        return new DtcExplanation(
            text,
            system,
            scope,
            subsystem,
            row?.Description,
            row?.SourceKey,
            row is null ? null : definitions!.Sources[row.SourceKey].Verification,
            definitions is not null);
    }

    private static DtcScope ScopeOf(char system, char digit, char third) => digit switch
    {
        '0' => DtcScope.Generic,
        '1' => DtcScope.ManufacturerSpecific,
        '2' => system == 'P' ? DtcScope.Generic : DtcScope.ManufacturerSpecific,
        '3' when system == 'P' => third switch
        {
            >= '0' and <= '3' => DtcScope.ManufacturerSpecific,
            >= '4' and <= '9' => DtcScope.Generic,
            _ => DtcScope.Reserved,
        },
        _ => DtcScope.Reserved,
    };

    private static DtcSubsystem? SubsystemOf(char third) => third switch
    {
        '0' => DtcSubsystem.FuelAirAndAuxiliaryEmission,
        '1' => DtcSubsystem.FuelAirMetering,
        '2' => DtcSubsystem.InjectorCircuit,
        '3' => DtcSubsystem.IgnitionOrMisfire,
        '4' => DtcSubsystem.AuxiliaryEmissionControls,
        '5' => DtcSubsystem.SpeedAndIdleControl,
        '6' => DtcSubsystem.ComputerOutputCircuit,
        '7' or '8' or '9' => DtcSubsystem.Transmission,
        'A' or 'B' or 'C' => DtcSubsystem.HybridPropulsion,
        _ => null,
    };
}
