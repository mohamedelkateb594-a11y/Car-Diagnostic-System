using System.Windows;
using System.Windows.Controls;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Desktop.Views;

public partial class EcuInfoView : UserControl
{
    public EcuInfoView()
    {
        InitializeComponent();
    }

    // The make / model / year / engine lists are read from the definition data the first time the screen is shown
    // (and again when the earlier load did not succeed). The command reports its own state; nothing is shown
    // from anywhere else.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is EcuInfoViewModel { NeedsSelectionLoad: true } viewModel
            && viewModel.LoadSelectionCommand.CanExecute(null))
        {
            viewModel.LoadSelectionCommand.Execute(null);
        }
    }
}
