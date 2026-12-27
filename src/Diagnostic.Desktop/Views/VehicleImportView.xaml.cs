using System.IO;
using System.Windows;
using System.Windows.Controls;
using Diagnostic.Desktop.Services;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Win32;
using VehicleData.Import;

namespace Diagnostic.Desktop.Views;

/// <summary>Only the parts that need WPF: file dialogs and drag-and-drop.</summary>
public partial class VehicleImportView : UserControl
{
    public VehicleImportView()
    {
        InitializeComponent();
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Vehicle data|*.json;*.xlsx;*.zip;*.carpkg" };
        if (dialog.ShowDialog() == true && DataContext is VehicleImportViewModel viewModel)
        {
            await viewModel.LoadFileAsync(dialog.FileName);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DataContext is VehicleImportViewModel viewModel)
        {
            await viewModel.LoadDroppedAsync(e.Data.GetData(DataFormats.FileDrop) as string[]);
        }
    }

    private void OnTemplate(object sender, RoutedEventArgs e)
    {
        var kind = (sender as Button)?.Tag as string ?? "json";
        var dialog = new SaveFileDialog { FileName = $"vehicle-template.{kind}", Filter = $"*.{kind}|*.{kind}" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var bytes = kind switch
        {
            "json" => ImportTemplates.Json(),
            "xlsx" => ImportTemplates.Xlsx(),
            _ => ImportTemplates.CsvZip(),
        };
        try
        {
            File.WriteAllBytes(dialog.FileName, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, LocalizationService.Instance["NavVehicleImport"]);
        }
    }
}
