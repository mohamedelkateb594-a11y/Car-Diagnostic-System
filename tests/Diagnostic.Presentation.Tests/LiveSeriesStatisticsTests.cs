using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class LiveSeriesStatisticsTests
{
    // TEST DATA only.
    private static void Add(LiveSeriesViewModel series, double value)
        => series.Add(new LiveDataPoint("p", "P", value, "V", DateTimeOffset.UnixEpoch, true));

    [Fact]
    public void MinimumMaximumAndAverage_FollowTheReadings()
    {
        var series = new LiveSeriesViewModel("p", "P", "V");
        Assert.Equal(string.Empty, series.MinimumText);

        Add(series, 12);
        Add(series, 14);
        Add(series, 10);

        Assert.Equal("10 V", series.MinimumText);
        Assert.Equal("14 V", series.MaximumText);
        Assert.Equal("12 V", series.AverageText);
    }

    [Fact]
    public void ReadingsThatLeftTheHistory_NoLongerCount()
    {
        var series = new LiveSeriesViewModel("p", "P", "V");
        Add(series, 100);
        for (var i = 0; i < LiveSeriesViewModel.MaxPoints; i++)
        {
            Add(series, 5);
        }

        Assert.Equal("5 V", series.MaximumText);
        Assert.Equal("5 V", series.AverageText);
    }
}
