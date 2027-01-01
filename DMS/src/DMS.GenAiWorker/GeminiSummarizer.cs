using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DMS.GenAiWorker
{
    public class GeminiSummarizer(
        IHttpClientFactory httpClientFactory,
        IOptions<GenAiOptions> options,
        ILogger<GeminiSummarizer> logger) : IGenAiSummarizer
    {
        private readonly GenAiOptions _options = options.Value;

        public async Task<string> SummarizeAsync(string extractedText, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(extractedText))
            {
                throw new ArgumentException("Extracted text must not be empty.", nameof(extractedText));
            }

            if (string.IsNullOrWhiteSpace(_options.ApiKey))
            {
                logger.LogError("Gemini API key is missing in configuration.");
                throw new InvalidOperationException("GenAI ApiKey is not configured.");
            }

            if (string.IsNullOrWhiteSpace(_options.BaseUrl) || string.IsNullOrWhiteSpace(_options.Model))
            {
                logger.LogError("Gemini BaseUrl or Model is missing in configuration.");
                throw new InvalidOperationException("GenAI BaseUrl and Model must be configured.");
            }

            var maxChars = _options.MaxInputCharacters > 0 ? _options.MaxInputCharacters : extractedText.Length;
            var wasTruncated = extractedText.Length > maxChars;
            var inputText = wasTruncated ? extractedText[..maxChars] : extractedText;

            if (wasTruncated)
            {
                logger.LogInformation(
                    "Truncating extracted text from {OriginalLength} to {MaxLength} characters before sending to Gemini.",
                    extractedText.Length,
                    maxChars);
            }

            var prompt = BuildPrompt(inputText, wasTruncated);
            var endpoint = $"{_options.BaseUrl.TrimEnd('/')}/models/{_options.Model.Trim()}:generateContent";

            var payload = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new[]
                        {
                            new { text = prompt }
                        }
                    }
                }
            };

            var client = httpClientFactory.CreateClient(nameof(GeminiSummarizer));
            if (_options.TimeoutSeconds > 0)
            {
                client.Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds);
            }

            var requestBody = JsonSerializer.Serialize(payload);

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await RequestSummaryAsync();
                }
                catch (Exception exception) when (
                    attempt < 3 &&
                    !cancellationToken.IsCancellationRequested &&
                    (exception is TimeoutException ||
                     (exception is HttpRequestException http &&
                      (http.StatusCode is null or HttpStatusCode.TooManyRequests ||
                       (int)http.StatusCode.GetValueOrDefault() >= 500))))
                {
                    logger.LogWarning(
                        "Temporary GenAI request failure on attempt {Attempt} for model {Model} (status {StatusCode}). Retrying.",
                        attempt, _options.Model, (exception as HttpRequestException)?.StatusCode);
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                }
            }

            async Task<string> RequestSummaryAsync()
            {

                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.TryAddWithoutValidation("x-goog-api-key", _options.ApiKey);
                request.Content = new StringContent(
                JsonSerializer.Serialize(payload),
                Encoding.UTF8,
                "application/json");

                HttpResponseMessage response;
                try
                {
                    response = await client.SendAsync(request, cancellationToken);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(
                        "Gemini API request timed out after {TimeoutSeconds} seconds for model {Model}.",
                        client.Timeout.TotalSeconds,
                        _options.Model);
                    throw new TimeoutException($"Gemini API request timed out after {client.Timeout.TotalSeconds} seconds.");
                }
                catch (HttpRequestException)
                {
                    logger.LogError("Network or HTTP error while calling Gemini API for model {Model}.", _options.Model);
                    throw;
                }

                using (response)
                {
                    string responseBody;
                    try
                    {
                        responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        logger.LogError("Timed out while reading Gemini API response body for model {Model}.", _options.Model);
                        throw new TimeoutException("Timed out while reading Gemini API response body.");
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        logger.LogError(
                            "Gemini API request failed with status {StatusCode} for model {Model}.",
                            (int)response.StatusCode,
                            _options.Model);

                        throw new HttpRequestException(
                            $"Gemini API request failed with status {(int)response.StatusCode} ({response.ReasonPhrase}).",
                            null,
                            response.StatusCode);
                    }

                    if (string.IsNullOrWhiteSpace(responseBody))
                    {
                        logger.LogError("Gemini API returned an empty response body with status {StatusCode}.", (int)response.StatusCode);
                        throw new InvalidOperationException("Gemini API returned an empty response body.");
                    }

                    var summary = ExtractSummaryFromResponse(responseBody, logger);
                    if (string.IsNullOrWhiteSpace(summary))
                    {
                        logger.LogError("Gemini API response did not contain a valid non-empty summary text.");
                        throw new InvalidOperationException("Gemini API returned an empty or invalid summary.");
                    }

                    return summary.Trim();
                }
            }
        }

        private static string BuildPrompt(string text, bool wasTruncated)
        {
            var truncationNote = wasTruncated
                ? "\nNote: The extracted document text was truncated due to length limits.\n"
                : string.Empty;

            return $"""
                Summarize the following document text concisely and factually in the same language as the text.
                Do not invent facts that are not present in the text.
                {truncationNote}
                Document text:
                {text}
                """;
        }

        private static string? ExtractSummaryFromResponse(string json, ILogger logger)
        {
            JsonDocument doc;

            try
            {
                doc = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                logger.LogError("Failed to parse JSON response from Gemini API.");
                throw new InvalidOperationException("Gemini API returned malformed JSON.", ex);
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    logger.LogWarning("Gemini API JSON root is not an object.");
                    return null;
                }

                if (!root.TryGetProperty("candidates", out var candidates) ||
                    candidates.ValueKind != JsonValueKind.Array ||
                    candidates.GetArrayLength() == 0)
                {
                    logger.LogWarning("Gemini API response contains no candidates.");
                    return null;
                }

                var firstCandidate = candidates[0];
                if (firstCandidate.ValueKind != JsonValueKind.Object)
                {
                    logger.LogWarning("First candidate in Gemini API response is not an object.");
                    return null;
                }

                if (firstCandidate.TryGetProperty("finishReason", out var finishReason) &&
                    finishReason.ValueKind == JsonValueKind.String)
                {
                    logger.LogDebug("Gemini candidate finished with reason {FinishReason}.", finishReason.GetString());
                }

                if (!firstCandidate.TryGetProperty("content", out var content) ||
                    content.ValueKind != JsonValueKind.Object ||
                    !content.TryGetProperty("parts", out var parts) ||
                    parts.ValueKind != JsonValueKind.Array ||
                    parts.GetArrayLength() == 0)
                {
                    logger.LogWarning("Gemini candidate is missing content or parts.");
                    return null;
                }

                if (!parts[0].TryGetProperty("text", out var textElement) ||
                    textElement.ValueKind != JsonValueKind.String)
                {
                    logger.LogWarning("First part in Gemini candidate is missing a string text field.");
                    return null;
                }

                return textElement.GetString();
            }
        }
    }
}