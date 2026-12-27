# PrismForge-Win

A 100% offline, privacy-first native Windows photo enhancement studio ported from PrismForge (Android) to **.NET 10 + WPF**.

## Features
- **Non-Destructive Two-Pane Dark-Room Editor:** Obsidian Dark studio UI (`#0D0E12`), interactive Before/After split canvas, zoom/pan, live 32-bin RGB + luminance histogram, and undo/redo history stack.
- **Image Pipeline:**
  - Pure .NET **CIELAB CLAHE** with black-point anchor, S-curve, skin-safe vibrance, deterministic luminance grain, vignette, and unsharp mask.
  - Optional **Zero-DCE** (`zero_dce.onnx`), **NAFNet** (`nafnet_denoise.onnx`), and **Real-ESRGAN 2x/4x** (`realesrgan_fast_x2.onnx`, `realesrgan_x4.onnx`) via **ONNX Runtime** with `512×512` overlapping tiling, LRU session cache trimming, reflection-guarded DirectML GPU acceleration, and automatic pure-.NET fallbacks.
  - **Stage Isolation (A/B Bypass)** to toggle between the full pipeline and raw `ColorMatrix` sliders.
- **RAW / DNG Decoding:** `IImageDecoder` abstraction backed by SkiaSharp with a Windows **WIC** (`BitmapDecoder`) fallback for `.dng`, `.cr2`, `.cr3`, `.nef`, `.arw`, `.raf`, `.orf`, and `.rw2`.
- **AI Prompt & Recipes:** Instant offline `LocalPromptHeuristics` (multi-clause prompts, negation, intensity modifiers), optional loopback-only OpenAI-compatible local LLM bridge (`127.0.0.1` / `localhost`), saved recipes, and Adobe/Iridas `.cube` 3D LUT import with trilinear interpolation.
- **Privacy & Security:** Zero cloud photo processing, EXIF/GPS stripped by default on JPEG/PNG/WebP export, Windows **DPAPI** encryption for optional Hugging Face tokens, and opt-in HTTPS-only allowlisted model downloads.

## Build & Test
```powershell
dotnet restore PrismForge.Win.slnx
dotnet build PrismForge.Win.slnx -c Release --no-restore
dotnet test tests\PrismForge.Core.Tests\PrismForge.Core.Tests.csproj -c Release --no-build
```

## Run
```powershell
dotnet run --project src\PrismForge.App\PrismForge.App.csproj -c Release
```
