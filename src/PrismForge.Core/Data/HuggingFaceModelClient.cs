using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace PrismForge.Core.Data;

public sealed record HfModelRepo(
    string Id,
    string Author,
    string ModelName,
    long Downloads,
    long Likes,
    bool IsGated);

public sealed record HfDownloadResult(
    bool Success,
    string? FilePath = null,
    long BytesWritten = 0,
    string? Sha256Prefix = null,
    string? Error = null);

/// <summary>
/// Strictly opt-in HTTPS-only Hugging Face Hub client used exclusively when the user
/// explicitly clicks Download or Verify Token in Settings. Enforces host allowlist.
/// </summary>
public sealed class HuggingFaceModelClient
{
    private static readonly string[] AllowedHostSuffixes =
    [
        "huggingface.co",
        "hf.co",
        "xethub.hf.co"
    ];

    private readonly HttpClient _http;

    public HuggingFaceModelClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(15)
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
    }

    public static bool IsAllowedHost(string host)
    {
        string lower = host.Trim().ToLowerInvariant();
        return AllowedHostSuffixes.Any(suffix => lower == suffix || lower.EndsWith("." + suffix, StringComparison.Ordinal));
    }

    public async Task<(bool Ok, string Message)> VerifyTokenAsync(string token, CancellationToken ct = default)
    {
        string trimmed = token.Trim();
        if (string.IsNullOrEmpty(trimmed)) return (false, "Enter a Hugging Face token first.");

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://huggingface.co/api/whoami-v2");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", trimmed);

        try
        {
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, $"Verification failed (HTTP {(int)resp.StatusCode}).");

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            string name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "authenticated" : "authenticated";
            return (true, $"Verified as @{name}");
        }
        catch (Exception ex)
        {
            return (false, $"Network error: {ex.Message}");
        }
    }

    public async Task<List<HfModelRepo>> SearchOnnxModelsAsync(string query, string? token = null, CancellationToken ct = default)
    {
        string url = $"https://huggingface.co/api/models?search={Uri.EscapeDataString(query)}&filter=onnx&sort=downloads&direction=-1&limit=15";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

        var list = new List<HfModelRepo>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string id = item.TryGetProperty("id", out var idP) ? idP.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(id)) continue;
            var parts = id.Split('/', 2);
            long downloads = item.TryGetProperty("downloads", out var dP) ? dP.GetInt64() : 0;
            long likes = item.TryGetProperty("likes", out var lP) ? lP.GetInt64() : 0;
            bool gated = item.TryGetProperty("gated", out var gP) && gP.ValueKind == JsonValueKind.True;
            list.Add(new HfModelRepo(id, parts.Length > 1 ? parts[0] : "", parts.Length > 1 ? parts[1] : id, downloads, likes, gated));
        }
        return list;
    }

    public async Task<HfDownloadResult> DownloadModelAsync(
        RecommendedModel model,
        string modelsDir,
        string? token = null,
        IProgress<(long Downloaded, long? Total)>? progress = null,
        CancellationToken ct = default)
    {
        var spec = LocalModelRegistry.SupportedModels.FirstOrDefault(s => s.Id == model.TargetSlotId);
        if (spec is null) return new HfDownloadResult(false, Error: "Unknown target model slot.");

        try
        {
            var currentUri = new Uri(model.DownloadUrl);
            HttpResponseMessage? response = null;

            for (int hop = 0; hop < 8; hop++)
            {
                if (currentUri.Scheme != Uri.UriSchemeHttps || !IsAllowedHost(currentUri.Host))
                    return new HfDownloadResult(false, Error: $"Blocked non-allowlisted host: {currentUri.Host}");

                using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
                if (!string.IsNullOrWhiteSpace(token) && currentUri.Host.EndsWith("huggingface.co", StringComparison.OrdinalIgnoreCase))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

                response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is not null)
                {
                    var next = response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location
                        : new Uri(currentUri, response.Headers.Location);
                    response.Dispose();
                    response = null;
                    currentUri = next;
                    continue;
                }
                break;
            }

            if (response is null) return new HfDownloadResult(false, Error: "Too many redirects.");
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                    return new HfDownloadResult(false, Error: $"Download failed (HTTP {(int)response.StatusCode}).");

                Directory.CreateDirectory(modelsDir);
                string destPath = Path.Combine(modelsDir, spec.FileName);
                string tmpPath = destPath + ".tmp";
                long? totalBytes = response.Content.Headers.ContentLength;
                long downloaded = 0;

                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var fileStream = File.Create(tmpPath))
                {
                    var buffer = new byte[64 * 1024];
                    while (true)
                    {
                        int read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                        if (read <= 0) break;
                        await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        hasher.AppendData(buffer, 0, read);
                        downloaded += read;
                        progress?.Report((downloaded, totalBytes));
                    }
                }

                string? headerErr = LocalModelRegistry.ValidateModelHeader(tmpPath, spec.FileName);
                if (headerErr is not null)
                {
                    try { File.Delete(tmpPath); } catch { }
                    return new HfDownloadResult(false, Error: headerErr);
                }

                File.Move(tmpPath, destPath, overwrite: true);
                string shaPrefix = Convert.ToHexString(hasher.GetHashAndReset()[..4]).ToLowerInvariant();
                LocalModelRegistry.SaveManifestEntry(modelsDir, new ModelManifestEntry(
                    spec.Id, model.RepoId, model.FileName, downloaded, shaPrefix,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

                return new HfDownloadResult(true, destPath, downloaded, shaPrefix);
            }
        }
        catch (OperationCanceledException)
        {
            return new HfDownloadResult(false, Error: "Download cancelled.");
        }
        catch (Exception ex)
        {
            return new HfDownloadResult(false, Error: ex.Message);
        }
    }
}
