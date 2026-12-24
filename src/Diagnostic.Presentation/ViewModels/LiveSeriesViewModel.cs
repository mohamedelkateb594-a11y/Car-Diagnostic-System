using System.Collections.ObjectModel;
using System.Globalization;
using Contracts;
using Diagnostic.Presentation.Mvvm;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>One reading kept in the history of a live parameter, with the time the engine reported.</summary>
public sealed record LiveSample(DateTimeOffset TimestampUtc, double Value, bool IsSimulated);

/// <summary>History of one live parameter, bounded so a long session cannot grow without limit.</summary>
public sealed class LiveSeriesViewModel : ObservableObject
{
    public const int MaxPoints = 120;

    private readonly List<LiveSample> _samples = new();
    private string _latestText = string.Empty;
    private string _minimumText = string.Empty;
    private string _maximumText = string.Empty;
    private string _averageText = string.Empty;
    private bool _isSimulated;

    public LiveSeriesViewModel(string parameterId, string name, string unit)
    {
        ParameterId = parameterId;
        Name = name;
        Unit = unit;
    }

    public string ParameterId { get; }

    public string Name { get; }

    public string Unit { get; }

    public ObservableCollection<double> Values { get; } = new();

    /// <summary>The same readings as <see cref="Values"/>, with their timestamps and simulation flag (used by the CSV export).</summary>
    public IReadOnlyList<LiveSample> Samples => _samples;

    public string LatestText
    {
        get => _latestText;
        private set => SetProperty(ref _latestText, value);
    }

    /// <summary>Lowest of the kept readings (the last <see cref="MaxPoints"/>), like the two below.</summary>
    public string MinimumText
    {
        get => _minimumText;
        private set => SetProperty(ref _minimumText, value);
    }

    public string MaximumText
    {
        get => _maximumText;
        private set => SetProperty(ref _maximumText, value);
    }

    public string AverageText
    {
        get => _averageText;
        private set => SetProperty(ref _averageText, value);
    }

    public bool IsSimulated
    {
        get => _isSimulated;
        private set => SetProperty(ref _isSimulated, value);
    }

    public void Add(LiveDataPoint point)
    {
        Values.Add(point.Value);
        _samples.Add(new LiveSample(point.TimestampUtc, point.Value, point.IsSimulated));
        while (Values.Count > MaxPoints)
        {
            Values.RemoveAt(0);
        }

        while (_samples.Count > MaxPoints)
        {
            _samples.RemoveAt(0);
        }

        LatestText = Format(point.Value);
        MinimumText = Format(_samples.Min(sample => sample.Value));
        MaximumText = Format(_samples.Max(sample => sample.Value));
        AverageText = Format(_samples.Average(sample => sample.Value));
        IsSimulated = point.IsSimulated;
    }

    private string Format(double value) => $"{value.ToString("0.##", CultureInfo.CurrentCulture)} {Unit}";
}
