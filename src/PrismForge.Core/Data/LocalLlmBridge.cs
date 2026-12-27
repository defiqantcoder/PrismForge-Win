using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using PrismForge.Core.Models;
using PrismForge.Core.Pipeline;

namespace PrismForge.Core.Data;

public sealed record PromptInterpretResult(
    EditParams Params,
    string SourceLabel,
    string RawJson,
    long LatencyMs,
    string? Warning = null);

/// <summary>
/// Strictly privacy-first prompt interpreter:
/// Uses instant offline LocalPromptHeuristics by default, or optionally sends text-only prompts
/// to a user-configured loopback OpenAI-compatible local server (Ollama / LM Studio / PocketPal).
/// Never transmits image bytes or contacts external hosts.
/// </summary>
public sealed class LocalLlmBridge
{
    private static readonly HttpClient LoopbackClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public static bool IsAllowedLoopbackEndpoint(string endpointUrl)
    {
        if (!Uri.TryCreate(endpointUrl, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        return uri.IsLoopback;
    }

    public static async Task<PromptInterpretResult> InterpretAsync(
        string prompt,
        EditParams current,
        bool enableLocalServer,
        string? endpointUrl,
        string? modelName,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();

        if (enableLocalServer && !string.IsNullOrWhiteSpace(endpointUrl) && IsAllowedLoopbackEndpoint(endpointUrl))
        {
            try
            {
                var payload = new
                {
                    model = string.IsNullOrWhiteSpace(modelName) ? "local-model" : modelName.Trim(),
                    temperature = 0.2,
                    messages = new[]
                    {
                        new { role = "system", content = EditParamsJsonParser.SystemPrompt },
                        new { role = "user", content = prompt }
                    }
                };

                using var response = await LoopbackClient.PostAsJsonAsync(endpointUrl.Trim(), payload, cancellationToken)
                    .ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    var raw = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(raw);
                    string? content = doc.RootElement
                        .GetProperty("choices")[0]
                        .GetProperty("message")
                        .GetProperty("content")
                        .GetString();

                    if (content is not null)
                    {
                        var parsed = EditParamsJsonParser.ParseEditParamsJson(content, current);
                        if (parsed is not null)
                        {
                            sw.Stop();
                            return new PromptInterpretResult(
                                parsed,
                                "Local LLM",
                                EditParamsJsonParser.ParamsToJson(parsed),
                                sw.ElapsedMilliseconds);
                        }
                    }

                    var parseFallback = LocalPromptHeuristics.Interpret(prompt, current);
                    sw.Stop();
                    return new PromptInterpretResult(
                        parseFallback,
                        "Heuristics (fallback)",
                        EditParamsJsonParser.ParamsToJson(parseFallback),
                        sw.ElapsedMilliseconds,
                        "Local LLM returned invalid JSON; used offline heuristics.");
                }

                var statusFallback = LocalPromptHeuristics.Interpret(prompt, current);
                sw.Stop();
                return new PromptInterpretResult(
                    statusFallback,
                    "Heuristics (fallback)",
                    EditParamsJsonParser.ParamsToJson(statusFallback),
                    sw.ElapsedMilliseconds,
                    $"Local LLM returned HTTP {(int)response.StatusCode}; used offline heuristics.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var fallback = LocalPromptHeuristics.Interpret(prompt, current);
                sw.Stop();
                return new PromptInterpretResult(
                    fallback,
                    "Heuristics (fallback)",
                    EditParamsJsonParser.ParamsToJson(fallback),
                    sw.ElapsedMilliseconds,
                    $"Local LLM unreachable ({ex.Message}); used offline heuristics.");
            }
        }

        var heuristic = LocalPromptHeuristics.Interpret(prompt, current);
        sw.Stop();
        return new PromptInterpretResult(
            heuristic,
            "Heuristics",
            EditParamsJsonParser.ParamsToJson(heuristic),
            sw.ElapsedMilliseconds);
    }
}
