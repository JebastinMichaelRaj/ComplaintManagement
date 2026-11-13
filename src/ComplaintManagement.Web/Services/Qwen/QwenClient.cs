using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace ComplaintManagement.Web.Services.Qwen;

/// <summary>
/// Bound from the "Qwen" configuration section. The API key must come from an environment variable
/// (Qwen__ApiKey) or user-secrets, never from a committed file.
/// </summary>
public sealed class QwenOptions
{
    public const string SectionName = "Qwen";
    public string Endpoint { get; set; } = "https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions";
    public string Model { get; set; } = "qwen-plus";
    public string ApiKey { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 45;
    public int MaxRetries { get; set; } = 2;
    public int RetryBaseDelayMs { get; set; } = 500;
    public double Temperature { get; set; } = 0.2;
    public int MaxTokens { get; set; } = 1200;
    public int FeedbackExamples { get; set; } = 3;
    public bool AutoAnalyzeOnSubmit { get; set; } = true;
    public bool AutoDraftAfterAnalysisApproval { get; set; } = true;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Endpoint);
}

public sealed record QwenRequest(string SystemPrompt, string UserPrompt, bool JsonMode = true);

public sealed record QwenCompletion(string Content, string Model, int? PromptTokens, int? CompletionTokens, int DurationMs);

public class QwenException : Exception
{
    public int? StatusCode { get; }
    public QwenException(string message, int? statusCode = null, Exception? inner = null) : base(message, inner) => StatusCode = statusCode;
}

/// <summary>The abstraction every AI feature depends on, so unit tests can substitute a fake.</summary>
public interface IQwenClient
{
    string ModelName { get; }
    Task<QwenCompletion> CompleteAsync(QwenRequest request, CancellationToken ct = default);
}

/// <summary>Calls Qwen through the OpenAI-compatible chat-completions HTTP API (Alibaba Cloud Model Studio / DashScope).</summary>
public sealed class QwenClient : IQwenClient
{
    private readonly HttpClient _http;
    private readonly QwenOptions _options;

    public QwenClient(HttpClient http, IOptions<QwenOptions> options)
    {
        _http = http;
        _options = options.Value;
    }

    public string ModelName => _options.Model;

    public async Task<QwenCompletion> CompleteAsync(QwenRequest request, CancellationToken ct = default)
    {
        if (!_options.IsConfigured) throw new QwenException("Qwen is not configured (set Qwen__ApiKey).");

        var body = JsonSerializer.Serialize(new
        {
            model = _options.Model,
            messages = new object[]
            {
                new { role = "system", content = request.SystemPrompt },
                new { role = "user", content = request.UserPrompt }
            },
            temperature = _options.Temperature,
            max_tokens = _options.MaxTokens,
            response_format = request.JsonMode ? new { type = "json_object" } : null
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });

        var stopwatch = Stopwatch.StartNew();
        QwenException? last = null;
        for (var attempt = 0; attempt <= _options.MaxRetries; attempt++)
        {
            if (attempt > 0) await Task.Delay(_options.RetryBaseDelayMs * (1 << (attempt - 1)), ct);

            // Per-attempt timeout linked to the caller's token.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

                using var response = await _http.SendAsync(message, timeout.Token);
                var raw = await response.Content.ReadAsStringAsync(timeout.Token);

                if (response.IsSuccessStatusCode)
                    return Parse(raw, (int)stopwatch.ElapsedMilliseconds);

                // 429 and 5xx are worth retrying; other 4xx (bad key, bad request) are not.
                var transient = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                last = new QwenException($"Qwen returned HTTP {(int)response.StatusCode}.", (int)response.StatusCode);
                if (!transient) throw last;
            }
            catch (HttpRequestException ex)
            {
                last = new QwenException("Could not reach the Qwen endpoint.", null, ex);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                last = new QwenException($"Qwen did not answer within {_options.TimeoutSeconds}s.");
            }
        }
        throw last ?? new QwenException("Qwen request failed.");
    }

    private QwenCompletion Parse(string raw, int durationMs)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(content)) throw new QwenException("Qwen returned an empty message.");

            int? prompt = null, completion = null;
            if (root.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pi)) prompt = pi;
                if (usage.TryGetProperty("completion_tokens", out var c) && c.TryGetInt32(out var ci)) completion = ci;
            }
            var model = root.TryGetProperty("model", out var m) ? m.GetString() ?? _options.Model : _options.Model;
            return new QwenCompletion(content, model, prompt, completion, durationMs);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new QwenException("Qwen returned a response in an unexpected format.", null, ex);
        }
    }
}
