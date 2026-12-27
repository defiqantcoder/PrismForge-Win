using PrismForge.Core.Models;

namespace PrismForge.Core.Data;

public static class SampleGallery
{
    public static IReadOnlyList<GalleryPhoto> Items { get; } =
    [
        new("sample_coast", "IMG_20261108_1422.RAW", "RAW", "12.2MP", "Today", 12.2f, 0,
            4032, 5040, "24mm • f/1.8 • ISO 80", "sample_coast.png", null, "Coastal cliffs at sunset"),
        new("sample_alpine", "IMG_2026_1102.RAW", "RAW", "4K", "2d ago", 16.0f, 1,
            3840, 2880, "35mm • f/4.0 • ISO 100", "sample_alpine.png", null, "Alpine mountain peaks"),
        new("sample_portrait", "DSC_0849.DNG", "DNG", "24MP", "4d ago", 24.0f, 2,
            4000, 6000, "50mm • f/2.0 • ISO 200", "sample_portrait.png", null, "Natural light portrait"),
        new("sample_street", "PXL_2026_0914.WEBP", "WEBP", "12MP", "1w ago", 12.0f, 3,
            3024, 4032, "28mm • f/1.7 • ISO 1600", "sample_street.png", null, "Night street scene"),
        new("sample_arch", "ARW_4410.RAW", "RAW", "42MP", "2w ago", 42.0f, 4,
            5304, 7952, "24mm • f/5.6 • ISO 125", "sample_arch.png", null, "Concrete architecture at dusk"),
        new("sample_macro", "MACRO_0218.DNG", "DNG", "48MP", "3w ago", 48.0f, 5,
            6000, 8000, "90mm • f/8.0 • ISO 64", "sample_macro.png", null, "Coastal rock macro texture")
    ];

    public static IReadOnlyList<string> DefaultPromptSuggestions { get; } =
    [
        "Lift shadows & warm sunset",
        "De-noise and sharpen portrait",
        "Recover overcast sky",
        "Natural golden hour glow",
        "Moody monochrome contrast"
    ];
}
