using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using PrismForge.App.ViewModels;
using PrismForge.Core.Models;
using PrismForge.Core.Pipeline;

namespace PrismForge.App.Views;

public partial class ExportDialog : Window
{
    private readonly MainViewModel _vm;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public ExportDialog(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        };

        var p = _vm.Preferences;
        FmtJpeg.IsChecked = p.LastExportFormat == ExportFormat.Jpeg;
        FmtPng.IsChecked = p.LastExportFormat == ExportFormat.Png;
        FmtWebP.IsChecked = p.LastExportFormat == ExportFormat.WebP;
        QualitySlider.Value = p.LastExportQuality;
        QualitySlider.ValueDisplay = $"{p.LastExportQuality}%";
        StripExifToggle.IsChecked = p.StripExifByDefault;
        KeepSrgbToggle.IsChecked = p.KeepSrgbByDefault;
        FolderTextBox.Text = string.IsNullOrWhiteSpace(p.OutputFolder) ? ExportManager.DefaultOutputFolder : p.OutputFolder;

        QualitySlider.InnerSlider.ValueChanged += (_, _) =>
        {
            QualitySlider.ValueDisplay = $"{(int)Math.Round(QualitySlider.Value)}%";
            UpdateMeta();
        };

        UpdateMeta();
    }

    private ExportFormat SelectedFormat =>
        FmtPng.IsChecked == true ? ExportFormat.Png :
        FmtWebP.IsChecked == true ? ExportFormat.WebP :
        ExportFormat.Jpeg;

    private ExportSettings CurrentSettings => new(
        Format: SelectedFormat,
        Quality: (int)Math.Round(QualitySlider.Value),
        StripExif: StripExifToggle.IsChecked == true,
        KeepSrgb: KeepSrgbToggle.IsChecked == true,
        OutputFolder: FolderTextBox.Text.Trim());

    private void OnFormatChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        QualityPanel.Visibility = SelectedFormat.SupportsQuality() ? Visibility.Visible : Visibility.Collapsed;
        UpdateMeta();
    }

    private void UpdateMeta()
    {
        var s = CurrentSettings;
        var est = ExportManager.EstimateFileSizeMb(_vm.Metadata, s);
        MetaSubtitle.Text = $"{_vm.Metadata.Width} × {_vm.Metadata.Height} • {_vm.Metadata.MegapixelsLabel} • {ExportManager.FormatEstimatedSize(est)}";
    }

    private void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Choose Export Folder",
            InitialDirectory = Directory.Exists(FolderTextBox.Text) ? FolderTextBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        };
        if (dlg.ShowDialog(this) == true)
            FolderTextBox.Text = dlg.FolderName;
    }

    private async void OnSave(object sender, RoutedEventArgs e) =>
        await ExecuteExportAsync(null);

    private async void OnSaveAs(object sender, RoutedEventArgs e)
    {
        var s = CurrentSettings;
        string baseName = Path.GetFileNameWithoutExtension(_vm.Metadata.FileName);
        var dlg = new SaveFileDialog
        {
            Title = "Save Exported Photo",
            FileName = $"{baseName}_prismforge.{s.Format.Extension()}",
            Filter = s.Format switch
            {
                ExportFormat.Png => "PNG Image (*.png)|*.png",
                ExportFormat.WebP => "WebP Image (*.webp)|*.webp",
                _ => "JPEG Image (*.jpg;*.jpeg)|*.jpg;*.jpeg"
            }
        };
        if (dlg.ShowDialog(this) == true)
            await ExecuteExportAsync(dlg.FileName);
    }

    private async Task ExecuteExportAsync(string? explicitPath)
    {
        var s = CurrentSettings;
        _vm.Preferences = _vm.Preferences with
        {
            LastExportFormat = s.Format,
            LastExportQuality = s.Quality,
            StripExifByDefault = s.StripExif,
            KeepSrgbByDefault = s.KeepSrgb,
            OutputFolder = s.OutputFolder
        };

        SaveBtn.IsEnabled = false;
        SaveAsBtn.IsEnabled = false;
        FeedbackText.Visibility = Visibility.Visible;
        FeedbackText.Foreground = (System.Windows.Media.Brush)FindResource("OnSurfaceVariantBrush");
        FeedbackText.Text = "Rendering full-resolution export…";

        var result = await _vm.ExportCurrentPhotoAsync(s, explicitPath);
        SaveBtn.IsEnabled = true;
        SaveAsBtn.IsEnabled = true;

        if (result.Success && result.OutputPath is not null)
        {
            FeedbackText.Foreground = (System.Windows.Media.Brush)FindResource("StatusOfflineBrush");
            FeedbackText.Text = $"Saved ({result.BytesWritten / 1024.0 / 1024.0:0.00} MB): {result.OutputPath}";
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{result.OutputPath}\"") { UseShellExecute = true });
            }
            catch { }
        }
        else
        {
            FeedbackText.Foreground = (System.Windows.Media.Brush)FindResource("ErrorBrush");
            FeedbackText.Text = $"Export failed: {result.Error}";
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
