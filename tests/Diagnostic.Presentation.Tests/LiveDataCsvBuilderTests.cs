using Contracts;
using Diagnostic.Presentation.Services;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class LiveDataCsvBuilderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    private static LiveSeriesViewModel SeriesOf(string id, string name, string unit, params (int Seconds, double Value, bool Sim)[] samples)
    {
        var series = new LiveSeriesViewModel(id, name, unit);
        foreach (var (seconds, value, sim) in samples)
        {
            series.Add(new LiveDataPoint(id, name, value, unit, T0.AddSeconds(seconds), sim));
        }

        return series;
    }

    [Fact]
    public void NoSeries_GivesOnlyTheHeader()
        => Assert.Equal("timestamp_utc,parameter_id,name,value,unit,simulated\r\n", LiveDataCsvBuilder.Build(Array.Empty<LiveSeriesViewModel>()));

    [Fact]
    public void Rows_AreOrderedByTime_ThenByParameter()
    {
        var rpm = SeriesOf("rpm", "Engine speed", "rpm", (0, 800, false), (2, 900, false));
        var temp = SeriesOf("coolant", "Coolant", "C", (0, 85.5, false), (1, 86, false));

        var lines = LiveDataCsvBuilder.Build(new[] { rpm, temp }).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(
            new[]
            {
                "timestamp_utc,parameter_id,name,value,unit,simulated",
                "2026-12-01T08:30:00.000Z,coolant,Coolant,85.5,C,false",
                "2026-12-01T08:30:00.000Z,rpm,Engine speed,800,rpm,false",
                "2026-12-01T08:30:01.000Z,coolant,Coolant,86,C,false",
                "2026-12-01T08:30:02.000Z,rpm,Engine speed,900,rpm,false",
            },
            lines);
    }

    [Fact]
    public void SimulatedReadings_AreMarkedInTheFile()
    {
        var series = SeriesOf("rpm", "Engine speed", "rpm", (0, 800, true), (1, 810, false));

        var csv = LiveDataCsvBuilder.Build(new[] { series });

        Assert.Contains(",rpm,true\r\n", csv);
        Assert.Contains(",rpm,false\r\n", csv);
    }

    [Fact]
    public void Numbers_UseTheInvariantCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-EG");
        try
        {
            var csv = LiveDataCsvBuilder.Build(new[] { SeriesOf("t", "Temp", "C", (0, 12.75, false)) });

            Assert.Contains(",12.75,", csv);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void TextWithSeparatorsOrQuotes_IsQuoted()
    {
        var series = SeriesOf("p1", "Speed, \"vehicle\"", "km/h", (0, 50, false));

        Assert.Contains(",\"Speed, \"\"vehicle\"\"\",", LiveDataCsvBuilder.Build(new[] { series }));
    }

    [Fact]
    public void TextThatASpreadsheetWouldReadAsAFormula_GetsALeadingApostrophe()
    {
        var series = SeriesOf("=cmd", "+sum", "@x", (0, 1, false));

        Assert.Contains(",'=cmd,'+sum,1,'@x,", LiveDataCsvBuilder.Build(new[] { series }));
    }

    [Fact]
    public void ANegativeValue_StaysANumber()
    {
        var series = SeriesOf("t", "Temp", "C", (0, -7.5, false));

        Assert.Contains(",-7.5,", LiveDataCsvBuilder.Build(new[] { series }));
    }

    [Fact]
    public void ArabicNames_AreKeptAsTheyAre()
    {
        var series = SeriesOf("rpm", "سرعة المحرك", "rpm", (0, 800, false));

        Assert.Contains("سرعة المحرك", LiveDataCsvBuilder.Build(new[] { series }));
    }

    [Fact]
    public void TheSeriesHistory_KeepsTimestampsAndIsBounded()
    {
        var series = new LiveSeriesViewModel("rpm", "Engine speed", "rpm");
        for (var i = 0; i < LiveSeriesViewModel.MaxPoints + 3; i++)
        {
            series.Add(new LiveDataPoint("rpm", "Engine speed", i, "rpm", T0.AddSeconds(i), false));
        }

        Assert.Equal(LiveSeriesViewModel.MaxPoints, series.Samples.Count);
        Assert.Equal(series.Values.Count, series.Samples.Count);
        Assert.Equal(3, series.Samples[0].Value);
        Assert.Equal(T0.AddSeconds(3), series.Samples[0].TimestampUtc);
    }
}
