using Contracts;

namespace VehicleData.Diagnostics;

/// <summary>The vehicle the user picked (for example from <see cref="VehicleSelectionService"/>). All parts are optional.</summary>
public sealed record VehicleSelection(string? Make, string? Model, int? Year, string? Engine)
{
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Make) && string.IsNullOrWhiteSpace(Model) && Year is null && string.IsNullOrWhiteSpace(Engine);

    /// <summary>The year is the first model year of the variant; it lies inside the variant's range.</summary>
    public static VehicleSelection From(VehicleVariantInfo variant)
    {
        ArgumentNullException.ThrowIfNull(variant);
        return new VehicleSelection(variant.Make, variant.Model, variant.YearFrom, variant.Engine);
    }
}

public enum EcuMatchKind
{
    /// <summary>No definition has these CAN addresses (or only the functional broadcast does).</summary>
    None,

    /// <summary>Request and response address both equal those of one definition.</summary>
    RequestAndResponse,

    /// <summary>Only the response address equals that of exactly one definition.</summary>
    ResponseOnly,

    /// <summary>Several definitions fit equally well, so none is chosen.</summary>
    Ambiguous,
}

/// <summary>
/// An ECU that answered discovery, with the definition whose CAN addresses it shares. The match is by address
/// convention only: the ECU has not confirmed that it is the defined unit, and the definition does not say that this
/// vehicle has it.
/// </summary>
/// <param name="Definition">Null unless <paramref name="Match"/> is a single match.</param>
/// <param name="Candidates">The definitions that fit when <paramref name="Match"/> is Ambiguous.</param>
public sealed record DiscoveredEcuDetails(
    DiscoveredEcu Ecu,
    EcuMatchKind Match,
    EcuSearchHit? Definition,
    IReadOnlyList<EcuSearchHit> Candidates);

/// <param name="Status">Success or PartialSuccess when the service answered; otherwise the service's own failure status.</param>
/// <param name="DefinedButNotAnswered">Physical ECU definitions for this vehicle (or for OBD-II in general) that did not
/// answer: not fitted, asleep or on another bus. Informational; it is never treated as a fault.</param>
/// <param name="DefinitionsLoaded">False when no definition data was available: every match is then None.</param>
public sealed record EcuDiscoveryReport(
    OperationStatus Status,
    string? ErrorCode,
    string? Message,
    IReadOnlyList<DiscoveredEcuDetails> Ecus,
    IReadOnlyList<EcuSearchHit> DefinedButNotAnswered,
    bool IsSimulated,
    bool DefinitionsLoaded);

/// <summary>
/// ECU discovery on top of <see cref="IDiagnosticService.DiscoverEcusAsync"/> (which does the bus work): ties each ECU
/// that answered to its definition and lists the defined ECUs that did not answer. A service that does not discover
/// ECUs, an error, or an exception is reported in the result; nothing is thrown and nothing is guessed.
/// </summary>
public static class EcuDiscovery
{
    // ISO 15765-4 functional request address, named "Functional broadcast" in the definition data. A definition with
    // this request address describes how to ask all ECUs, not one ECU, so it is never matched to an ECU.
    private const string FunctionalRequestAddress = "7DF";

    public static async Task<EcuDiscoveryReport> DiscoverAsync(
        IDiagnosticService service,
        Guid sessionId,
        VehicleDefinitionSet? definitions,
        VehicleSelection? vehicle,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);

        OperationResult<IReadOnlyList<DiscoveredEcu>> result;
        try
        {
            result = await service.DiscoverEcusAsync(sessionId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failed(OperationStatus.Failed, "DISCOVERY_FAILED", ex.Message, false, definitions);
        }

        var usable = result.Status is OperationStatus.Success or OperationStatus.PartialSuccess;
        if (!usable || result.Data is null)
        {
            var status = usable ? OperationStatus.Failed : result.Status;
            return Failed(status, result.ErrorCode ?? "DISCOVERY_FAILED", result.Message, result.IsSimulated, definitions);
        }

        var physical = PhysicalDefinitions(definitions, vehicle);
        var details = result.Data.Select(ecu => Match(ecu, physical)).ToList();

        var answered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ecu in result.Data)
        {
            var response = DiagnosticIds.NormalizeAddress(ecu.ResponseAddress);
            if (response is not null)
            {
                answered.Add(response);
            }
        }

        var missing = physical
            .Where(h =>
            {
                var response = DiagnosticIds.NormalizeAddress(h.ResponseCanId);
                return response is not null && !answered.Contains(response);
            })
            .ToList();

        return new EcuDiscoveryReport(
            result.Status, result.ErrorCode, result.Message, details, missing, result.IsSimulated, definitions is not null);
    }

    private static EcuDiscoveryReport Failed(
        OperationStatus status, string code, string? message, bool simulated, VehicleDefinitionSet? definitions) =>
        new(status, code, message, Array.Empty<DiscoveredEcuDetails>(), Array.Empty<EcuSearchHit>(), simulated, definitions is not null);

    // Definitions that describe one physical ECU with both CAN addresses. Without a chosen vehicle only the generic
    // OBD-II ones apply; with one, the ECUs defined for that vehicle are added.
    private static IReadOnlyList<EcuSearchHit> PhysicalDefinitions(VehicleDefinitionSet? definitions, VehicleSelection? vehicle)
    {
        if (definitions is null)
        {
            return Array.Empty<EcuSearchHit>();
        }

        var chosen = vehicle is not null && !vehicle.IsEmpty;
        var hits = definitions.SearchEcus(
            null, vehicle?.Make, vehicle?.Model, vehicle?.Year, vehicle?.Engine, int.MaxValue);
        return hits
            .Where(h => chosen || h.VehicleDefinitionId is null)
            .Where(h => DiagnosticIds.NormalizeAddress(h.RequestCanId) is { } request
                        && request != FunctionalRequestAddress
                        && DiagnosticIds.NormalizeAddress(h.ResponseCanId) is not null)
            .ToList();
    }

    private static DiscoveredEcuDetails Match(DiscoveredEcu ecu, IReadOnlyList<EcuSearchHit> physical)
    {
        var request = DiagnosticIds.NormalizeAddress(ecu.RequestAddress);
        var response = DiagnosticIds.NormalizeAddress(ecu.ResponseAddress);
        if (response is null)
        {
            return new DiscoveredEcuDetails(ecu, EcuMatchKind.None, null, Array.Empty<EcuSearchHit>());
        }

        var sameResponse = physical
            .Where(h => DiagnosticIds.NormalizeAddress(h.ResponseCanId) == response)
            .ToList();
        var exact = request is null
            ? new List<EcuSearchHit>()
            : sameResponse.Where(h => DiagnosticIds.NormalizeAddress(h.RequestCanId) == request).ToList();

        if (exact.Count == 1)
        {
            return new DiscoveredEcuDetails(ecu, EcuMatchKind.RequestAndResponse, exact[0], Array.Empty<EcuSearchHit>());
        }

        var pool = exact.Count > 1 ? exact : sameResponse;
        return pool.Count switch
        {
            0 => new DiscoveredEcuDetails(ecu, EcuMatchKind.None, null, Array.Empty<EcuSearchHit>()),
            1 => new DiscoveredEcuDetails(ecu, EcuMatchKind.ResponseOnly, pool[0], Array.Empty<EcuSearchHit>()),
            _ => new DiscoveredEcuDetails(ecu, EcuMatchKind.Ambiguous, null, pool),
        };
    }
}
