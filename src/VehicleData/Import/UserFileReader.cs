using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace VehicleData.Import;

/// <summary>
/// Reads a user file into the existing vehicle-definition payload. Archives are only read in memory: nothing is
/// extracted by entry name. Formats and limits: docs/vehicle-data/IMPORT.md.
/// </summary>
public static class UserFileReader
{
    public const int SchemaVersion = 1;
    public const string CsvFormatName = "cardiag-vehicle-csv";
    public const long MaxFileBytes = VehicleDefinitionLoader.MaxFileBytes;
    public const int MaxUnpackedBytes = 32 * 1024 * 1024;
    public const int MaxZipEntries = 64;
    public const int MaxRows = 20000;

    public static readonly IReadOnlyList<string> PackageFileNames = new[]
    {
        "vehicle-definitions.json", "manifest.json", "manifest.sig", "keyset.json", "keyset.sig",
    };

    /// <summary>Table name and its columns, shared by the XLSX and CSV formats and by the templates.</summary>
    public static readonly IReadOnlyList<(string Name, string[] Columns)> Tables = new (string, string[])[]
    {
        ("sources", new[] { "key", "name", "url", "license", "license_url", "retrieved_at", "verification", "notes" }),
        ("manufacturers", new[] { "name", "country", "source" }),
        ("models", new[] { "manufacturer", "name", "generation", "source" }),
        ("variants", new[]
        {
            "manufacturer", "model", "generation", "year_from", "year_to", "engine_code", "engine_desc",
            "displacement_cc", "fuel", "market", "source",
        }),
        ("dtcs", new[] { "code", "description", "is_generic", "source" }),
    };

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static ImportDocument Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new ImportException("IMPORT_NOT_FOUND", "The file was not found.");
            if (info.Length > MaxFileBytes) throw new ImportException("IMPORT_TOO_LARGE", "The file is larger than 16 MB.");
            var bytes = File.ReadAllBytes(path);
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var name = info.Name;

            if (bytes.Length > 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K')
                return ReadZip(bytes, name, sha);

            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new ImportException("IMPORT_UNSUPPORTED_FORMAT", "Supported: .json, .xlsx, CSV .zip and .carpkg.");

            return new ImportDocument(ImportFormat.Json, name, sha, ParseObject(bytes), null);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or JsonException or DecoderFallbackException
            or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new ImportException("IMPORT_MALFORMED", "The file is damaged or not in the expected format: " + ex.Message, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImportException("IMPORT_IO_ERROR", ex.Message, ex);
        }
    }

    internal static JsonObject ParseObject(byte[] bytes)
    {
        ReadOnlySpan<byte> body = bytes;
        if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF) body = body[3..];
        return JsonNode.Parse(body) as JsonObject
            ?? throw new ImportException("IMPORT_MALFORMED", "The JSON root must be an object.");
    }

    private static ImportDocument ReadZip(byte[] bytes, string name, string sha)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxZipEntries) throw new ImportException("IMPORT_TOO_LARGE", "Too many files in the archive.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (!entries.TryAdd(entry.FullName, entry))
                throw new ImportException("IMPORT_ZIP_ENTRY", "Duplicate archive entry: " + entry.FullName);
        }

        var budget = MaxUnpackedBytes;
        byte[] Bytes(string entryName)
        {
            if (!entries.TryGetValue(entryName, out var entry))
                throw new ImportException("IMPORT_MISSING_PART", "Missing from the archive: " + entryName);
            using var input = entry.Open();
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            // The size declared in the archive is not trusted: count what is actually unpacked.
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                budget -= read;
                if (budget < 0) throw new ImportException("IMPORT_TOO_LARGE", "The unpacked content is too large.");
                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }

        if (name.EndsWith(".carpkg", StringComparison.OrdinalIgnoreCase))
        {
            RequireOnly(entries.Keys, PackageFileNames);
            var files = PackageFileNames.ToDictionary(n => n, Bytes, StringComparer.Ordinal);
            return new ImportDocument(ImportFormat.SignedPackage, name, sha, null, files);
        }

        if (entries.ContainsKey("xl/workbook.xml"))
            return new ImportDocument(ImportFormat.Xlsx, name, sha, Build(ReadWorkbook(entries, Bytes)), null);

        if (entries.ContainsKey("manifest.json"))
            return new ImportDocument(ImportFormat.CsvZip, name, sha, Build(ReadCsvBundle(entries.Keys, Bytes)), null);

        throw new ImportException("IMPORT_UNSUPPORTED_FORMAT", "The archive is not an XLSX workbook, CSV bundle or .carpkg.");
    }

    private static void RequireOnly(IEnumerable<string> names, IReadOnlyCollection<string> allowed)
    {
        foreach (var n in names)
            if (!allowed.Contains(n))
                throw new ImportException("IMPORT_ZIP_ENTRY", "Unexpected archive entry: " + n);
    }

    private static Dictionary<string, List<string[]>> ReadCsvBundle(IEnumerable<string> names, Func<string, byte[]> bytes)
    {
        RequireOnly(names, Tables.Select(t => t.Name + ".csv").Append("manifest.json").ToList());
        var manifest = ParseObject(bytes("manifest.json"));
        if (manifest["format"]?.GetValue<string>() != CsvFormatName || manifest["schema_version"]?.GetValue<int>() != SchemaVersion)
            throw new ImportException("IMPORT_SCHEMA_UNSUPPORTED", $"Expected {CsvFormatName} schema_version {SchemaVersion}.");
        var listed = (manifest["files"] as JsonArray)?.Select(f => f?.GetValue<string>() ?? string.Empty).ToList()
            ?? throw new ImportException("IMPORT_MALFORMED", "manifest.json needs a files list.");
        RequireOnly(listed, Tables.Select(t => t.Name + ".csv").ToList());
        RequireOnly(names.Where(n => n != "manifest.json"), listed);

        var strict = new UTF8Encoding(false, true);
        return listed.Distinct().ToDictionary(
            f => f[..^4], f => ParseCsv(strict.GetString(bytes(f)).TrimStart('\uFEFF')), StringComparer.Ordinal);
    }

    internal static List<string[]> ParseCsv(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                cell.Clear();
                rows.Add(row.ToArray());
                row.Clear();
                if (rows.Count > MaxRows + 1) throw new ImportException("IMPORT_TOO_LARGE", "Too many rows.");
            }
            else cell.Append(c);
        }

        if (quoted) throw new ImportException("IMPORT_MALFORMED", "Unclosed quote in a CSV file.");
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
        return rows;
    }

    private static XDocument Xml(byte[] bytes)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
        return XDocument.Load(reader);
    }

    private static string RichText(XElement element) =>
        string.Concat(element.Descendants(Main + "t").Where(t => t.Parent?.Name != Main + "rPh").Select(t => t.Value));

    private static Dictionary<string, List<string[]>> ReadWorkbook(
        Dictionary<string, ZipArchiveEntry> entries, Func<string, byte[]> bytes)
    {
        var shared = entries.ContainsKey("xl/sharedStrings.xml")
            ? Xml(bytes("xl/sharedStrings.xml")).Root!.Elements(Main + "si").Select(RichText).ToList()
            : new List<string>();
        var targets = Xml(bytes("xl/_rels/workbook.xml.rels")).Root!.Elements()
            .ToDictionary(r => (string)r.Attribute("Id")!, r => (string)r.Attribute("Target")!);

        var result = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
        foreach (var sheet in Xml(bytes("xl/workbook.xml")).Descendants(Main + "sheet"))
        {
            var name = ((string)sheet.Attribute("name")!).ToLowerInvariant();
            if (name != "manifest" && Tables.All(t => t.Name != name))
                throw new ImportException("IMPORT_UNKNOWN_SHEET", "Unknown sheet: " + name);
            var target = targets[(string)sheet.Attribute(Rel + "id")!];
            var part = target.StartsWith('/') ? target[1..] : "xl/" + target;
            var rows = new List<string[]>();
            foreach (var row in Xml(bytes(part)).Descendants(Main + "row"))
            {
                var cells = new List<string>();
                foreach (var c in row.Elements(Main + "c"))
                {
                    if (c.Element(Main + "f") is not null)
                        throw new ImportException("IMPORT_XLSX_FORMULA", $"Formulas are not accepted (sheet {name}).");
                    var column = Column((string?)c.Attribute("r"), cells.Count);
                    while (cells.Count < column) cells.Add(string.Empty);
                    cells.Add(CellText(c, shared));
                }

                rows.Add(cells.ToArray());
                if (rows.Count > MaxRows + 1) throw new ImportException("IMPORT_TOO_LARGE", "Too many rows.");
            }

            if (!result.TryAdd(name, rows)) throw new ImportException("IMPORT_MALFORMED", "Duplicate sheet: " + name);
        }

        var version = result.TryGetValue("manifest", out var manifest)
            ? manifest.FirstOrDefault(r => r.Length > 1 && r[0] == "schema_version")?[1]
            : null;
        if (version != SchemaVersion.ToString(CultureInfo.InvariantCulture))
            throw new ImportException("IMPORT_SCHEMA_UNSUPPORTED", $"The manifest sheet must state schema_version {SchemaVersion}.");
        result.Remove("manifest");
        return result;
    }

    private static int Column(string? reference, int next)
    {
        if (reference is null) return next;
        var column = 0;
        foreach (var c in reference.TakeWhile(char.IsAsciiLetterUpper))
        {
            column = column * 26 + (c - 'A' + 1);
            if (column > 200) throw new ImportException("IMPORT_TOO_LARGE", "Too many columns.");
        }

        return column - 1;
    }

    private static string CellText(XElement cell, List<string> shared)
    {
        var type = (string?)cell.Attribute("t");
        if (type == "inlineStr") return cell.Element(Main + "is") is { } inline ? RichText(inline) : string.Empty;
        var value = cell.Element(Main + "v")?.Value ?? string.Empty;
        if (type == "s") return shared[int.Parse(value, CultureInfo.InvariantCulture)];
        if (type is null or "n"
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && number == Math.Floor(number) && Math.Abs(number) < 1e15)
            return ((long)number).ToString(CultureInfo.InvariantCulture);
        return value;
    }

    private static JsonObject Build(Dictionary<string, List<string[]>> raw)
    {
        var tables = new Dictionary<string, List<(int Line, Dictionary<string, string> Cells)>>();
        foreach (var (name, columns) in Tables)
        {
            var list = new List<(int, Dictionary<string, string>)>();
            tables[name] = list;
            if (!raw.TryGetValue(name, out var rows) || rows.Count == 0) continue;
            var header = rows[0].Select(h => h.Trim()).ToList();
            while (header.Count > 0 && header[^1].Length == 0) header.RemoveAt(header.Count - 1);
            if (header.Count != columns.Length || header.Distinct().Count() != header.Count || !columns.All(header.Contains))
                throw new ImportException("IMPORT_COLUMNS", $"{name}: the columns must be {string.Join(", ", columns)}.");
            for (var i = 1; i < rows.Count; i++)
            {
                var values = rows[i];
                if (values.All(string.IsNullOrWhiteSpace)) continue;
                if (values.Skip(header.Count).Any(v => !string.IsNullOrWhiteSpace(v)))
                    throw new ImportException("IMPORT_COLUMNS", $"{name} row {i + 1}: more values than columns.");
                list.Add((i + 1, header.Select((h, c) => (h, v: c < values.Length ? values[c].Trim() : string.Empty))
                    .ToDictionary(p => p.h, p => p.v)));
            }
        }

        if (tables["sources"].Count == 0) throw new ImportException("IMPORT_NO_SOURCES", "A sources table with licence information is required.");

        static void Text(JsonObject o, Dictionary<string, string> r, params string[] names)
        {
            foreach (var n in names)
                if (r[n].Length > 0) o[n] = r[n];
        }

        static void Number(JsonObject o, Dictionary<string, string> r, string table, int line, string column)
        {
            if (r[column].Length == 0) return;
            if (!int.TryParse(r[column], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                throw new ImportException("IMPORT_VALUE", $"{table} row {line}: {column} must be a whole number.");
            o[column] = n;
        }

        var sources = new JsonArray();
        foreach (var (_, r) in tables["sources"])
        {
            var o = new JsonObject();
            Text(o, r, "key", "name", "url", "license", "license_url", "retrieved_at", "verification", "notes");
            // Excel stores a typed date as a day number.
            if (int.TryParse(r["retrieved_at"], out var day) && day is > 20000 and < 80000)
                o["retrieved_at"] = DateTime.FromOADate(day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            sources.Add((JsonNode)o);
        }

        var makes = new JsonArray();
        var makeByName = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var (line, r) in tables["manufacturers"])
        {
            var o = new JsonObject { ["models"] = new JsonArray() };
            Text(o, r, "name", "country", "source");
            if (!makeByName.TryAdd(r["name"], o))
                throw new ImportException("IMPORT_DUPLICATE_ROW", $"manufacturers row {line}: repeated name.");
            makes.Add((JsonNode)o);
        }

        var models = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        static string Key(string make, string model, string generation) =>
            string.Join('\u001f', make.ToUpperInvariant(), model.ToUpperInvariant(), generation);
        foreach (var (line, r) in tables["models"])
        {
            if (!makeByName.TryGetValue(r["manufacturer"], out var make))
                throw new ImportException("IMPORT_ORPHAN_ROW", $"models row {line}: unknown manufacturer.");
            var o = new JsonObject { ["variants"] = new JsonArray() };
            Text(o, r, "name", "generation", "source");
            if (!models.TryAdd(Key(r["manufacturer"], r["name"], r["generation"]), o))
                throw new ImportException("IMPORT_DUPLICATE_ROW", $"models row {line}: repeated model.");
            make["models"]!.AsArray().Add((JsonNode)o);
        }

        foreach (var (line, r) in tables["variants"])
        {
            if (!models.TryGetValue(Key(r["manufacturer"], r["model"], r["generation"]), out var model))
                throw new ImportException("IMPORT_ORPHAN_ROW", $"variants row {line}: unknown manufacturer, model and generation.");
            var o = new JsonObject();
            Text(o, r, "engine_code", "engine_desc", "fuel", "market", "source");
            Number(o, r, "variants", line, "year_from");
            Number(o, r, "variants", line, "year_to");
            Number(o, r, "variants", line, "displacement_cc");
            model["variants"]!.AsArray().Add((JsonNode)o);
        }

        var dtcs = new JsonArray();
        foreach (var (line, r) in tables["dtcs"])
        {
            var o = new JsonObject();
            Text(o, r, "code", "description", "source");
            o["is_generic"] = r["is_generic"].ToLowerInvariant() switch
            {
                "" or "true" or "1" => true,
                "false" or "0" => false,
                _ => throw new ImportException("IMPORT_VALUE", $"dtcs row {line}: is_generic must be true or false."),
            };
            dtcs.Add((JsonNode)o);
        }

        return new JsonObject { ["sources"] = sources, ["manufacturers"] = makes, ["dtcs"] = dtcs };
    }
}
