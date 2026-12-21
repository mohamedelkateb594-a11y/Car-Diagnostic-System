using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core;

/// <summary>
/// Reads the VIN (service 09 PID 02) from the generic ECU or from one readable discovered ECU. Not part of the
/// shared contracts: <see cref="IDiagnosticService.ReadVehicleIdentityAsync"/> keeps reading through the generic
/// ECU only. Read-only.
/// </summary>
/// <remarks>
/// Not every ECU holds the VIN; one that does not answers with a negative response, which is never success. The
/// VIN is personal data and is never copied into a message.
/// </remarks>
public sealed class EcuVinReader
{
    private readonly VciConnectionManager _connection;

    public EcuVinReader(VciConnectionManager connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
    }

    /// <param name="ecuId"><see cref="DiagnosticService.Obd2EcuId"/> or the id of a readable discovered ECU.</param>
    public Task<OperationResult<string>> ReadAsync(string ecuId, CancellationToken ct) =>
        EcuExchange.ExchangeAsync(_connection, ecuId, Obd2Request.Vin(), Obd2Parser.ParseVin, ct);
}
