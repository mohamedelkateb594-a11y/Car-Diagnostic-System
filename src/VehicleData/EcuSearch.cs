using System.Globalization;

namespace VehicleData;

/// <summary>An ECU definition found by <see cref="EcuSearch"/>, with the vehicle it belongs to when it is vehicle-specific.</summary>
/// <param name="VehicleDefinitionId">Null for a generic OBD-II ECU, which applies to any OBD-II vehicle.</param>
public sealed record EcuSearchHit(
    string EcuDefinitionId,
    string Name,
    string Protocol,
    string? RequestCanId,
    string? ResponseCanId,
    IReadOnlyList<string> Services,
    IReadOnlyList<string> Dids,
    string? VehicleDefinitionId,
    string? VehicleText,
    string SourceId,
    VerificationLevel Verification);

/// <summary>
/// Searches ECU definitions by text (name, protocol, CAN id) and by vehicle (make, model, year, engine).
/// Ids are the same as in <see cref="IVehicleDefinitionReader"/> ("e:n", "v:n") and only valid for the loaded data.
/// </summary>
public static class EcuSearch
{
    public static IReadOnlyList<EcuSearchHit> SearchEcus(
        this VehicleDefinitionSet definitions,
        string? text,
        string? make,
        string? model,
        int? year,
        string? engine,
        int limit = 50)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var textFilter = Clean(text);
        var variants = definitions.Variants.ToDictionary(v => v.Id);
        var hits = new List<EcuSearchHit>();

        foreach (var ecu in definitions.Ecus.OrderBy(e => e.Id))
        {
            VariantRow? variant = null;
            if (ecu.VariantId is long variantId)
            {
                // A vehicle-specific ECU is returned only for a vehicle that matches the filters.
                if (!variants.TryGetValue(variantId, out variant) || !VehicleMatches(variant, make, model, year, engine))
                {
                    continue;
                }
            }

            if (textFilter is not null && !TextMatches(ecu, textFilter))
            {
                continue;
            }

            hits.Add(new EcuSearchHit(
                "e:" + ecu.Id.ToString(CultureInfo.InvariantCulture),
                ecu.Name,
                ecu.Protocol,
                ecu.TxId,
                ecu.RxId,
                ecu.Services.Select(s => $"{s.ProtocolFamily} 0x{s.ServiceId:X2}").ToList(),
                ecu.Dids.Select(d => $"0x{d.Did:X4} {d.Name}").ToList(),
                variant is null ? null : "v:" + variant.Id.ToString(CultureInfo.InvariantCulture),
                variant is null ? null : Describe(variant),
                ecu.SourceKey,
                definitions.Sources[ecu.SourceKey].Verification));
            if (hits.Count >= limit)
            {
                break;
            }
        }

        return hits;
    }

    private static bool VehicleMatches(VariantRow variant, string? make, string? model, int? year, string? engine)
    {
        var makeFilter = Clean(make);
        var modelFilter = Clean(model);
        var engineFilter = Clean(engine);
        if (makeFilter is not null && !string.Equals(variant.Make, makeFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (modelFilter is not null && !string.Equals(variant.Model, modelFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (year is int y && !(variant.YearFrom <= y && (variant.YearTo is null || variant.YearTo >= y)))
        {
            return false;
        }

        return engineFilter is null
               || (variant.Engine is not null && string.Equals(variant.Engine, engineFilter, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TextMatches(EcuRow ecu, string text) =>
        ecu.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || ecu.Protocol.Contains(text, StringComparison.OrdinalIgnoreCase)
        || (ecu.TxId?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
        || (ecu.RxId?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);

    private static string Describe(VariantRow v)
    {
        var years = v.YearTo is null
            ? $"{v.YearFrom}+"
            : $"{v.YearFrom}\u2013{v.YearTo}";
        return string.Join(' ', new[] { v.Make, v.Model, years, v.Engine ?? string.Empty }.Where(part => part.Length > 0));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
