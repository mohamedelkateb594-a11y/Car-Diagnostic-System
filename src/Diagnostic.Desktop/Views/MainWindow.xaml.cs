using System.Windows;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(ReferenceVehicleViewModel referenceVehicle)
        : this()
    {
        ReferenceBar.DataContext = referenceVehicle;
    }
}
