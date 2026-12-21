using Contracts;
using Diagnostic.Presentation.Services;

namespace Diagnostic.Presentation.Tests;

public class DtcCsvBuilderTests
{
    private static EcuScanResult Ecu(string id, string name, params DtcRecord[] dtcs)
        => new(id, name, default, dtcs, null);

    private static DtcRecord Dtc(string code, string? description, string? status, bool stored, bool pending)
        => new(code, description, status, "ecu", null, stored, pending);

    private const string Header = "ecu_id,ecu_name,code,description,stored,pending,status,simulated\r\n";

    [Fact]
    public void NoCodes_GivesOnlyTheHeader()
        => Assert.Equal(Header, DtcCsvBuilder.Build(new[] { Ecu("7E0", "Engine") }, false));

    [Fact]
    public void OneRowPerCode_InScanOrder()
    {
        var scan = new[]
        {
            Ecu("7E0", "Engine", Dtc("P0300", "Misfire", "0x2F", true, false), Dtc("P0171", "Lean", null, false, true)),
            Ecu("7E1", "Transmission", Dtc("P0700", null, null, true, true)),
        };

        var lines = DtcCsvBuilder.Build(scan, false).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(
            new[]
            {
                Header.TrimEnd(),
                "7E0,Engine,P0300,Misfire,true,false,0x2F,false",
                "7E0,Engine,P0171,Lean,false,true,,false",
                "7E1,Transmission,P0700,,true,true,,false",
            },
            lines);
    }

    [Fact]
    public void AMissingDescriptionOrStatus_IsAnEmptyCell_NotInventedText()
    {
        var csv = DtcCsvBuilder.Build(new[] { Ecu("7E0", "Engine", Dtc("P0001", null, null, true, false)) }, false);

        Assert.Contains("7E0,Engine,P0001,,true,false,,false\r\n", csv);
    }

    [Fact]
    public void ASimulatedSession_IsMarkedOnEveryRow()
    {
        var scan = new[] { Ecu("7E0", "Engine", Dtc("P0001", "A", null, true, false), Dtc("P0002", "B", null, true, false)) };

        var rows = DtcCsvBuilder.Build(scan, true).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(",true", row));
    }

    [Fact]
    public void Text_IsQuotedAndGuardedAgainstFormulas()
    {
        var csv = DtcCsvBuilder.Build(new[] { Ecu("7E0", "Engine, main", Dtc("P0001", "=HYPERLINK(\"x\")", null, true, false)) }, false);

        Assert.Contains("\"Engine, main\"", csv);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", csv);
    }

    [Fact]
    public void ArabicDescriptions_AreKeptAsTheyAre()
    {
        var csv = DtcCsvBuilder.Build(new[] { Ecu("7E0", "المحرك", Dtc("P0300", "خلل في الإشعال", null, true, false)) }, false);

        Assert.Contains("7E0,المحرك,P0300,خلل في الإشعال,", csv);
    }
}
