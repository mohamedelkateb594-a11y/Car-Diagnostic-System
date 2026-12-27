using System.IO.Compression;
using System.Text;
using VehicleData.Import;
using Xunit;

namespace VehicleData.Tests;

/// <summary>Negative XLSX and CSV cases, made by damaging one part of a valid template.</summary>
public sealed class VehicleImportTableTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vd-tables-" + Guid.NewGuid().ToString("N"));

    public VehicleImportTableTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static byte[] Change(byte[] zipBytes, string entryName, string oldText, string newText)
    {
        var stream = new MemoryStream();
        stream.Write(zipBytes);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry(entryName)!;
            string text;
            using (var reader = new StreamReader(entry.Open()))
                text = reader.ReadToEnd();
            Assert.Contains(oldText, text);
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entryName).Open(), new UTF8Encoding(false));
            writer.Write(text.Replace(oldText, newText));
        }

        return stream.ToArray();
    }

    private string Code(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return Assert.Throws<ImportException>(() => UserFileReader.Read(path)).Code;
    }

    [Theory]
    // Sheet 1 is the manifest; sheet 5 is the variants table.
    [InlineData("xl/worksheets/sheet1.xml", "<t>1</t>", "<t>9</t>", "IMPORT_SCHEMA_UNSUPPORTED")]
    [InlineData("xl/worksheets/sheet5.xml", "<t>year_from</t>", "<t>year</t>", "IMPORT_COLUMNS")]
    [InlineData("xl/worksheets/sheet5.xml", "<t>2018</t>", "<t>soon</t>", "IMPORT_VALUE")]
    [InlineData("xl/worksheets/sheet5.xml", "<t>ExampleModel</t>", "<t>Missing</t>", "IMPORT_ORPHAN_ROW")]
    [InlineData("xl/worksheets/sheet5.xml", "<sheetData>", "<sheetData><row><c><f>1+1</f></c></row>", "IMPORT_XLSX_FORMULA")]
    public void Bad_workbook_is_refused(string entry, string oldText, string newText, string code) =>
        Assert.Equal(code, Code("bad.xlsx", Change(ImportTemplates.Xlsx(), entry, oldText, newText)));

    [Theory]
    [InlineData("manifest.json", "\"schema_version\":1", "\"schema_version\":9", "IMPORT_SCHEMA_UNSUPPORTED")]
    [InlineData("variants.csv", "\"year_from\"", "\"year\"", "IMPORT_COLUMNS")]
    [InlineData("variants.csv", "\"2018\"", "\"soon\"", "IMPORT_VALUE")]
    [InlineData("variants.csv", "\"ExampleModel\"", "\"Missing\"", "IMPORT_ORPHAN_ROW")]
    [InlineData("dtcs.csv", "\"false\"", "\"maybe\"", "IMPORT_VALUE")]
    public void Bad_csv_bundle_is_refused(string entry, string oldText, string newText, string code) =>
        Assert.Equal(code, Code("bad.zip", Change(ImportTemplates.CsvZip(), entry, oldText, newText)));
}
