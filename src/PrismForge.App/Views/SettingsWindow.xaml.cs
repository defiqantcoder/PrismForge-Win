using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using PrismForge.App.ViewModels;
using PrismForge.Core.Data;

namespace PrismForge.App.Views;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _vm;
    private CancellationTokenSource? _downloadCts;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public SettingsWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        };

        ModelsList.ItemsSource = _vm.LocalModels;
        RecommendedList.ItemsSource = _vm.RecommendedModels;

        GpuAccelToggle.IsChecked = _vm.Preferences.GpuAccelerationEnabled;
        LocalLlmToggle.IsChecked = _vm.Preferences.LocalLlmEnabled;
        LlmEndpointBox.Text = _vm.Preferences.LocalLlmEndpoint;
        LlmModelBox.Text = _vm.Preferences.LocalLlmModel;

        if (_vm.TokenStore.HasToken())
        {
            TokenFeedbackText.Visibility = Visibility.Visible;
            TokenFeedbackText.Foreground = (System.Windows.Media.Brush)FindResource("StatusOfflineBrush");
            TokenFeedbackText.Text = "A Hugging Face token is encrypted and stored via Windows DPAPI.";
        }
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        OnSaveLlmPrefs(sender, e);
        Close();
    }

    private void OnOpenModelsFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.ModelsDir);
        Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.ModelsDir) { UseShellExecute = true });
    }

    private void OnImportModel(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string modelId }) return;
        var dlg = new OpenFileDialog
        {
            Title = "Import Local ONNX Model",
            Filter = "ONNX Model (*.onnx)|*.onnx|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            LocalModelRegistry.ImportLocalFile(AppPaths.ModelsDir, dlg.FileName, modelId);
            _vm.RefreshModels();
            ShowStatus($"Imported {Path.GetFileName(dlg.FileName)} into slot '{modelId}'.", false);
        }
        catch (Exception ex)
        {
            ShowStatus($"Import failed: {ex.Message}", true);
        }
    }

    private void OnVerifyModel(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string modelId }) return;
        var result = LocalModelRegistry.VerifyInstalledModel(AppPaths.ModelsDir, modelId);
        ShowStatus(result.Message, !result.IsValid);
    }

    private void OnRemoveModel(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string modelId }) return;
        LocalModelRegistry.RemoveInstalledModel(AppPaths.ModelsDir, modelId);
        _vm.RefreshModels();
        ShowStatus($"Removed model '{modelId}'. Automatic fallback active.", false);
    }

    private async void OnDownloadRecommended(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RecommendedModel model }) return;
        _downloadCts?.Cancel();
        _downloadCts = new CancellationTokenSource();

        DownloadProgressBarPanel.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;
        DownloadStatusText.Text = $"Downloading {model.DisplayName}…";

        var progress = new Progress<(long Downloaded, long? Total)>(p =>
        {
            if (p.Total is > 0)
            {
                double pct = p.Downloaded * 100.0 / p.Total.Value;
                DownloadProgress.Value = pct;
                DownloadStatusText.Text = $"Downloading {model.FileName}: {LocalModelRegistry.FormatFileSize(p.Downloaded)} / {LocalModelRegistry.FormatFileSize(p.Total.Value)} ({pct:0}%)";
            }
            else
            {
                DownloadStatusText.Text = $"Downloading {model.FileName}: {LocalModelRegistry.FormatFileSize(p.Downloaded)}";
            }
        });

        var result = await _vm.HfClient.DownloadModelAsync(
            model, AppPaths.ModelsDir, _vm.TokenStore.LoadToken(), progress, _downloadCts.Token);

        DownloadProgressBarPanel.Visibility = Visibility.Collapsed;
        if (result.Success)
        {
            _vm.RefreshModels();
            ShowStatus($"Installed {model.DisplayName} ({LocalModelRegistry.FormatFileSize(result.BytesWritten)} • SHA: {result.Sha256Prefix})", false);
        }
        else
        {
            ShowStatus($"Download failed: {result.Error}", true);
        }
    }

    private void OnCancelDownload(object sender, RoutedEventArgs e) => _downloadCts?.Cancel();

    private async void OnVerifyToken(object sender, RoutedEventArgs e)
    {
        string token = HfTokenBox.Password.Trim();
        TokenFeedbackText.Visibility = Visibility.Visible;
        TokenFeedbackText.Foreground = (System.Windows.Media.Brush)FindResource("OnSurfaceVariantBrush");
        TokenFeedbackText.Text = "Verifying token with Hugging Face…";

        var (ok, message) = await _vm.HfClient.VerifyTokenAsync(token);
        if (ok)
        {
            _vm.TokenStore.SaveToken(token);
            TokenFeedbackText.Foreground = (System.Windows.Media.Brush)FindResource("StatusOfflineBrush");
            TokenFeedbackText.Text = $"{message} • Saved encrypted with Windows DPAPI.";
            HfTokenBox.Clear();
        }
        else
        {
            TokenFeedbackText.Foreground = (System.Windows.Media.Brush)FindResource("ErrorBrush");
            TokenFeedbackText.Text = message;
        }
    }

    private void OnClearToken(object sender, RoutedEventArgs e)
    {
        _vm.TokenStore.ClearToken();
        HfTokenBox.Clear();
        TokenFeedbackText.Visibility = Visibility.Visible;
        TokenFeedbackText.Foreground = (System.Windows.Media.Brush)FindResource("OnSurfaceVariantBrush");
        TokenFeedbackText.Text = "Saved token cleared.";
    }

    private void OnTrimCache(object sender, RoutedEventArgs e)
    {
        int evicted = _vm.TrimOnnxCache(maxEntries: 0);
        ShowStatus($"ONNX session cache trimmed ({evicted} session(s) released).", false);
    }

    private void OnSaveGpuPrefs(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _vm.Preferences = _vm.Preferences with
        {
            GpuAccelerationEnabled = GpuAccelToggle.IsChecked == true
        };
    }

    private void OnSaveLlmPrefs(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        string endpoint = LlmEndpointBox.Text.Trim();
        if (!string.IsNullOrEmpty(endpoint) && !LocalLlmBridge.IsAllowedLoopbackEndpoint(endpoint))
        {
            ShowStatus("Only loopback addresses (127.0.0.1 / localhost) are permitted for the Local LLM Bridge.", true);
            LocalLlmToggle.IsChecked = false;
            return;
        }

        _vm.Preferences = _vm.Preferences with
        {
            LocalLlmEnabled = LocalLlmToggle.IsChecked == true,
            LocalLlmEndpoint = string.IsNullOrEmpty(endpoint) ? "http://127.0.0.1:11434/v1/chat/completions" : endpoint,
            LocalLlmModel = LlmModelBox.Text.Trim()
        };
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusBanner.Visibility = Visibility.Visible;
        StatusBanner.Foreground = (System.Windows.Media.Brush)FindResource(isError ? "ErrorBrush" : "StatusOfflineBrush");
        StatusBanner.Text = message;
    }
}
