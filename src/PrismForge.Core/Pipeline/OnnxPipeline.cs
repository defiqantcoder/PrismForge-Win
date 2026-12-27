using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PrismForge.Core.Models;

namespace PrismForge.Core.Pipeline;

/// <summary>
/// Pure .NET NCHW [1,3,H,W] &lt;-&gt; ARGB conversion helpers, IEEE-754 FP16 codecs,
/// and replicate-edge padding helpers for ONNX vision models.
/// </summary>
public static class OnnxTensorMath
{
    public static float[] ArgbToNchwFloat(int[] pixels, int width, int height)
    {
        int planeSize = width * height;
        if (pixels.Length != planeSize)
            throw new ArgumentException($"Expected {planeSize} pixels, got {pixels.Length}.", nameof(pixels));

        var tensor = new float[3 * planeSize];
        int gOff = planeSize;
        int bOff = planeSize * 2;
        for (int i = 0; i < planeSize; i++)
        {
            int p = pixels[i];
            tensor[i] = ((p >> 16) & 0xFF) / 255f;
            tensor[gOff + i] = ((p >> 8) & 0xFF) / 255f;
            tensor[bOff + i] = (p & 0xFF) / 255f;
        }
        return tensor;
    }

    public static int[] NchwFloatToArgb(ReadOnlySpan<float> tensor, int width, int height)
    {
        int planeSize = width * height;
        if (tensor.Length < 3 * planeSize)
            throw new ArgumentException($"Expected at least {3 * planeSize} floats, got {tensor.Length}.", nameof(tensor));

        var pixels = new int[planeSize];
        int gOff = planeSize;
        int bOff = planeSize * 2;
        for (int i = 0; i < planeSize; i++)
        {
            int r = Math.Clamp((int)MathF.Round(Math.Clamp(tensor[i], 0f, 1f) * 255f), 0, 255);
            int g = Math.Clamp((int)MathF.Round(Math.Clamp(tensor[gOff + i], 0f, 1f) * 255f), 0, 255);
            int b = Math.Clamp((int)MathF.Round(Math.Clamp(tensor[bOff + i], 0f, 1f) * 255f), 0, 255);
            pixels[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
        }
        return pixels;
    }

    public static short FloatToHalf(float value) =>
        BitConverter.HalfToInt16Bits((Half)value);

    public static float HalfToFloat(short half) =>
        (float)BitConverter.Int16BitsToHalf(half);

    public static short[] ArgbToNchwHalf(int[] pixels, int width, int height)
    {
        var floats = ArgbToNchwFloat(pixels, width, height);
        var halfs = new short[floats.Length];
        for (int i = 0; i < floats.Length; i++)
            halfs[i] = FloatToHalf(floats[i]);
        return halfs;
    }

    public static int[] NchwHalfToArgb(ReadOnlySpan<short> tensor, int width, int height)
    {
        int planeSize = width * height;
        if (tensor.Length < 3 * planeSize)
            throw new ArgumentException($"Expected at least {3 * planeSize} halfs, got {tensor.Length}.", nameof(tensor));

        var floats = new float[3 * planeSize];
        for (int i = 0; i < floats.Length; i++)
            floats[i] = HalfToFloat(tensor[i]);
        return NchwFloatToArgb(floats, width, height);
    }

    public static int[] PadReplicateEdgePixels(int[] src, int srcW, int srcH, int targetW, int targetH)
    {
        if (src.Length != srcW * srcH)
            throw new ArgumentException($"Expected {srcW * srcH} pixels, got {src.Length}.", nameof(src));
        int outW = Math.Max(targetW, srcW);
        int outH = Math.Max(targetH, srcH);
        if (outW == srcW && outH == srcH) return src;

        var dst = new int[outW * outH];
        for (int y = 0; y < outH; y++)
        {
            int sy = Math.Min(y, srcH - 1);
            int srcRow = sy * srcW;
            int dstRow = y * outW;
            for (int x = 0; x < outW; x++)
            {
                int sx = Math.Min(x, srcW - 1);
                dst[dstRow + x] = src[srcRow + sx];
            }
        }
        return dst;
    }
}

public sealed class OnnxSessionCache : IDisposable
{
    private readonly record struct CacheKey(string Path, long LastWriteTicks, bool UseGpu);

    private sealed class CacheEntry(InferenceSession session)
    {
        public InferenceSession Session { get; } = session;
        public DateTime LastAccessUtc { get; set; } = DateTime.UtcNow;
    }

    private readonly object _lock = new();
    private readonly Dictionary<CacheKey, CacheEntry> _sessions = new();

    public string? LastError { get; private set; }
    public string ActiveProviderLabel { get; private set; } = "CPU";

    public int CachedSessionCount
    {
        get { lock (_lock) return _sessions.Count; }
    }

    public InferenceSession? GetOrCreate(string modelPath, bool useGpu = false)
    {
        if (!File.Exists(modelPath)) return null;
        var info = new FileInfo(modelPath);
        if (info.Length <= 0) return null;

        var key = new CacheKey(info.FullName, info.LastWriteTimeUtc.Ticks, useGpu);
        lock (_lock)
        {
            if (_sessions.TryGetValue(key, out var existing))
            {
                existing.LastAccessUtc = DateTime.UtcNow;
                return existing.Session;
            }

            var stale = _sessions.Keys.Where(k => string.Equals(k.Path, key.Path, StringComparison.OrdinalIgnoreCase) && k != key).ToList();
            foreach (var s in stale)
            {
                try { _sessions[s].Session.Dispose(); } catch { }
                _sessions.Remove(s);
            }

            try
            {
                var (session, provider) = CreateSessionWithFallback(modelPath, useGpu);
                _sessions[key] = new CacheEntry(session);
                ActiveProviderLabel = provider;
                LastError = null;
                return session;
            }
            catch (Exception ex)
            {
                LastError = $"ONNX model load failed ({info.Name}): {ex.GetType().Name}: {ex.Message}";
                return null;
            }
        }
    }

    /// <summary>
    /// Evicts stale/idle cached ONNX sessions to bound memory usage.
    /// Returns the number of disposed sessions.
    /// </summary>
    public int TrimCache(int maxEntries = 1, TimeSpan? maxIdleAge = null)
    {
        maxEntries = Math.Max(0, maxEntries);
        int evicted = 0;
        var now = DateTime.UtcNow;

        lock (_lock)
        {
            if (maxIdleAge.HasValue)
            {
                var expired = _sessions
                    .Where(kv => (now - kv.Value.LastAccessUtc) >= maxIdleAge.Value)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var key in expired)
                {
                    try { _sessions[key].Session.Dispose(); } catch { }
                    _sessions.Remove(key);
                    evicted++;
                }
            }

            if (_sessions.Count > maxEntries)
            {
                var victims = _sessions
                    .OrderBy(kv => kv.Value.LastAccessUtc)
                    .Take(_sessions.Count - maxEntries)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var key in victims)
                {
                    try { _sessions[key].Session.Dispose(); } catch { }
                    _sessions.Remove(key);
                    evicted++;
                }
            }
        }

        return evicted;
    }

    public void InvalidateByPath(string modelPath)
    {
        string full = Path.GetFullPath(modelPath);
        lock (_lock)
        {
            var keys = _sessions.Keys.Where(k => string.Equals(k.Path, full, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var k in keys)
            {
                try { _sessions[k].Session.Dispose(); } catch { }
                _sessions.Remove(k);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var entry in _sessions.Values)
            {
                try { entry.Session.Dispose(); } catch { }
            }
            _sessions.Clear();
        }
    }

    private static (InferenceSession Session, string ProviderLabel) CreateSessionWithFallback(string modelPath, bool useGpu)
    {
        if (useGpu && OperatingSystem.IsWindows())
        {
            try
            {
                using var dmlOptions = new SessionOptions
                {
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_BASIC
                };
                if (TryAppendDirectML(dmlOptions))
                {
                    return (new InferenceSession(modelPath, dmlOptions), "DirectML");
                }
            }
            catch
            {
                // DirectML unavailable or failed initialization — fall back safely to CPU below.
            }
        }

        using var cpuOptions = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        return (new InferenceSession(modelPath, cpuOptions), "CPU");
    }

    private static bool TryAppendDirectML(SessionOptions options)
    {
        // Guarded via reflection so standard CPU-only Microsoft.ML.OnnxRuntime packages compile cleanly
        // while DirectML-enabled deployments automatically accelerate GPU execution.
        var method = typeof(SessionOptions).GetMethod("AppendExecutionProvider_DML", [typeof(int)]);
        if (method is null) return false;
        method.Invoke(options, [0]);
        return true;
    }
}

public static class OnnxTileInference
{
    public static PixelBuffer? RunTile(InferenceSession session, PixelBuffer tile)
    {
        var inputEntry = session.InputMetadata.FirstOrDefault();
        if (string.IsNullOrEmpty(inputEntry.Key)) return null;

        string inputName = inputEntry.Key;
        var dims = inputEntry.Value.Dimensions;
        int fixedH = dims.Length >= 4 && dims[2] > 0 ? dims[2] : 0;
        int fixedW = dims.Length >= 4 && dims[3] > 0 ? dims[3] : 0;
        bool isFloat16 = inputEntry.Value.ElementType == typeof(Float16);

        int origW = tile.Width;
        int origH = tile.Height;
        int targetW = fixedW > 0 ? fixedW : origW;
        int targetH = fixedH > 0 ? fixedH : origH;

        if (origW > targetW || origH > targetH)
            return RunFixedSubTiled(session, inputName, isFloat16, tile, targetW, targetH);

        var padded = RunSinglePadded(session, inputName, isFloat16, tile, targetW, targetH);
        if (padded is null) return null;
        if (targetW == origW && targetH == origH) return padded;

        float scaleX = padded.Width / (float)targetW;
        float scaleY = padded.Height / (float)targetH;
        int cropW = Math.Clamp((int)MathF.Round(origW * scaleX), 1, padded.Width);
        int cropH = Math.Clamp((int)MathF.Round(origH * scaleY), 1, padded.Height);
        return padded.Crop(0, 0, cropW, cropH);
    }

    private static PixelBuffer? RunFixedSubTiled(
        InferenceSession session,
        string inputName,
        bool isFloat16,
        PixelBuffer source,
        int fixedW,
        int fixedH)
    {
        int subTile = Math.Max(16, Math.Min(fixedW, fixedH));
        int overlap = Math.Min(16, subTile / 4);
        var specs = TileProcessor.ComputeTiles(source.Width, source.Height, subTile, overlap);

        PixelBuffer? output = null;
        int detectedScale = 1;

        foreach (var spec in specs)
        {
            var crop = source.Crop(spec.Left, spec.Top, spec.Width, spec.Height);
            var ran = RunSinglePadded(session, inputName, isFloat16, crop, fixedW, fixedH);
            if (ran is null) return null;

            if (output is null)
            {
                detectedScale = Math.Max(1, (int)MathF.Round(ran.Width / (float)fixedW));
                output = new PixelBuffer(source.Width * detectedScale, source.Height * detectedScale);
            }

            int trimHalf = (overlap * detectedScale) / 2;
            int validW = Math.Clamp(spec.Width * detectedScale, 1, ran.Width);
            int validH = Math.Clamp(spec.Height * detectedScale, 1, ran.Height);
            int cropLeft = spec.Left > 0 ? trimHalf : 0;
            int cropTop = spec.Top > 0 ? trimHalf : 0;
            int cropRightTrim = spec.Right < source.Width ? trimHalf : 0;
            int cropBottomTrim = spec.Bottom < source.Height ? trimHalf : 0;
            int drawW = Math.Max(1, validW - cropLeft - cropRightTrim);
            int drawH = Math.Max(1, validH - cropTop - cropBottomTrim);

            output.BlitFrom(ran, cropLeft, cropTop, spec.Left * detectedScale + cropLeft, spec.Top * detectedScale + cropTop, drawW, drawH);
        }

        return output;
    }

    private static PixelBuffer? RunSinglePadded(
        InferenceSession session,
        string inputName,
        bool isFloat16,
        PixelBuffer tile,
        int targetW,
        int targetH)
    {
        var inputPixels = (tile.Width != targetW || tile.Height != targetH)
            ? OnnxTensorMath.PadReplicateEdgePixels(tile.Pixels, tile.Width, tile.Height, targetW, targetH)
            : tile.Pixels;

        var shape = new[] { 1, 3, targetH, targetW };
        NamedOnnxValue inputValue;

        if (isFloat16)
        {
            var floats = OnnxTensorMath.ArgbToNchwFloat(inputPixels, targetW, targetH);
            var halfData = new Float16[floats.Length];
            for (int i = 0; i < floats.Length; i++)
                halfData[i] = (Float16)floats[i];
            var tensor = new DenseTensor<Float16>(halfData, shape);
            inputValue = NamedOnnxValue.CreateFromTensor(inputName, tensor);
        }
        else
        {
            var floats = OnnxTensorMath.ArgbToNchwFloat(inputPixels, targetW, targetH);
            var tensor = new DenseTensor<float>(floats, shape);
            inputValue = NamedOnnxValue.CreateFromTensor(inputName, tensor);
        }

        using var results = session.Run([inputValue]);
        var first = results.FirstOrDefault();
        if (first is null) return null;

        if (first.Value is Tensor<Float16> halfTensor)
        {
            var dims = halfTensor.Dimensions;
            if (dims.Length != 4 || dims[1] != 3) return null;
            int outH = dims[2];
            int outW = dims[3];
            var arr = halfTensor.ToArray();
            var floats = new float[arr.Length];
            for (int i = 0; i < arr.Length; i++)
                floats[i] = (float)arr[i];
            return new PixelBuffer(outW, outH, OnnxTensorMath.NchwFloatToArgb(floats, outW, outH));
        }

        if (first.Value is Tensor<float> floatTensor)
        {
            var dims = floatTensor.Dimensions;
            if (dims.Length != 4 || dims[1] != 3) return null;
            int outH = dims[2];
            int outW = dims[3];
            var arr = floatTensor.ToArray();
            return new PixelBuffer(outW, outH, OnnxTensorMath.NchwFloatToArgb(arr, outW, outH));
        }

        return null;
    }
}

public sealed class OnnxZeroDceStage
{
    public const string ModelFile = "zero_dce.onnx";

    private readonly string _modelsDir;
    private readonly OnnxSessionCache _cache;
    private readonly Func<bool> _useGpu;

    public string? LastError { get; private set; }

    public OnnxZeroDceStage(string modelsDir, OnnxSessionCache cache, Func<bool>? useGpu = null)
    {
        _modelsDir = modelsDir;
        _cache = cache;
        _useGpu = useGpu ?? (() => false);
    }

    public bool HasInstalledWeights()
    {
        string path = Path.Combine(_modelsDir, ModelFile);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    /// <summary>
    /// Runs optional Zero-DCE ONNX low-light enhancement and blends with source by strengthScale (0..1).
    /// Returns null when weights are missing or inference fails so callers fall back cleanly.
    /// </summary>
    public PixelBuffer? EnhanceBlockingOrNull(PixelBuffer source, float strengthScale)
    {
        LastError = null;
        float blend = Math.Clamp(strengthScale, 0f, 1f);
        if (blend <= 0.01f) return null;

        string modelPath = Path.Combine(_modelsDir, ModelFile);
        if (!File.Exists(modelPath)) return null;

        var session = _cache.GetOrCreate(modelPath, _useGpu());
        if (session is null)
        {
            LastError = _cache.LastError;
            return null;
        }

        try
        {
            var enhanced = OnnxTileInference.RunTile(session, source);
            if (enhanced is null)
            {
                LastError = "Zero-DCE ONNX returned empty output.";
                return null;
            }

            if (enhanced.Width != source.Width || enhanced.Height != source.Height)
                enhanced = enhanced.ResizeBilinear(source.Width, source.Height);

            if (blend >= 0.99f) return enhanced;

            var blended = new int[source.Pixels.Length];
            float inv = 1f - blend;
            for (int i = 0; i < blended.Length; i++)
            {
                int pa = source.Pixels[i];
                int pb = enhanced.Pixels[i];
                int r = Math.Clamp((int)MathF.Round(((pa >> 16) & 0xFF) * inv + ((pb >> 16) & 0xFF) * blend), 0, 255);
                int g = Math.Clamp((int)MathF.Round(((pa >> 8) & 0xFF) * inv + ((pb >> 8) & 0xFF) * blend), 0, 255);
                int b = Math.Clamp((int)MathF.Round((pa & 0xFF) * inv + (pb & 0xFF) * blend), 0, 255);
                blended[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
            }
            return new PixelBuffer(source.Width, source.Height, blended);
        }
        catch (Exception ex)
        {
            LastError = $"Zero-DCE ONNX inference failed: {ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }
}

public sealed class OnnxNafnetDenoiser
{
    public const string ModelFile = "nafnet_denoise.onnx";

    private readonly string _modelsDir;
    private readonly OnnxSessionCache _cache;
    private readonly Func<bool> _useGpu;

    public string? LastError { get; private set; }

    public OnnxNafnetDenoiser(string modelsDir, OnnxSessionCache cache, Func<bool>? useGpu = null)
    {
        _modelsDir = modelsDir;
        _cache = cache;
        _useGpu = useGpu ?? (() => false);
    }

    public bool HasInstalledWeights()
    {
        string path = Path.Combine(_modelsDir, ModelFile);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    public PixelBuffer? DenoiseBlockingOrNull(PixelBuffer source, int denoisePercent)
    {
        LastError = null;
        float blend = Math.Clamp(denoisePercent / 100f, 0f, 1f);
        if (blend <= 0.01f) return null;

        string modelPath = Path.Combine(_modelsDir, ModelFile);
        if (!File.Exists(modelPath)) return null;

        var session = _cache.GetOrCreate(modelPath, _useGpu());
        if (session is null)
        {
            LastError = _cache.LastError;
            return null;
        }

        try
        {
            var output = new PixelBuffer(source.Width, source.Height);
            const int overlap = TileProcessor.DefaultOverlap;
            const int trimHalf = overlap / 2;
            var specs = TileProcessor.ComputeTiles(source.Width, source.Height, TileProcessor.DefaultTileSize, overlap);

            foreach (var spec in specs)
            {
                var crop = source.Crop(spec.Left, spec.Top, spec.Width, spec.Height);
                var rawTile = OnnxTileInference.RunTile(session, crop) ?? crop;
                var normalized = (rawTile.Width != spec.Width || rawTile.Height != spec.Height)
                    ? rawTile.ResizeBilinear(spec.Width, spec.Height)
                    : rawTile;

                int cropLeft = spec.Left > 0 ? trimHalf : 0;
                int cropTop = spec.Top > 0 ? trimHalf : 0;
                int cropRightTrim = spec.Right < source.Width ? trimHalf : 0;
                int cropBottomTrim = spec.Bottom < source.Height ? trimHalf : 0;
                int drawW = Math.Max(1, normalized.Width - cropLeft - cropRightTrim);
                int drawH = Math.Max(1, normalized.Height - cropTop - cropBottomTrim);

                output.BlitFrom(normalized, cropLeft, cropTop, spec.Left + cropLeft, spec.Top + cropTop, drawW, drawH);
            }

            if (blend >= 0.99f) return output;

            var blended = new int[source.Pixels.Length];
            float inv = 1f - blend;
            for (int i = 0; i < blended.Length; i++)
            {
                int pa = source.Pixels[i];
                int pb = output.Pixels[i];
                int r = Math.Clamp((int)MathF.Round(((pa >> 16) & 0xFF) * inv + ((pb >> 16) & 0xFF) * blend), 0, 255);
                int g = Math.Clamp((int)MathF.Round(((pa >> 8) & 0xFF) * inv + ((pb >> 8) & 0xFF) * blend), 0, 255);
                int b = Math.Clamp((int)MathF.Round((pa & 0xFF) * inv + (pb & 0xFF) * blend), 0, 255);
                blended[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
            }
            return new PixelBuffer(source.Width, source.Height, blended);
        }
        catch (Exception ex)
        {
            LastError = $"NAFNet inference failed: {ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }
}

public sealed class OnnxTiledUpscaler : ITiledUpscaler
{
    private readonly string _modelsDir;
    private readonly OnnxSessionCache _cache;
    private readonly TiledSharpenUpscaler _fallback;
    private readonly string? _expectedFileName;
    private readonly Func<bool> _useGpu;

    public UpscaleEngine Engine { get; }
    public string? LastError { get; private set; }

    public OnnxTiledUpscaler(string modelsDir, UpscaleEngine engine, OnnxSessionCache cache, Func<bool>? useGpu = null)
    {
        _modelsDir = modelsDir;
        Engine = engine;
        _cache = cache;
        _useGpu = useGpu ?? (() => false);
        _fallback = new TiledSharpenUpscaler(engine);
        _expectedFileName = engine switch
        {
            UpscaleEngine.RealEsrgan2x => "realesrgan_fast_x2.onnx",
            UpscaleEngine.RealEsrgan4x => "realesrgan_x4.onnx",
            _ => null
        };
    }

    public bool HasInstalledWeights()
    {
        if (_expectedFileName is null) return false;
        string path = Path.Combine(_modelsDir, _expectedFileName);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    public async Task<PixelBuffer> UpscaleTileAsync(PixelBuffer tile, CancellationToken cancellationToken = default)
    {
        LastError = null;
        if (_expectedFileName is null)
            return await _fallback.UpscaleTileAsync(tile, cancellationToken).ConfigureAwait(false);

        string modelPath = Path.Combine(_modelsDir, _expectedFileName);
        if (!File.Exists(modelPath))
            return await _fallback.UpscaleTileAsync(tile, cancellationToken).ConfigureAwait(false);

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var session = _cache.GetOrCreate(modelPath, _useGpu());
            if (session is null)
            {
                LastError = _cache.LastError ?? $"Could not load {_expectedFileName}.";
                return _fallback.UpscaleTileAsync(tile, cancellationToken).GetAwaiter().GetResult();
            }

            try
            {
                var result = OnnxTileInference.RunTile(session, tile);
                if (result is not null) return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LastError = $"ONNX upscale failed ({_expectedFileName}): {ex.GetType().Name}: {ex.Message}";
            }

            return _fallback.UpscaleTileAsync(tile, cancellationToken).GetAwaiter().GetResult();
        }, cancellationToken).ConfigureAwait(false);
    }
}
