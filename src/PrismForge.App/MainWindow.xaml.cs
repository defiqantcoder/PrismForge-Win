using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using PrismForge.App.Controls;
using PrismForge.App.ViewModels;
using PrismForge.App.Views;
using PrismForge.Core.Models;
using PrismForge.Core.Pipeline;

namespace PrismForge.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        };

        Closed += (_, _) => _vm.Dispose();
        Loaded += (_, _) => UpdateTabHighlights();
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.ActiveTab) or nameof(MainViewModel.ActiveAdjustSubTab))
                Dispatcher.BeginInvoke(UpdateTabHighlights);
        };
    }

    private void UpdateTabHighlights()
    {
        var activeBg = (System.Windows.Media.Brush)FindResource("VioletAccentBrush");
        var activeFg = (System.Windows.Media.Brush)FindResource("OnPrimaryContainerBrush");
        var idleBg = System.Windows.Media.Brushes.Transparent;
        var idleFg = (System.Windows.Media.Brush)FindResource("OnSurfaceVariantBrush");

        foreach (var child in EditorTabsPanel.Children.OfType<Button>())
        {
            bool active = string.Equals(child.Tag?.ToString(), _vm.ActiveTab.ToString(), StringComparison.OrdinalIgnoreCase);
            child.Background = active ? activeBg : idleBg;
            child.Foreground = active ? activeFg : idleFg;
            child.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        foreach (var child in AdjustSubTabsPanel.Children.OfType<Button>())
        {
            bool active = string.Equals(child.Tag?.ToString(), _vm.ActiveAdjustSubTab.ToString(), StringComparison.OrdinalIgnoreCase);
            child.Background = active ? activeBg : idleBg;
            child.Foreground = active ? activeFg : idleFg;
            child.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    // Navigation
    private void OnGoHome(object sender, RoutedEventArgs e) => _vm.ActiveScreen = "Home";
    private void OnOpenGallery(object sender, RoutedEventArgs e) => _vm.ActiveScreen = "Gallery";
    private void OnOpenBatch(object sender, RoutedEventArgs e) => _vm.ActiveScreen = "Batch";

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_vm) { Owner = this };
        win.ShowDialog();
    }

    private void OnOpenExport(object sender, RoutedEventArgs e)
    {
        if (_vm.ActivePhoto is null) return;
        var dlg = new ExportDialog(_vm) { Owner = this };
        dlg.ShowDialog();
    }

    // File picking & drag-drop
    private void OnPickPhoto(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open Photo",
            Filter = $"Image & RAW Files (*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff;{RawFormats.FileDialogPattern})|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff;{RawFormats.FileDialogPattern}|Camera RAW ({RawFormats.FileDialogPattern})|{RawFormats.FileDialogPattern}|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            _vm.OpenPhotoFile(dlg.FileName);
    }

    private void OnDismissToast(object sender, RoutedEventArgs e) => _vm.DismissToast();

    private void OnOpenPhotoCard(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PhotoCardVm card })
            _vm.OpenPhoto(card.Photo);
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
        if (files is null || files.Length == 0) return;

        if (_vm.ActiveScreen == "Batch")
        {
            _vm.AddBatchFiles(files);
        }
        else
        {
            _vm.OpenPhotoFile(files[0]);
        }
    }

    // Keyboard shortcuts
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.O:
                    OnPickPhoto(this, e);
                    e.Handled = true;
                    break;
                case Key.E when _vm.ActiveScreen == "Editor":
                    OnOpenExport(this, e);
                    e.Handled = true;
                    break;
                case Key.Z when _vm.ActiveScreen == "Editor":
                    _vm.Undo();
                    e.Handled = true;
                    break;
                case Key.Y when _vm.ActiveScreen == "Editor":
                    _vm.Redo();
                    e.Handled = true;
                    break;
            }
        }
        else if (_vm.ActiveScreen == "Editor" && Keyboard.FocusedElement is not TextBox)
        {
            if (e.Key == Key.OemBackslash || e.Key == Key.OemPipe)
            {
                _vm.ShowSplit = !_vm.ShowSplit;
                e.Handled = true;
            }
            else if (e.Key == Key.H)
            {
                _vm.ShowHistogram = !_vm.ShowHistogram;
                e.Handled = true;
            }
        }
    }

    // Gallery filters
    private void OnGalleryFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && Enum.TryParse<GalleryFilter>(raw, out var filter))
            _vm.GalleryFilter = filter;
    }

    private void OnGallerySortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is null || GallerySortBox is null) return;
        _vm.GallerySort = GallerySortBox.SelectedIndex switch
        {
            1 => GallerySort.Name,
            2 => GallerySort.Resolution,
            _ => GallerySort.Recent
        };
    }

    // Editor toolbar & tabs
    private void OnToggleSplit(object sender, RoutedEventArgs e) => _vm.ShowSplit = !_vm.ShowSplit;
    private void OnToggleHistogram(object sender, RoutedEventArgs e) => _vm.ShowHistogram = !_vm.ShowHistogram;
    private void OnUndo(object sender, RoutedEventArgs e) => _vm.Undo();
    private void OnRedo(object sender, RoutedEventArgs e) => _vm.Redo();
    private void OnReset(object sender, RoutedEventArgs e) => _vm.ResetEdits();

    private void OnEditorTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && Enum.TryParse<EditorTab>(raw, out var tab))
            _vm.ActiveTab = tab;
    }

    private void OnAdjustSubTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && Enum.TryParse<AdjustSubTab>(raw, out var sub))
            _vm.ActiveAdjustSubTab = sub;
    }

    private void OnSliderDragStarted(object? sender, EventArgs e) => _vm.BeginSliderDrag();

    private void OnSliderDragCompleted(object? sender, EventArgs e)
    {
        string label = sender is PrecisionSliderControl { Tag: string tag } ? $"Adjust: {tag}" : "Manual Adjust";
        _vm.EndSliderDrag(label);
    }

    // Recipes & LUTs
    private void OnImportCubeLut(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import 3D .cube LUT",
            Filter = "3D LUT (*.cube)|*.cube|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            _vm.ImportCubeLutFile(dlg.FileName);
    }

    private void OnSelectLut(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SavedLutInfo info })
            _vm.ActiveLutInfo = info;
    }

    private void OnClearLut(object sender, RoutedEventArgs e) => _vm.ActiveLutInfo = null;
    private void OnSaveRecipe(object sender, RoutedEventArgs e) => _vm.SaveCurrentAsRecipe();

    private void OnApplyRecipe(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RecipeCardVm card })
            _vm.ApplyRecipe(card);
    }

    private void OnDeleteRecipe(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RecipeCardVm card })
            _vm.DeleteRecipe(card);
    }

    // Prompt
    private void OnSubmitPrompt(object sender, RoutedEventArgs e) => _vm.RunPromptAsync();

    private void OnPromptBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm.RunPromptAsync();
            e.Handled = true;
        }
    }

    private void OnPromptSuggestionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string suggestion })
            _vm.RunPromptAsync(suggestion);
    }

    // Upscale
    private void OnUpscaleEngineSelected(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is RadioButton { Tag: string raw } && Enum.TryParse<UpscaleEngine>(raw, out var engine))
            _vm.SelectedUpscaleEngine = engine;
    }

    private void OnRunUpscale(object sender, RoutedEventArgs e) => _vm.RunUpscaleAsync();
    private void OnCancelUpscale(object sender, RoutedEventArgs e) => _vm.CancelUpscale();

    // History
    private void OnRestoreSnapshot(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EditSnapshot snap })
            _vm.RestoreSnapshot(snap);
    }

    // Batch
    private void OnAddBatchPhotos(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add Photos to Batch Queue",
            Multiselect = true,
            Filter = $"Image & RAW Files (*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff;{RawFormats.FileDialogPattern})|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff;{RawFormats.FileDialogPattern}|Camera RAW ({RawFormats.FileDialogPattern})|{RawFormats.FileDialogPattern}|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            _vm.AddBatchFiles(dlg.FileNames);
    }

    private void OnClearBatch(object sender, RoutedEventArgs e) => _vm.BatchItems.Clear();

    private void OnBatchModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is null || BatchModeBox is null) return;
        _vm.BatchMode = BatchModeBox.SelectedIndex switch
        {
            1 => BatchEditMode.CurrentEdits,
            2 => BatchEditMode.Recipe,
            _ => BatchEditMode.AutoEnhance
        };
    }

    private void OnStartBatch(object sender, RoutedEventArgs e) => _vm.StartBatchAsync();
    private void OnCancelBatch(object sender, RoutedEventArgs e) => _vm.CancelBatch();
}
