using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.Json;

namespace VehicleData.Import;

/// <summary>Downloadable templates. The example rows are invented and must be replaced by the user.</summary>
public static class ImportTemplates
{
    private static readonly Dictionary<string, string[]> Examples = new()
    {
        ["sources"] = new[] { "my-source", "My workshop records", "", "Describe the licence or your right to use", "", "2026-01-31", "sample_unverified", "Invented example" },
        ["manufacturers"] = new[] { "ExampleMake", "", "my-source" },
        ["models"] = new[] { "ExampleMake", "ExampleModel", "G1", "my-source" },
        ["variants"] = new[] { "ExampleMake", "ExampleModel", "G1", "2018", "2020", "EX16", "1.6 example", "1600", "petrol", "", "my-source" },
        ["dtcs"] = new[] { "P1999", "Invented example description", "false", "my-source" },
    };

    public static byte[] Json()
    {
        Dictionary<string, object> Row(string table) => UserFileReader.Tables.First(t => t.Name == table).Columns
            .Select((c, i) => (c, v: Examples[table][i]))
            .Where(p => p.v.Length > 0 && p.c != "manufacturer" && p.c != "model" && !(table == "variants" && p.c == "generation"))
            .ToDictionary(p => p.c, p => p.c is "year_from" or "year_to" or "displacement_cc"
                ? int.Parse(p.v, System.Globalization.CultureInfo.InvariantCulture)
                : p.c == "is_generic" ? (object)false : p.v);

        var model = Row("models");
        model["variants"] = new[] { Row("variants") };
        var make = Row("manufacturers");
        make["models"] = new[] { model };
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["meta"] = new Dictionary<string, object> { ["format_version"] = 1 },
            ["sources"] = new[] { Row("sources") },
            ["manufacturers"] = new[] { make },
            ["dtcs"] = new[] { Row("dtcs") },
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    public static byte[] CsvZip()
    {
        static string Line(IEnumerable<string> cells) => string.Join(',', cells.Select(c => "\"" + c.Replace("\"", "\"\"") + "\"")) + "\r\n";
        var files = UserFileReader.Tables.ToDictionary(t => t.Name + ".csv", t => Line(t.Columns) + Line(Examples[t.Name]));
        files["manifest.json"] = JsonSerializer.Serialize(new
        {
            format = UserFileReader.CsvFormatName,
            schema_version = UserFileReader.SchemaVersion,
            files = UserFileReader.Tables.Select(t => t.Name + ".csv"),
        });
        return Zip(files);
    }

    public static byte[] Xlsx()
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string package = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string type = "application/vnd.openxmlformats-officedocument.spreadsheetml";
        var sheets = new List<(string Name, string[][] Rows)>
        {
            ("manifest", new[] { new[] { "key", "value" }, new[] { "schema_version", "1" } }),
        };
        sheets.AddRange(UserFileReader.Tables.Select(t => (t.Name, new[] { t.Columns, Examples[t.Name] })));

        static string Row(string[] cells) => "<row>" + string.Concat(cells.Select(
            c => "<c t=\"inlineStr\"><is><t>" + SecurityElement.Escape(c) + "</t></is></c>")) + "</row>";

        var files = new Dictionary<string, string>
        {
            ["[Content_Types].xml"] = "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + $"<Override PartName=\"/xl/workbook.xml\" ContentType=\"{type}.sheet.main+xml\"/>"
                + string.Concat(sheets.Select((_, i) => $"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"{type}.worksheet+xml\"/>"))
                + "</Types>",
            ["_rels/.rels"] = $"<Relationships xmlns=\"{package}\"><Relationship Id=\"rId1\" Type=\"{rel}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>",
            ["xl/workbook.xml"] = $"<workbook xmlns=\"{main}\" xmlns:r=\"{rel}\"><sheets>"
                + string.Concat(sheets.Select((s, i) => $"<sheet name=\"{s.Name}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>"))
                + "</sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"{package}\">"
                + string.Concat(sheets.Select((_, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{rel}/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>"))
                + "</Relationships>",
        };
        for (var i = 0; i < sheets.Count; i++)
            files[$"xl/worksheets/sheet{i + 1}.xml"] =
                $"<worksheet xmlns=\"{main}\"><sheetData>{string.Concat(sheets[i].Rows.Select(Row))}</sheetData></worksheet>";
        return Zip(files);
    }

    private static byte[] Zip(Dictionary<string, string> files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }

        return stream.ToArray();
    }
}
