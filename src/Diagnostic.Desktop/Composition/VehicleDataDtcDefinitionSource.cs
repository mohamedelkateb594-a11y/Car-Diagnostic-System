using Diagnostic.Core;
using VehicleData;
using DtcDefinition = Diagnostic.Core.DtcDefinition;

namespace Diagnostic.Desktop.Composition;

/// <summary>
/// Supplies trouble code definitions to the engine's description service from the vehicle definition data
/// (Developer B, via <see cref="VehicleDataService"/>). Only a GENERIC code whose data source was cross-checked or
/// better is returned, the same rule as Developer A's JSON source. Everything else (an unknown code, a malformed
/// code, a manufacturer-specific entry, a source that is only "standard" or sample data, data that did not load)
/// is null, so the screen shows "no definition" rather than an unconfirmed description.
/// </summary>
public sealed class VehicleDataDtcDefinitionSource : IDtcDefinitionSource
{
    private readonly VehicleDataService _data;

    public VehicleDataDtcDefinitionSource(VehicleDataService data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
    }

    public async ValueTask<DtcDefinition?> FindGenericAsync(string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(code);

        // The reader is null when the definition data did not load: nothing is known, nothing is invented.
        var reader = _data.Reader;
        if (reader is null)
        {
            return null;
        }

        var record = await reader.FindDtcAsync(code, null, ct).ConfigureAwait(false);
        if (record is null || string.IsNullOrWhiteSpace(record.Description) || string.IsNullOrWhiteSpace(record.SourceId))
        {
            return null;
        }

        var source = await reader.GetSourceAsync(record.SourceId, ct).ConfigureAwait(false);
        if (source is null
            || source.Verification is not (VerificationLevel.CrossChecked
                or VerificationLevel.Official
                or VerificationLevel.Verified))
        {
            return null;
        }

        return new DtcDefinition(record.Description, record.SourceId);
    }
}
