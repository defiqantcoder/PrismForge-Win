using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using PrismForge.App.Converters;
using PrismForge.Core.Data;
using PrismForge.Core.Models;
using PrismForge.Core.Pipeline;

namespace PrismForge.App.ViewModels;

public sealed class PhotoCardVm : ObservableObject
{
    public GalleryPhoto Photo { get; }
    private BitmapSource? _thumbnail;
    public BitmapSource? Thumbnail { get => _thumbnail; set => SetProperty(ref _thumbnail, value); }

    public string FileName => Photo.FileName;
    public string FormatBadge => Photo.FormatBadge;
    public string MetaLine => $"{Photo.ResolutionLabel} • {Photo.RelativeDate}";

    public PhotoCardVm(GalleryPhoto photo) => Photo = photo;
}

public sealed class BatchItemVm : ObservableObject
{
    public string Id { get; }
    public string FileName { get; }
    public string? FilePath { get; }
    public string? SampleResourceName { get; }
    public string FormatBadge { get; }
    public int Width { get; }
    public int Height { get; }

    private BatchItemStatus _status = BatchItemStatus.Pending;
    public BatchItemStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
                OnPropertyChanged(nameof(StatusLabel));
        }
    }

    private string? _note;
    public string? Note
    {
        get => _note;
        set => SetProperty(ref _note, value);
    }

    public string StatusLabel => Status switch
    {
        BatchItemStatus.Pending => "Queued",
        BatchItemStatus.Processing => "Processing…",
        BatchItemStatus.Done => "Done",
        BatchItemStatus.Failed => "Failed",
        _ => Status.ToString()
    };

    public BatchItemVm(string id, string fileName, string? filePath, string? sampleResourceName, string formatBadge, int width, int height)
    {
        Id = id;
        FileName = fileName;
        FilePath = filePath;
        SampleResourceName = sampleResourceName;
        FormatBadge = formatBadge;
        Width = width;
        Height = height;
    }
}

public sealed class RecipeCardVm : ObservableObject
{
    public EditRecipe Recipe { get; }
    public string Name => Recipe.Name;
    public string Summary => Recipe.LutTitle is not null
        ? $"{Recipe.Params.SummaryLine()} • LUT: {Recipe.LutTitle}"
        : Recipe.Params.SummaryLine();

    public BitmapSource? AfterThumb { get; }

    public RecipeCardVm(EditRecipe recipe)
    {
        Recipe = recipe;
        AfterThumb = BitmapHelper.LoadThumbnailSource(null, recipe.AfterThumbPath, 96);
    }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly HistoryStore _historyStore = new(AppPaths.HistoryDir);
    private readonly LutRecipeStore _recipeStore = new(AppPaths.RecipesDir);
    private readonly UserPreferencesStore _prefsStore = new(AppPaths.PreferencesPath);
    private readonly HfTokenStore _tokenStore = new(AppPaths.BaseDir);
    private readonly OnnxSessionCache _onnxCache = new();
    private readonly HuggingFaceModelClient _hfClient = new();

    private readonly ColorMatrixEnhancer _rawEnhancer = new();
    private readonly OnnxZeroDceStage _zeroDceStage;
    private readonly OnnxNafnetDenoiser _nafnetDenoiser;
    private readonly CielabClaheEnhancer _claheEnhancer;
    private readonly IImageDecoder _imageDecoder = BitmapHelper.Decoder;

    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _upscaleCts;
    private CancellationTokenSource? _batchCts;

    private PixelBuffer? _originalBuffer;
    private PixelBuffer? _fullSourceBuffer;
    private PixelBuffer? _adjustedBuffer;
    private CubeLut? _activeLut;
    private EditParams? _dragStartSnapshot;
    private readonly Stack<EditParams> _undoStack = new();
    private readonly Stack<EditParams> _redoStack = new();
    private int _renderVersion;
    private bool _disposed;

    public string ActiveScreen
    {
        get => _activeScreen;
        set => SetProperty(ref _activeScreen, value);
    }
    private string _activeScreen = "Home";

    public ObservableCollection<PhotoCardVm> GalleryPhotos { get; } = [];
    public ObservableCollection<PhotoCardVm> FilteredGalleryPhotos { get; } = [];
    public ObservableCollection<EditSnapshot> Snapshots { get; } = [];
    public ObservableCollection<RecipeCardVm> Recipes { get; } = [];
    public ObservableCollection<SavedLutInfo> Luts { get; } = [];
    public ObservableCollection<LocalModelInfo> LocalModels { get; } = [];
    public ObservableCollection<BatchItemVm> BatchItems { get; } = [];
    public IReadOnlyList<string> PromptSuggestions => SampleGallery.DefaultPromptSuggestions;
    public IReadOnlyList<RecommendedModel> RecommendedModels => LocalModelRegistry.RecommendedModels;

    public UserPreferences Preferences
    {
        get => _prefs;
        set
        {
            if (SetProperty(ref _prefs, value))
            {
                _prefsStore.Save(value);
                OnPropertyChanged(nameof(LlmModeBadge));
            }
        }
    }
    private UserPreferences _prefs;

    // Gallery filter/sort
    public GalleryFilter GalleryFilter
    {
        get => _galleryFilter;
        set { if (SetProperty(ref _galleryFilter, value)) ApplyGalleryFilterAndSort(); }
    }
    private GalleryFilter _galleryFilter = GalleryFilter.All;

    public GallerySort GallerySort
    {
        get => _gallerySort;
        set { if (SetProperty(ref _gallerySort, value)) ApplyGalleryFilterAndSort(); }
    }
    private GallerySort _gallerySort = GallerySort.Recent;

    // Active photo
    public GalleryPhoto? ActivePhoto
    {
        get => _activePhoto;
        private set => SetProperty(ref _activePhoto, value);
    }
    private GalleryPhoto? _activePhoto;

    public PhotoMetadata Metadata
    {
        get => _metadata;
        private set
        {
            if (SetProperty(ref _metadata, value))
                OnPropertyChanged(nameof(UpscaleTargetDimensionsLabel));
        }
    }
    private PhotoMetadata _metadata = new();

    public BitmapSource? BeforeImage
    {
        get => _beforeImage;
        private set => SetProperty(ref _beforeImage, value);
    }
    private BitmapSource? _beforeImage;

    public BitmapSource? AfterImage
    {
        get => _afterImage;
        private set => SetProperty(ref _afterImage, value);
    }
    private BitmapSource? _afterImage;

    public HistogramData Histogram
    {
        get => _histogram;
        private set => SetProperty(ref _histogram, value);
    }
    private HistogramData _histogram = HistogramData.Empty;

    public bool ShowSplit { get => _showSplit; set => SetProperty(ref _showSplit, value); }
    private bool _showSplit = true;

    public bool ShowHistogram { get => _showHistogram; set => SetProperty(ref _showHistogram, value); }
    private bool _showHistogram = true;

    public double SplitPosition { get => _splitPosition; set => SetProperty(ref _splitPosition, value); }
    private double _splitPosition = 0.5;

    // Tabs
    public EditorTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(IsUpscaleTab));
            }
        }
    }
    private EditorTab _activeTab = EditorTab.AutoEnhance;
    public bool IsUpscaleTab => ActiveTab == EditorTab.Upscale;

    public AdjustSubTab ActiveAdjustSubTab { get => _activeAdjustSubTab; set => SetProperty(ref _activeAdjustSubTab, value); }
    private AdjustSubTab _activeAdjustSubTab = AdjustSubTab.Light;

    // Pipeline & Bypass
    public bool BypassClaheAndModels
    {
        get => _bypassClaheAndModels;
        set
        {
            if (SetProperty(ref _bypassClaheAndModels, value))
            {
                OnPropertyChanged(nameof(PipelineModeLabel));
                ScheduleRender(immediateFastOnly: false);
            }
        }
    }
    private bool _bypassClaheAndModels;
    public string PipelineModeLabel => BypassClaheAndModels ? "Raw Sliders Only" : "Full Pipeline";

    public string EngineStatusPill
    {
        get => _engineStatusPill;
        private set => SetProperty(ref _engineStatusPill, value);
    }
    private string _engineStatusPill = "CIELAB + Bilateral • CPU";

    public string CompactReadout => Params.CompactReadout();

    // Auto Enhance toggles
    public bool ShadowRecoveryEnabled
    {
        get => _shadowRecoveryEnabled;
        set { if (SetProperty(ref _shadowRecoveryEnabled, value)) ApplyAutoToggles(); }
    }
    private bool _shadowRecoveryEnabled = true;

    public bool DehazeToggleEnabled
    {
        get => _dehazeToggleEnabled;
        set { if (SetProperty(ref _dehazeToggleEnabled, value)) ApplyAutoToggles(); }
    }
    private bool _dehazeToggleEnabled = true;

    public bool ColorPopToggleEnabled
    {
        get => _colorPopToggleEnabled;
        set { if (SetProperty(ref _colorPopToggleEnabled, value)) ApplyAutoToggles(); }
    }
    private bool _colorPopToggleEnabled = true;

    public bool DenoiseToggleEnabled
    {
        get => _denoiseToggleEnabled;
        set { if (SetProperty(ref _denoiseToggleEnabled, value)) ApplyAutoToggles(); }
    }
    private bool _denoiseToggleEnabled = true;

    // EditParams & individual slider proxies for crisp WPF binding
    public EditParams Params
    {
        get => _params;
        private set
        {
            if (SetProperty(ref _params, value))
            {
                NotifyAllParamProperties();
                OnPropertyChanged(nameof(CompactReadout));
                OnPropertyChanged(nameof(LastEditJson));
            }
        }
    }
    private EditParams _params = EditParams.StartupAutoEnhance;

    public int EnhancementStrength
    {
        get => Params.EnhancementStrength;
        set { Params = Params.ApplyAutoEnhanceStrength(value); ScheduleRender(true); }
    }
    public string EnhancementStrengthDisplay => $"+{Params.EnhancementStrength}";

    public double Exposure { get => Params.Exposure; set { Params = (Params with { Exposure = (float)value }).Clamped(); ScheduleRender(true); } }
    public string ExposureDisplay => $"{EditParams.FormatEv(Params.Exposure)} EV";

    public double Highlights { get => Params.Highlights; set { Params = (Params with { Highlights = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string HighlightsDisplay => EditParams.FormatSigned(Params.Highlights);

    public double Shadows { get => Params.Shadows; set { Params = (Params with { Shadows = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string ShadowsDisplay => EditParams.FormatSigned(Params.Shadows);

    public double Contrast { get => Params.Contrast; set { Params = (Params with { Contrast = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string ContrastDisplay => EditParams.FormatSigned(Params.Contrast);

    public double Clarity { get => Params.Clarity; set { Params = (Params with { Clarity = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string ClarityDisplay => EditParams.FormatSigned(Params.Clarity);

    public double Warmth { get => Params.Warmth; set { Params = (Params with { Warmth = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string WarmthDisplay => EditParams.FormatSigned(Params.Warmth);

    public double Tint { get => Params.Tint; set { Params = (Params with { Tint = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string TintDisplay => EditParams.FormatSigned(Params.Tint);

    public double Vibrance { get => Params.Vibrance; set { Params = (Params with { Vibrance = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string VibranceDisplay => EditParams.FormatSigned(Params.Vibrance);

    public double Saturation { get => Params.Saturation; set { Params = (Params with { Saturation = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string SaturationDisplay => EditParams.FormatSigned(Params.Saturation);

    public double Dehaze { get => Params.Dehaze; set { Params = (Params with { Dehaze = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string DehazeDisplay => $"+{Params.Dehaze}";

    public double Denoise { get => Params.Denoise; set { Params = (Params with { Denoise = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string DenoiseDisplay => $"+{Params.Denoise}";

    public double Sharpen { get => Params.Sharpen; set { Params = (Params with { Sharpen = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string SharpenDisplay => $"+{Params.Sharpen}";

    public double Vignette { get => Params.Vignette; set { Params = (Params with { Vignette = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string VignetteDisplay => EditParams.FormatSigned(Params.Vignette);

    public double Grain { get => Params.Grain; set { Params = (Params with { Grain = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string GrainDisplay => $"+{Params.Grain}";

    public double ChromaticAberration { get => Params.ChromaticAberration; set { Params = (Params with { ChromaticAberration = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string ChromaticAberrationDisplay => $"+{Params.ChromaticAberration}";

    public double Distortion { get => Params.Distortion; set { Params = (Params with { Distortion = (int)Math.Round(value) }).Clamped(); ScheduleRender(true); } }
    public string DistortionDisplay => EditParams.FormatSigned(Params.Distortion);

    // Undo / Redo
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    // LUT & Recipes
    public SavedLutInfo? ActiveLutInfo
    {
        get => _activeLutInfo;
        set
        {
            if (SetProperty(ref _activeLutInfo, value))
            {
                _activeLut = value is null ? null : _recipeStore.LoadCubeLut(value.FileName);
                OnPropertyChanged(nameof(HasActiveLut));
                ScheduleRender(false);
            }
        }
    }
    private SavedLutInfo? _activeLutInfo;
    public bool HasActiveLut => ActiveLutInfo is not null;

    public int ActiveLutIntensity
    {
        get => _activeLutIntensity;
        set
        {
            if (SetProperty(ref _activeLutIntensity, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(ActiveLutIntensityDisplay));
                ScheduleRender(true);
            }
        }
    }
    private int _activeLutIntensity = 100;
    public string ActiveLutIntensityDisplay => $"{ActiveLutIntensity}%";

    public string RecipeNameDraft { get => _recipeNameDraft; set => SetProperty(ref _recipeNameDraft, value); }
    private string _recipeNameDraft = "";

    public string? RecipeFeedback { get => _recipeFeedback; private set => SetProperty(ref _recipeFeedback, value); }
    private string? _recipeFeedback;

    // AI Prompt
    public string PromptText { get => _promptText; set => SetProperty(ref _promptText, value); }
    private string _promptText = "";

    public bool IsPromptRunning { get => _isPromptRunning; private set => SetProperty(ref _isPromptRunning, value); }
    private bool _isPromptRunning;

    public string? PromptFeedback { get => _promptFeedback; private set => SetProperty(ref _promptFeedback, value); }
    private string? _promptFeedback;

    public string LlmModeBadge => Preferences.LocalLlmEnabled ? "Local LLM + Fallback" : "Heuristics (Instant)";
    public string LastEditJson => EditParamsJsonParser.ParamsToJson(Params);

    // Upscale
    public UpscaleEngine SelectedUpscaleEngine
    {
        get => _selectedUpscaleEngine;
        set
        {
            if (SetProperty(ref _selectedUpscaleEngine, value))
            {
                OnPropertyChanged(nameof(UpscaleTargetDimensionsLabel));
                OnPropertyChanged(nameof(UpscaleButtonLabel));
            }
        }
    }
    private UpscaleEngine _selectedUpscaleEngine = UpscaleEngine.RealEsrgan2x;

    public string UpscaleTargetDimensionsLabel =>
        $"{Metadata.Width}×{Metadata.Height} → {Metadata.Width * SelectedUpscaleEngine.ScaleFactor()}×{Metadata.Height * SelectedUpscaleEngine.ScaleFactor()}";
    public string UpscaleButtonLabel => SelectedUpscaleEngine.ButtonLabel();

    public bool IsUpscaling { get => _isUpscaling; private set => SetProperty(ref _isUpscaling, value); }
    private bool _isUpscaling;

    public int UpscaleProgressPercent { get => _upscaleProgressPercent; private set => SetProperty(ref _upscaleProgressPercent, value); }
    private int _upscaleProgressPercent;

    public string UpscaleStatusText { get => _upscaleStatusText; private set => SetProperty(ref _upscaleStatusText, value); }
    private string _upscaleStatusText = "";

    // Batch Edit
    public BatchEditMode BatchMode { get => _batchMode; set => SetProperty(ref _batchMode, value); }
    private BatchEditMode _batchMode = BatchEditMode.AutoEnhance;

    public int BatchAutoStrength { get => _batchAutoStrength; set { if (SetProperty(ref _batchAutoStrength, value)) OnPropertyChanged(nameof(BatchAutoStrengthDisplay)); } }
    private int _batchAutoStrength = EditParams.StartupAutoEnhanceStrength;
    public string BatchAutoStrengthDisplay => $"{BatchAutoStrength}%";

    public RecipeCardVm? SelectedBatchRecipe { get => _selectedBatchRecipe; set => SetProperty(ref _selectedBatchRecipe, value); }
    private RecipeCardVm? _selectedBatchRecipe;

    public bool IsBatchRunning { get => _isBatchRunning; private set => SetProperty(ref _isBatchRunning, value); }
    private bool _isBatchRunning;

    public int BatchProgressPercent { get => _batchProgressPercent; private set => SetProperty(ref _batchProgressPercent, value); }
    private int _batchProgressPercent;

    public string? BatchSummary { get => _batchSummary; private set => SetProperty(ref _batchSummary, value); }
    private string? _batchSummary;

    // Non-fatal toast / status banner
    public string? ToastMessage
    {
        get => _toastMessage;
        private set
        {
            if (SetProperty(ref _toastMessage, value))
                OnPropertyChanged(nameof(HasToast));
        }
    }
    private string? _toastMessage;
    public bool HasToast => !string.IsNullOrWhiteSpace(ToastMessage);

    public bool ToastIsError { get => _toastIsError; private set => SetProperty(ref _toastIsError, value); }
    private bool _toastIsError;

    public void ShowToast(string message, bool isError = false)
    {
        ToastIsError = isError;
        ToastMessage = message;
    }

    public void DismissToast() => ToastMessage = null;

    public MainViewModel()
    {
        _prefs = _prefsStore.Load();
        PixelBuffer.DefaultDecoder = _imageDecoder;
        _zeroDceStage = new OnnxZeroDceStage(AppPaths.ModelsDir, _onnxCache, () => Preferences.GpuAccelerationEnabled);
        _nafnetDenoiser = new OnnxNafnetDenoiser(AppPaths.ModelsDir, _onnxCache, () => Preferences.GpuAccelerationEnabled);
        _claheEnhancer = new CielabClaheEnhancer(_nafnetDenoiser, OnEnhanceTelemetry, _zeroDceStage);

        LoadInitialGallery();
        RefreshRecipesAndLuts();
        RefreshModels();
    }

    public int TrimOnnxCache(int maxEntries = 0) => _onnxCache.TrimCache(maxEntries);
    public int CachedOnnxSessions => _onnxCache.CachedSessionCount;

    private void OnEnhanceTelemetry(EnhanceTelemetry t)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            string mode = BypassClaheAndModels ? "Raw Sliders" : $"{t.ColorEngineLabel} + {t.DenoiseEngineLabel}";
            EngineStatusPill = $"{mode} • {_onnxCache.ActiveProviderLabel}";
        });
    }

    private void LoadInitialGallery()
    {
        GalleryPhotos.Clear();
        var recents = _historyStore.LoadRecentPhotos();
        int order = 0;
        foreach (var rec in recents)
        {
            if (File.Exists(rec.FilePath))
            {
                var vm = new PhotoCardVm(HistoryStore.ToGalleryPhoto(rec, order++));
                LoadThumbAsync(vm);
                GalleryPhotos.Add(vm);
            }
        }

        foreach (var sample in SampleGallery.Items)
        {
            var vm = new PhotoCardVm(sample with { SortOrder = order++ });
            LoadThumbAsync(vm);
            GalleryPhotos.Add(vm);
        }

        ApplyGalleryFilterAndSort();
    }

    private static void LoadThumbAsync(PhotoCardVm vm)
    {
        Task.Run(() =>
        {
            var src = BitmapHelper.LoadThumbnailSource(vm.Photo.SampleResourceName, vm.Photo.FilePath, 360);
            if (src is not null)
                Application.Current?.Dispatcher.BeginInvoke(() => vm.Thumbnail = src);
        });
    }

    private void ApplyGalleryFilterAndSort()
    {
        IEnumerable<PhotoCardVm> query = GalleryPhotos;
        query = GalleryFilter switch
        {
            GalleryFilter.RawDng => query.Where(p => p.FormatBadge is "RAW" or "DNG" or "ARW" or "CR2" or "CR3" or "NEF" or "RAF" or "ORF" or "RW2"),
            GalleryFilter.Jpeg => query.Where(p => p.FormatBadge is "JPG" or "JPEG"),
            GalleryFilter.WebP => query.Where(p => p.FormatBadge == "WEBP"),
            _ => query
        };

        query = GallerySort switch
        {
            GallerySort.Name => query.OrderBy(p => p.FileName, StringComparer.OrdinalIgnoreCase),
            GallerySort.Resolution => query.OrderByDescending(p => p.Photo.Megapixels),
            _ => query.OrderBy(p => p.Photo.SortOrder)
        };

        FilteredGalleryPhotos.Clear();
        foreach (var item in query)
            FilteredGalleryPhotos.Add(item);
    }

    public void OpenPhotoFile(string filePath)
    {
        if (!File.Exists(filePath)) return;
        DismissToast();
        var dims = _imageDecoder.PeekDimensions(filePath) ?? (1920, 1080);
        string ext = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrEmpty(ext)) ext = "IMG";
        float mp = (float)(((long)dims.Width * dims.Height) / 1_000_000.0);

        var photo = new GalleryPhoto(
            Id: $"file_{Math.Abs(filePath.GetHashCode(StringComparison.OrdinalIgnoreCase)):x}",
            FileName: Path.GetFileName(filePath),
            FormatBadge: ext,
            ResolutionLabel: mp >= 1f ? $"{mp:0.0}MP" : $"{dims.Width}×{dims.Height}",
            RelativeDate: "Just now",
            Megapixels: mp,
            SortOrder: -1,
            Width: dims.Width,
            Height: dims.Height,
            ExifSummary: $"{dims.Width}×{dims.Height} • Local File",
            FilePath: filePath,
            ContentDescription: Path.GetFileName(filePath));

        _historyStore.UpsertRecentPhoto(new PersistedPhotoRecord(
            photo.Id, photo.FileName, filePath, dims.Width, dims.Height,
            ext, photo.ExifSummary, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), mp));

        var existing = GalleryPhotos.FirstOrDefault(p => string.Equals(p.Photo.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            var vm = new PhotoCardVm(photo);
            LoadThumbAsync(vm);
            GalleryPhotos.Insert(0, vm);
            ApplyGalleryFilterAndSort();
        }

        OpenPhoto(photo);
    }

    public async void OpenPhoto(GalleryPhoto photo)
    {
        ActivePhoto = photo;
        ActiveScreen = "Editor";
        ActiveTab = EditorTab.AutoEnhance;
        _undoStack.Clear();
        _redoStack.Clear();
        Snapshots.Clear();
        ActiveLutInfo = null;
        PromptFeedback = null;
        RecipeFeedback = null;
        SplitPosition = 0.5;
        EngineStatusPill = "Decoding image…";

        var (preview, decodeError) = await Task.Run(() =>
        {
            if (!string.IsNullOrWhiteSpace(photo.SampleResourceName))
                return (BitmapHelper.LoadSampleResource(photo.SampleResourceName, ColorMatrixEnhancer.MaxPreviewEdgePx), (string?)null);
            if (photo.FilePath is not null)
            {
                var decoded = _imageDecoder.DecodeFile(photo.FilePath, ColorMatrixEnhancer.MaxPreviewEdgePx);
                return (decoded, decoded is null ? _imageDecoder.LastError : null);
            }
            return ((PixelBuffer?)null, "No image source provided.");
        });

        if (preview is null)
        {
            string msg = decodeError ?? $"Could not decode '{photo.FileName}'.";
            EngineStatusPill = RawFormats.IsRawExtension(photo.FilePath)
                ? "RAW codec unavailable"
                : "Decode failed";
            ShowToast(msg, isError: true);
            return;
        }

        DismissToast();
        _originalBuffer = preview;
        _fullSourceBuffer = null;
        BeforeImage = BitmapHelper.ToBitmapSource(preview);
        Metadata = new PhotoMetadata(photo.FileName, preview.Width > 0 && photo.Width == 1920 && photo.Height == 1080 ? preview.Width : photo.Width,
            preview.Height > 0 && photo.Width == 1920 && photo.Height == 1080 ? preview.Height : photo.Height,
            photo.ExifSummary, photo.FormatBadge);

        var savedStack = _historyStore.LoadSnapshotStack(photo.Id);
        if (savedStack is not null)
        {
            foreach (var snap in savedStack.Snapshots)
                Snapshots.Add(snap);
            var active = savedStack.Snapshots.FirstOrDefault(s => s.Id == savedStack.ActiveSnapshotId) ?? savedStack.Snapshots.First();
            Params = active.Params;
        }
        else
        {
            Params = EditParams.StartupAutoEnhance;
            PushSnapshotInternal("Original", EditParams.Default);
            PushSnapshotInternal("Auto Enhance (75%)", Params);
        }

        NotifyUndoRedo();
        ScheduleRender(immediateFastOnly: false);
    }

    public void BeginSliderDrag()
    {
        _dragStartSnapshot = Params;
    }

    public void EndSliderDrag(string label)
    {
        if (_dragStartSnapshot is not null && _dragStartSnapshot != Params)
        {
            _undoStack.Push(_dragStartSnapshot);
            _redoStack.Clear();
            PushSnapshotInternal(label, Params);
            NotifyUndoRedo();
            ScheduleRender(immediateFastOnly: false);
        }
        _dragStartSnapshot = null;
    }

    public void Undo()
    {
        if (_undoStack.Count == 0) return;
        _redoStack.Push(Params);
        Params = _undoStack.Pop();
        NotifyUndoRedo();
        ScheduleRender(immediateFastOnly: false);
    }

    public void Redo()
    {
        if (_redoStack.Count == 0) return;
        _undoStack.Push(Params);
        Params = _redoStack.Pop();
        NotifyUndoRedo();
        ScheduleRender(immediateFastOnly: false);
    }

    public void ResetEdits()
    {
        if (Params.IsDefault) return;
        _undoStack.Push(Params);
        _redoStack.Clear();
        Params = EditParams.Default;
        ActiveLutInfo = null;
        PushSnapshotInternal("Reset to Original", Params);
        NotifyUndoRedo();
        ScheduleRender(immediateFastOnly: false);
    }

    public void RestoreSnapshot(EditSnapshot snapshot)
    {
        _undoStack.Push(Params);
        _redoStack.Clear();
        Params = snapshot.Params;
        NotifyUndoRedo();
        ScheduleRender(immediateFastOnly: false);
    }

    private void ApplyAutoToggles()
    {
        var basePreset = EditParams.AutoEnhanceAtStrength(Params.EnhancementStrength);
        Params = (Params with
        {
            Shadows = ShadowRecoveryEnabled ? basePreset.Shadows : 0,
            Dehaze = DehazeToggleEnabled ? basePreset.Dehaze : 0,
            Vibrance = ColorPopToggleEnabled ? basePreset.Vibrance : 0,
            Warmth = ColorPopToggleEnabled ? basePreset.Warmth : 0,
            Denoise = DenoiseToggleEnabled ? basePreset.Denoise : 0
        }).Clamped();
        ScheduleRender(immediateFastOnly: false);
    }

    public async void RunPromptAsync(string? overridePrompt = null)
    {
        string text = (overridePrompt ?? PromptText).Trim();
        if (string.IsNullOrEmpty(text) || IsPromptRunning) return;

        PromptText = text;
        IsPromptRunning = true;
        PromptFeedback = "Applying prompt…";

        try
        {
            var result = await LocalLlmBridge.InterpretAsync(
                text, Params,
                Preferences.LocalLlmEnabled,
                Preferences.LocalLlmEndpoint,
                Preferences.LocalLlmModel);

            _undoStack.Push(Params);
            _redoStack.Clear();
            Params = result.Params;
            PushSnapshotInternal($"Prompt: {(text.Length > 28 ? text[..28] + "…" : text)}", Params);
            NotifyUndoRedo();
            ScheduleRender(immediateFastOnly: false);

            PromptFeedback = result.Warning is not null
                ? result.Warning
                : $"Applied via {result.SourceLabel} in {result.LatencyMs}ms";
        }
        finally
        {
            IsPromptRunning = false;
        }
    }

    public void SaveCurrentAsRecipe(string? nameOverride = null)
    {
        string name = (nameOverride ?? RecipeNameDraft).Trim();
        if (string.IsNullOrEmpty(name)) name = $"Recipe {Recipes.Count + 1}";

        byte[]? beforeBytes = _originalBuffer is not null ? LutRecipeStore.EncodeThumbnailJpeg(_originalBuffer, 140) : null;
        byte[]? afterBytes = _adjustedBuffer is not null ? LutRecipeStore.EncodeThumbnailJpeg(_adjustedBuffer, 140) : null;

        _recipeStore.SaveRecipe(
            name, Params,
            beforeBytes, afterBytes,
            ActiveLutInfo?.FileName, ActiveLutInfo?.Title, ActiveLutIntensity);

        RecipeNameDraft = "";
        RecipeFeedback = $"Saved recipe \"{name}\".";
        RefreshRecipesAndLuts();
    }

    public void ApplyRecipe(RecipeCardVm card)
    {
        _undoStack.Push(Params);
        _redoStack.Clear();
        Params = card.Recipe.Params;
        if (!string.IsNullOrWhiteSpace(card.Recipe.LutFileName))
        {
            ActiveLutInfo = Luts.FirstOrDefault(l => l.FileName == card.Recipe.LutFileName);
            ActiveLutIntensity = card.Recipe.LutIntensity;
        }
        PushSnapshotInternal($"Recipe: {card.Name}", Params);
        NotifyUndoRedo();
        ScheduleRender(immediateFastOnly: false);
        RecipeFeedback = $"Applied \"{card.Name}\".";
    }

    public void DeleteRecipe(RecipeCardVm card)
    {
        _recipeStore.DeleteRecipe(card.Recipe.Id);
        RefreshRecipesAndLuts();
        RecipeFeedback = $"Deleted \"{card.Name}\".";
    }

    public void ImportCubeLutFile(string filePath)
    {
        try
        {
            string raw = File.ReadAllText(filePath);
            var (info, _) = _recipeStore.SaveCubeLut(Path.GetFileName(filePath), raw);
            RefreshRecipesAndLuts();
            ActiveLutInfo = Luts.FirstOrDefault(l => l.FileName == info.FileName) ?? info;
            ActiveLutIntensity = 100;
            RecipeFeedback = $"Imported LUT \"{info.Title}\" ({info.Size}³).";
        }
        catch (Exception ex)
        {
            RecipeFeedback = $"LUT import failed: {ex.Message}";
        }
    }

    public void RefreshRecipesAndLuts()
    {
        Recipes.Clear();
        foreach (var r in _recipeStore.LoadRecipes())
            Recipes.Add(new RecipeCardVm(r));

        Luts.Clear();
        foreach (var l in _recipeStore.ListCubeLuts())
            Luts.Add(l);
    }

    public void RefreshModels()
    {
        LocalModels.Clear();
        foreach (var m in LocalModelRegistry.InspectModels(AppPaths.ModelsDir))
            LocalModels.Add(m);
    }

    public async void RunUpscaleAsync()
    {
        if (_originalBuffer is null || IsUpscaling) return;
        IsUpscaling = true;
        UpscaleProgressPercent = 0;
        var engine = SelectedUpscaleEngine;
        UpscaleStatusText = $"Starting {engine.Title()}…";
        _upscaleCts?.Cancel();
        _upscaleCts = new CancellationTokenSource();
        var ct = _upscaleCts.Token;

        var sw = Stopwatch.StartNew();
        try
        {
            var sourceForUpscale = await Task.Run(() => RenderAdjustedSync(_originalBuffer, Params, BypassClaheAndModels, _activeLut, ActiveLutIntensity), ct);
            var upscaler = new OnnxTiledUpscaler(AppPaths.ModelsDir, engine, _onnxCache, () => Preferences.GpuAccelerationEnabled);
            bool usingOnnx = upscaler.HasInstalledWeights();
            var output = await TileProcessor.ProcessTiledAsync(
                sourceForUpscale,
                engine.ScaleFactor(),
                (tile, _) => upscaler.UpscaleTileAsync(tile, ct),
                onTileProgress: (done, total) =>
                {
                    Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        UpscaleProgressPercent = (int)(done * 100.0 / Math.Max(1, total));
                        UpscaleStatusText = $"Tile {done}/{total} • {(usingOnnx ? "ONNX Runtime" : "Fast Sharpen Fallback")}";
                    });
                },
                cancellationToken: ct);

            sw.Stop();
            _adjustedBuffer = output;
            AfterImage = BitmapHelper.ToBitmapSource(output);
            Histogram = ColorMatrixEnhancer.ComputeHistogram(output);
            Metadata = Metadata with { Width = output.Width, Height = output.Height };
            UpscaleStatusText = $"Done in {sw.Elapsed.TotalSeconds:0.0}s • {output.Width}×{output.Height} ({(usingOnnx ? "ONNX" : "Sharpen Fallback")})";
            EngineStatusPill = $"Upscaled in {sw.ElapsedMilliseconds}ms • {output.Width}×{output.Height}";
        }
        catch (OperationCanceledException)
        {
            UpscaleStatusText = "Cancelled.";
        }
        catch (Exception ex)
        {
            UpscaleStatusText = $"Failed: {ex.Message}";
        }
        finally
        {
            IsUpscaling = false;
        }
    }

    public void CancelUpscale() => _upscaleCts?.Cancel();

    public async Task<ExportResult> ExportCurrentPhotoAsync(ExportSettings settings, string? explicitPath = null)
    {
        if (ActivePhoto is null) return new ExportResult(false, Error: "No photo loaded.");

        var full = await LoadFullResolutionSourceAsync();
        if (full is null) return new ExportResult(false, Error: "Failed to load source pixels.");

        var rendered = await Task.Run(() =>
            RenderAdjustedSync(full, Params, BypassClaheAndModels, _activeLut, ActiveLutIntensity));

        if (SelectedUpscaleEngine.ScaleFactor() > 1 && _adjustedBuffer is not null &&
            _adjustedBuffer.Width > (_originalBuffer?.Width ?? 0))
        {
            rendered = _adjustedBuffer;
        }

        return await ExportManager.SaveToDiskAsync(rendered, Metadata, settings, explicitPath);
    }

    private async Task<PixelBuffer?> LoadFullResolutionSourceAsync()
    {
        if (_fullSourceBuffer is not null) return _fullSourceBuffer;
        if (ActivePhoto is null) return _originalBuffer;

        var (buf, decodeErr) = await Task.Run(() =>
        {
            if (!string.IsNullOrWhiteSpace(ActivePhoto.SampleResourceName))
                return (BitmapHelper.LoadSampleResource(ActivePhoto.SampleResourceName, 4096), (string?)null);
            if (ActivePhoto.FilePath is not null)
            {
                var decoded = _imageDecoder.DecodeFile(ActivePhoto.FilePath, 4096);
                return (decoded, decoded is null ? _imageDecoder.LastError : null);
            }
            return ((PixelBuffer?)null, (string?)null);
        });
        if (buf is null && !string.IsNullOrWhiteSpace(decodeErr))
            ShowToast(decodeErr, isError: true);
        _fullSourceBuffer = buf;
        return buf ?? _originalBuffer;
    }

    private PixelBuffer RenderAdjustedSync(PixelBuffer source, EditParams p, bool bypass, CubeLut? lut, int lutIntensity)
    {
        IColorEnhancer enhancer = bypass ? _rawEnhancer : _claheEnhancer;
        var result = enhancer.Enhance(source, p);
        if (lut is not null && lutIntensity > 0)
            result = lut.Apply(result, lutIntensity);
        return result;
    }

    private void ScheduleRender(bool immediateFastOnly)
    {
        if (_originalBuffer is null) return;

        _renderCts?.Cancel();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var ct = cts.Token;
        int version = ++_renderVersion;

        var src = _originalBuffer;
        var p = Params;
        bool bypass = BypassClaheAndModels;
        var lut = _activeLut;
        int lutIntensity = ActiveLutIntensity;

        Task.Run(async () =>
        {
            try
            {
                if (immediateFastOnly)
                {
                    await Task.Delay(16, ct);
                    var fast = _rawEnhancer.Enhance(src, p);
                    if (lut is not null && lutIntensity > 0) fast = lut.Apply(fast, lutIntensity);
                    if (version != _renderVersion || ct.IsCancellationRequested) return;
                    var bmp = BitmapHelper.ToBitmapSource(fast);
                    var hist = ColorMatrixEnhancer.ComputeHistogram(fast);
                    _adjustedBuffer = fast;
                    Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        if (version != _renderVersion) return;
                        AfterImage = bmp;
                        Histogram = hist;
                        EngineStatusPill = bypass ? "Active: ColorMatrix • Raw Sliders" : "Previewing • Release to refine";
                    });
                    return;
                }

                var rendered = RenderAdjustedSync(src, p, bypass, lut, lutIntensity);
                if (version != _renderVersion || ct.IsCancellationRequested) return;
                var finalBmp = BitmapHelper.ToBitmapSource(rendered);
                var finalHist = ColorMatrixEnhancer.ComputeHistogram(rendered);
                _adjustedBuffer = rendered;
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (version != _renderVersion) return;
                    AfterImage = finalBmp;
                    Histogram = finalHist;
                    if (bypass) EngineStatusPill = "Active: ColorMatrix • Raw Sliders";
                });
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    // Batch Edit
    public void AddBatchFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            if (BatchItems.Any(i => string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase))) continue;
            var dims = _imageDecoder.PeekDimensions(path) ?? (1920, 1080);
            string ext = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            BatchItems.Add(new BatchItemVm(Guid.NewGuid().ToString("N")[..8], Path.GetFileName(path), path, null, ext, dims.Width, dims.Height));
        }
    }

    public async void StartBatchAsync()
    {
        if (IsBatchRunning || BatchItems.Count == 0) return;
        IsBatchRunning = true;
        BatchProgressPercent = 0;
        BatchSummary = "Starting batch…";
        _batchCts?.Cancel();
        _batchCts = new CancellationTokenSource();
        var ct = _batchCts.Token;

        int done = 0, failed = 0;
        int total = BatchItems.Count;
        var exportSettings = new ExportSettings(Preferences.LastExportFormat, Preferences.LastExportQuality, Preferences.StripExifByDefault, Preferences.KeepSrgbByDefault, Preferences.OutputFolder);

        var batchParams = BatchMode switch
        {
            BatchEditMode.CurrentEdits => Params,
            BatchEditMode.Recipe => SelectedBatchRecipe?.Recipe.Params ?? EditParams.AutoEnhanceAtStrength(BatchAutoStrength),
            _ => EditParams.AutoEnhanceAtStrength(BatchAutoStrength)
        };
        CubeLut? batchLut = BatchMode == BatchEditMode.Recipe && SelectedBatchRecipe?.Recipe.LutFileName is { Length: > 0 } ln
            ? _recipeStore.LoadCubeLut(ln)
            : null;
        int batchLutIntensity = BatchMode == BatchEditMode.Recipe ? (SelectedBatchRecipe?.Recipe.LutIntensity ?? 100) : 0;

        try
        {
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = BatchItems[i];
                item.Status = BatchItemStatus.Processing;

                var result = await Task.Run(async () =>
                {
                    var src = !string.IsNullOrWhiteSpace(item.SampleResourceName)
                        ? BitmapHelper.LoadSampleResource(item.SampleResourceName, 4096)
                        : item.FilePath is not null
                            ? _imageDecoder.DecodeFile(item.FilePath, 4096)
                            : null;
                    if (src is null)
                    {
                        string reason = item.FilePath is not null && !string.IsNullOrWhiteSpace(_imageDecoder.LastError)
                            ? _imageDecoder.LastError!
                            : "Decode failed";
                        return new ExportResult(false, Error: reason);
                    }

                    var enhanced = RenderAdjustedSync(src, batchParams, BypassClaheAndModels, batchLut, batchLutIntensity);
                    return await ExportManager.SaveToDiskAsync(enhanced, new PhotoMetadata(item.FileName, enhanced.Width, enhanced.Height), exportSettings);
                }, ct);

                if (result.Success)
                {
                    item.Status = BatchItemStatus.Done;
                    item.Note = Path.GetFileName(result.OutputPath);
                    done++;
                }
                else
                {
                    item.Status = BatchItemStatus.Failed;
                    item.Note = result.Error;
                    failed++;
                }

                BatchProgressPercent = (int)((i + 1) * 100.0 / total);
                BatchSummary = $"Processed {i + 1}/{total} • {done} succeeded, {failed} failed";
            }

            BatchSummary = $"Complete: {done} exported to {exportSettings.OutputFolder}" + (failed > 0 ? $" ({failed} failed)" : "");
            if (failed > 0)
                ShowToast($"Batch finished with {failed} failed item(s). Check each row's status note for details.", isError: true);
        }
        catch (OperationCanceledException)
        {
            BatchSummary = $"Cancelled after {done} completed.";
        }
        finally
        {
            IsBatchRunning = false;
        }
    }

    public void CancelBatch() => _batchCts?.Cancel();

    // Settings helpers
    public HfTokenStore TokenStore => _tokenStore;
    public HuggingFaceModelClient HfClient => _hfClient;

    private void PushSnapshotInternal(string title, EditParams snapshotParams)
    {
        var snap = new EditSnapshot(
            Guid.NewGuid().ToString("N")[..8],
            title,
            snapshotParams.SummaryLine(),
            DateTime.Now.ToString("HH:mm:ss"),
            snapshotParams);

        Snapshots.Insert(0, snap);
        while (Snapshots.Count > HistoryStore.MaxSnapshotsPerPhoto)
            Snapshots.RemoveAt(Snapshots.Count - 1);

        if (ActivePhoto is not null)
            _historyStore.SaveSnapshotStack(ActivePhoto.Id, Snapshots, snap.Id);
    }

    private void NotifyUndoRedo()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private void NotifyAllParamProperties()
    {
        OnPropertyChanged(nameof(EnhancementStrength)); OnPropertyChanged(nameof(EnhancementStrengthDisplay));
        OnPropertyChanged(nameof(Exposure)); OnPropertyChanged(nameof(ExposureDisplay));
        OnPropertyChanged(nameof(Highlights)); OnPropertyChanged(nameof(HighlightsDisplay));
        OnPropertyChanged(nameof(Shadows)); OnPropertyChanged(nameof(ShadowsDisplay));
        OnPropertyChanged(nameof(Contrast)); OnPropertyChanged(nameof(ContrastDisplay));
        OnPropertyChanged(nameof(Clarity)); OnPropertyChanged(nameof(ClarityDisplay));
        OnPropertyChanged(nameof(Warmth)); OnPropertyChanged(nameof(WarmthDisplay));
        OnPropertyChanged(nameof(Tint)); OnPropertyChanged(nameof(TintDisplay));
        OnPropertyChanged(nameof(Vibrance)); OnPropertyChanged(nameof(VibranceDisplay));
        OnPropertyChanged(nameof(Saturation)); OnPropertyChanged(nameof(SaturationDisplay));
        OnPropertyChanged(nameof(Dehaze)); OnPropertyChanged(nameof(DehazeDisplay));
        OnPropertyChanged(nameof(Denoise)); OnPropertyChanged(nameof(DenoiseDisplay));
        OnPropertyChanged(nameof(Sharpen)); OnPropertyChanged(nameof(SharpenDisplay));
        OnPropertyChanged(nameof(Vignette)); OnPropertyChanged(nameof(VignetteDisplay));
        OnPropertyChanged(nameof(Grain)); OnPropertyChanged(nameof(GrainDisplay));
        OnPropertyChanged(nameof(ChromaticAberration)); OnPropertyChanged(nameof(ChromaticAberrationDisplay));
        OnPropertyChanged(nameof(Distortion)); OnPropertyChanged(nameof(DistortionDisplay));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderCts?.Cancel();
        _upscaleCts?.Cancel();
        _batchCts?.Cancel();
        _onnxCache.Dispose();
    }
}
