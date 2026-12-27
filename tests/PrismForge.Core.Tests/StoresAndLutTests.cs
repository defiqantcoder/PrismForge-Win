using PrismForge.Core.Data;
using PrismForge.Core.Models;
using PrismForge.Core.Pipeline;
using Xunit;

namespace PrismForge.Core.Tests;

public sealed class StoresAndLutTests : IDisposable
{
    private readonly string _tempDir;

    public StoresAndLutTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"prismforge_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void CubeLut_IdentityRoundTripMatchesInput()
    {
        string cube = """
            TITLE "Identity 2x2x2"
            LUT_3D_SIZE 2
            0.0 0.0 0.0
            1.0 0.0 0.0
            0.0 1.0 0.0
            1.0 1.0 0.0
            0.0 0.0 1.0
            1.0 0.0 1.0
            0.0 1.0 1.0
            1.0 1.0 1.0
            """;

        var lut = CubeLut.ParseCube(cube);
        Assert.Equal("Identity 2x2x2", lut.Title);
        Assert.Equal(2, lut.Size);

        lut.SampleTrilinear(0.3f, 0.6f, 0.9f, out float r, out float g, out float b);
        Assert.Equal(0.3f, r, 3);
        Assert.Equal(0.6f, g, 3);
        Assert.Equal(0.9f, b, 3);
    }

    [Fact]
    public void HistoryStore_RoundTripsRecentAndSnapshots()
    {
        var store = new HistoryStore(Path.Combine(_tempDir, "history"));
        var rec = new PersistedPhotoRecord("p1", "test.jpg", @"C:\test.jpg", 4000, 3000, "JPG", "24mm", 12345, 12.0f);
        store.UpsertRecentPhoto(rec);

        var loaded = store.LoadRecentPhotos();
        Assert.Single(loaded);
        Assert.Equal("test.jpg", loaded[0].FileName);

        var snaps = new[]
        {
            new EditSnapshot("s1", "Auto", "exposure +0.12", "12:00:00", EditParams.AutoEnhancePreset)
        };
        store.SaveSnapshotStack("p1", snaps, "s1");
        var stack = store.LoadSnapshotStack("p1");
        Assert.NotNull(stack);
        Assert.Equal("s1", stack!.ActiveSnapshotId);
        Assert.Equal(EditParams.AutoEnhancePreset, stack.Snapshots[0].Params);
    }

    [Fact]
    public void LutRecipeStore_SavesAndDeletesRecipes()
    {
        var store = new LutRecipeStore(Path.Combine(_tempDir, "recipes"));
        var saved = store.SaveRecipe("Warm Film", EditParams.AutoEnhancePreset);
        Assert.Single(store.LoadRecipes());
        Assert.True(store.DeleteRecipe(saved.Id));
        Assert.Empty(store.LoadRecipes());
    }

    [Fact]
    public void UserPreferencesStore_RoundTrips()
    {
        var store = new UserPreferencesStore(Path.Combine(_tempDir, "prefs.json"));
        var prefs = new UserPreferences
        {
            LastExportFormat = ExportFormat.WebP,
            LastExportQuality = 88,
            LocalLlmEnabled = true
        };
        store.Save(prefs);
        var loaded = store.Load();
        Assert.Equal(ExportFormat.WebP, loaded.LastExportFormat);
        Assert.Equal(88, loaded.LastExportQuality);
        Assert.True(loaded.LocalLlmEnabled);
    }

    [Fact]
    public void HuggingFaceAllowlist_RejectsUnexpectedHosts()
    {
        Assert.True(HuggingFaceModelClient.IsAllowedHost("huggingface.co"));
        Assert.True(HuggingFaceModelClient.IsAllowedHost("cdn-lfs.huggingface.co"));
        Assert.True(HuggingFaceModelClient.IsAllowedHost("cas-bridge.xethub.hf.co"));
        Assert.False(HuggingFaceModelClient.IsAllowedHost("evil.example.com"));
        Assert.False(HuggingFaceModelClient.IsAllowedHost("fakehuggingface.co"));
    }

    [Fact]
    public void ValidateModelHeader_RejectsHtmlStubAndSmallFile()
    {
        string stub = Path.Combine(_tempDir, "bad.onnx");
        File.WriteAllText(stub, "<html>error</html>");
        Assert.NotNull(LocalModelRegistry.ValidateModelHeader(stub, "bad.onnx"));

        string bigHtml = Path.Combine(_tempDir, "big_html.onnx");
        File.WriteAllText(bigHtml, "<!DOCTYPE html>" + new string(' ', 120_000));
        Assert.Contains("HTML", LocalModelRegistry.ValidateModelHeader(bigHtml, "big_html.onnx"));
    }

    [Fact]
    public void ExportManager_EstimatesReasonableSizes()
    {
        var meta = new PhotoMetadata("photo.jpg", 4000, 3000);
        float jpg = ExportManager.EstimateFileSizeMb(meta, new ExportSettings(ExportFormat.Jpeg, 95));
        float png = ExportManager.EstimateFileSizeMb(meta, new ExportSettings(ExportFormat.Png, 100));
        Assert.True(jpg > 0.2f);
        Assert.True(png > jpg);
    }
}
