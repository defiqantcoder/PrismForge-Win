using PrismForge.Core.Data;
using PrismForge.Core.Models;
using PrismForge.Core.Pipeline;
using Xunit;

namespace PrismForge.Core.Tests;

public sealed class AuditGapTests : IDisposable
{
    private readonly string _tempDir;

    public AuditGapTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"prismforge_audit_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Heuristics_HandlesNegationWithoutWarmthOrMoody()
    {
        var start = EditParams.AutoEnhancePreset; // warmth = 6
        var noWarm = LocalPromptHeuristics.Interpret("no warmth", start);
        Assert.Equal(0, noWarm.Warmth);

        var notMoody = LocalPromptHeuristics.Interpret("not moody", EditParams.Default);
        Assert.Equal(0f, notMoody.Exposure);
        Assert.Equal(0, notMoody.Contrast);

        var liftNoMoody = LocalPromptHeuristics.Interpret("lift shadows, not moody", EditParams.Default);
        Assert.True(liftNoMoody.Shadows > 0);
        Assert.True(liftNoMoody.Exposure >= 0f);
    }

    [Fact]
    public void Heuristics_ScalesIntensityWithModifiers()
    {
        var subtleWarm = LocalPromptHeuristics.Interpret("slightly warm", EditParams.Default);
        var normalWarm = LocalPromptHeuristics.Interpret("warm", EditParams.Default);
        var strongWarm = LocalPromptHeuristics.Interpret("strongly warm", EditParams.Default);

        Assert.True(subtleWarm.Warmth > 0);
        Assert.True(subtleWarm.Warmth < normalWarm.Warmth);
        Assert.True(strongWarm.Warmth > normalWarm.Warmth);

        var bitBright = LocalPromptHeuristics.Interpret("a bit brighter", EditParams.Default);
        var normalBright = LocalPromptHeuristics.Interpret("brighter", EditParams.Default);
        Assert.True(bitBright.Exposure > 0f);
        Assert.True(bitBright.Exposure < normalBright.Exposure);

        var subtleContrast = LocalPromptHeuristics.Interpret("subtle contrast", EditParams.Default);
        var dramaticContrast = LocalPromptHeuristics.Interpret("dramatic contrast", EditParams.Default);
        Assert.True(subtleContrast.Contrast > 0);
        Assert.True(dramaticContrast.Contrast > subtleContrast.Contrast);
        Assert.Equal(0f, dramaticContrast.Exposure); // dramatic modifies contrast, doesn't darken

        var dramaticMoody = LocalPromptHeuristics.Interpret("dramatic moody", EditParams.Default);
        Assert.True(dramaticMoody.Exposure < -0.18f);
        Assert.True(dramaticMoody.Contrast > 20);
    }

    [Fact]
    public void Heuristics_HandlesMultiClausePromptsAndPreservesBw()
    {
        var multi = LocalPromptHeuristics.Interpret("slightly lift shadows, no warmth, strongly denoise", EditParams.AutoEnhancePreset);
        Assert.True(multi.Shadows > EditParams.AutoEnhancePreset.Shadows);
        Assert.Equal(0, multi.Warmth);
        Assert.True(multi.Denoise > EditParams.AutoEnhancePreset.Denoise + 35);

        var bw = LocalPromptHeuristics.Interpret("black and white, dramatic contrast", EditParams.Default);
        Assert.Equal(-100, bw.Saturation);
        Assert.True(bw.Contrast >= 30);

        var noGrain = LocalPromptHeuristics.Interpret("no grain", EditParams.Default with { Grain = 40 });
        Assert.Equal(0, noGrain.Grain);
        Assert.True(noGrain.Denoise > 0);
    }

    [Fact]
    public async Task LocalLlmBridge_UnreachableLoopbackFallsBackToHeuristics()
    {
        var result = await LocalLlmBridge.InterpretAsync(
            "slightly warm sunset, no grain",
            EditParams.Default,
            enableLocalServer: true,
            endpointUrl: "http://127.0.0.1:59997/v1/chat/completions",
            modelName: "test-model");

        Assert.Equal("Heuristics (fallback)", result.SourceLabel);
        Assert.NotNull(result.Warning);
        Assert.Contains("unreachable", result.Warning!, StringComparison.OrdinalIgnoreCase);
        Assert.True(result.Params.Warmth > 0);
        Assert.Equal(0, result.Params.Grain);
    }

    [Fact]
    public async Task LocalLlmBridge_NonLoopbackIsIgnoredAndUsesOfflineHeuristics()
    {
        var result = await LocalLlmBridge.InterpretAsync(
            "lift shadows",
            EditParams.Default,
            enableLocalServer: true,
            endpointUrl: "https://example.com/v1/chat/completions",
            modelName: "remote-model");

        Assert.Equal("Heuristics", result.SourceLabel);
        Assert.Null(result.Warning);
        Assert.True(result.Params.Shadows > 0);
    }

    [Fact]
    public void LocalModelRegistry_ZeroDceSlotAndValidation()
    {
        var spec = LocalModelRegistry.SupportedModels.FirstOrDefault(s => s.Id == "zero_dce");
        Assert.NotNull(spec);
        Assert.Equal("zero_dce.onnx", spec!.FileName);

        // Missing file fails
        string missing = Path.Combine(_tempDir, "zero_dce.onnx");
        Assert.NotNull(LocalModelRegistry.ValidateModelHeader(missing, "zero_dce.onnx"));

        // Too small fails (< 16 KB)
        string tiny = Path.Combine(_tempDir, "tiny.onnx");
        File.WriteAllBytes(tiny, new byte[4096]);
        Assert.NotNull(LocalModelRegistry.ValidateModelHeader(tiny, "zero_dce.onnx"));

        // HTML redirect stub >= 16 KB still fails
        string html = Path.Combine(_tempDir, "html.onnx");
        File.WriteAllText(html, "<html><body>404</body></html>" + new string(' ', 20_000));
        Assert.Contains("HTML", LocalModelRegistry.ValidateModelHeader(html, "zero_dce.onnx"));

        // Compact binary weights >= 16 KB pass for zero_dce.onnx
        string compact = Path.Combine(_tempDir, "valid_zero_dce.onnx");
        var bytes = new byte[24 * 1024];
        bytes[0] = 0x08; // typical protobuf varint prefix
        bytes[1] = 0x07;
        File.WriteAllBytes(compact, bytes);
        Assert.Null(LocalModelRegistry.ValidateModelHeader(compact, "zero_dce.onnx"));

        // VerifyInstalledModel reports invalid when missing
        var verify = LocalModelRegistry.VerifyInstalledModel(_tempDir, "zero_dce");
        Assert.False(verify.IsValid);
    }

    [Fact]
    public void OnnxSessionCacheAndZeroDceStage_SafeWhenEmptyOrMissing()
    {
        using var cache = new OnnxSessionCache();
        Assert.Equal(0, cache.CachedSessionCount);
        Assert.Equal(0, cache.TrimCache(0));
        Assert.Null(cache.GetOrCreate(Path.Combine(_tempDir, "nonexistent.onnx"), useGpu: true));

        var stage = new OnnxZeroDceStage(_tempDir, cache, () => true);
        Assert.False(stage.HasInstalledWeights());

        var buf = new PixelBuffer(8, 8);
        Assert.Null(stage.EnhanceBlockingOrNull(buf, 0.75f));

        // CielabClaheEnhancer still enhances dark images cleanly via Zero-DCE curve fallback
        string? seenColorLabel = null;
        var enhancer = new CielabClaheEnhancer(null, t => seenColorLabel = t.ColorEngineLabel, stage);
        var enhanced = enhancer.Enhance(buf, EditParams.StartupAutoEnhance);
        Assert.Equal(8, enhanced.Width);
        Assert.Equal("CIELAB CLAHE", seenColorLabel);
    }

    [Fact]
    public void RawFormats_RecognizesAllSupportedCameraExtensions()
    {
        string[] raws = [".dng", ".DNG", ".cr2", ".cr3", ".nef", ".arw", ".raf", ".orf", ".rw2"];
        foreach (var ext in raws)
            Assert.True(RawFormats.IsRawExtension($"IMG_001{ext}"));

        Assert.False(RawFormats.IsRawExtension("photo.jpg"));
        Assert.False(RawFormats.IsRawExtension("photo.png"));
        Assert.False(RawFormats.IsRawExtension(null));
        Assert.IsType<SkiaImageDecoder>(PixelBuffer.DefaultDecoder);
    }
}
