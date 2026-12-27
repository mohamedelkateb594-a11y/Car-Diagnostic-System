using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Contracts;

namespace Diagnostic.Core;

public enum ServiceAuditStage
{
    /// <summary>Stopped by a guard or a failed precondition check; the change was not sent.</summary>
    Refused,

    /// <summary>Written before the request is handed to the adapter.</summary>
    Requested,

    /// <summary>The result of a requested operation.</summary>
    Completed,
}

/// <summary>
/// One step of a service function that changes the vehicle. It holds no VIN, no trouble codes and no user data.
/// </summary>
public sealed record ServiceAuditEntry(
    Guid OperationId,
    DateTimeOffset TimestampUtc,
    string Function,
    ServiceAuditStage Stage,
    string? AdapterId,
    bool IsSimulated,
    OperationStatus? Status,
    string? ErrorCode);

public interface IServiceAuditLog
{
    /// <summary>Stores the entry or throws. A caller must not send a change it could not record.</summary>
    void Record(ServiceAuditEntry entry);
}

/// <summary>The newest entries, kept in memory only: they are lost when the program ends. Thread-safe.</summary>
public sealed class InMemoryServiceAuditLog : IServiceAuditLog
{
    private const int Capacity = 500;
    private readonly object _gate = new();
    private readonly Queue<ServiceAuditEntry> _entries = new();

    public void Record(ServiceAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > Capacity)
            {
                _entries.Dequeue();
            }
        }
    }

    public IReadOnlyList<ServiceAuditEntry> Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }
}

public sealed record ServiceAuditContent(IReadOnlyList<ServiceAuditEntry> Entries, int DamagedLines);

/// <summary>
/// Appends one JSON object per line and flushes it to disk. Thread-safe within one instance; do not share a file
/// between processes. The file is not signed, so it does not prove that nobody edited it.
/// </summary>
public sealed class FileServiceAuditLog : IServiceAuditLog
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    private readonly object _gate = new();
    private readonly string _path;

    public FileServiceAuditLog(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public void Record(ServiceAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry, Json) + "\n");
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using var file = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);

            // A line cut short earlier (power loss) must not swallow this one.
            if (file.Length > 0)
            {
                file.Seek(-1, SeekOrigin.End);
                if (file.ReadByte() != '\n')
                {
                    file.WriteByte((byte)'\n');
                }
            }

            file.Seek(0, SeekOrigin.End);
            file.Write(line);
            file.Flush(flushToDisk: true);
        }
    }

    /// <summary>A missing file is empty. Unreadable lines are counted, never silently dropped.</summary>
    public ServiceAuditContent Read()
    {
        var entries = new List<ServiceAuditEntry>();
        var damaged = 0;
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                return new ServiceAuditContent(entries, 0);
            }

            foreach (var line in File.ReadLines(_path))
            {
                var entry = Parse(line);
                if (entry is null)
                {
                    damaged++;
                }
                else
                {
                    entries.Add(entry);
                }
            }
        }

        return new ServiceAuditContent(entries, damaged);
    }

    private static ServiceAuditEntry? Parse(string line)
    {
        try
        {
            var entry = JsonSerializer.Deserialize<ServiceAuditEntry>(line, Json);
            return entry is null || entry.OperationId == Guid.Empty || string.IsNullOrEmpty(entry.Function)
                ? null
                : entry;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Plain text report of audit entries, one line per operation.</summary>
public static class ServiceAuditReport
{
    public static string Format(IReadOnlyList<ServiceAuditEntry> entries, int damagedLines = 0)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var text = new StringBuilder("Service function audit\n");
        if (entries.Count == 0)
        {
            text.Append("No operations recorded.\n");
        }

        foreach (var operation in entries.GroupBy(entry => entry.OperationId))
        {
            var last = operation.LastOrDefault(e => e.Stage != ServiceAuditStage.Requested) ?? operation.First();
            text.Append(CultureInfo.InvariantCulture, $"{operation.First().TimestampUtc.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z ")
                .Append(last.Function)
                .Append(" adapter=")
                .Append(last.AdapterId ?? "none")
                .Append(last.IsSimulated ? " SIMULATED" : string.Empty)
                .Append(": ")
                .Append(Outcome(last))
                .Append('\n');
        }

        if (damagedLines > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"WARNING: {damagedLines} damaged line(s) in the log.\n");
        }

        return text.ToString();
    }

    private static string Outcome(ServiceAuditEntry entry) => entry.Stage switch
    {
        ServiceAuditStage.Refused => $"refused, clear not sent ({entry.ErrorCode})",
        ServiceAuditStage.Requested => "no outcome recorded; the vehicle may have changed",
        _ => entry.Status switch
        {
            OperationStatus.Success => "accepted by the ECU",
            OperationStatus.NotConnected => "not connected",
            OperationStatus.Timeout or OperationStatus.Cancelled or OperationStatus.TransportError
                or OperationStatus.InvalidResponse =>
                $"unknown ({entry.Status}); the vehicle may have changed",
            _ => $"not done ({entry.Status}, {entry.ErrorCode})",
        },
    };
}
