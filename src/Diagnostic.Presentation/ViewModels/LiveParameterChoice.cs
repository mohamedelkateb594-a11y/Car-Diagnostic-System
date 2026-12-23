using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Services;

namespace Diagnostic.Presentation.ViewModels;

public sealed class LiveParameterChoice : ObservableObject
{
    private readonly Action _changed;
    private bool _isSelected;

    public LiveParameterChoice(LiveParameterInfo info, Action changed, bool isSelected = false)
    {
        Info = info;
        _changed = changed;
        _isSelected = isSelected;
    }

    public LiveParameterInfo Info { get; }

    public string Text => string.IsNullOrWhiteSpace(Info.Unit) ? Info.Name : $"{Info.Name} ({Info.Unit})";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _changed();
            }
        }
    }
}
