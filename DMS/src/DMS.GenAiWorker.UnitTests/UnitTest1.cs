using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using DMS.GenAiWorker;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace DMS.GenAiWorker.UnitTests;

public sealed class GeminiSummarizerTests
{
    private static GenAiOptions ValidOptions() => new()
    {
        ApiKey = "test-key",
        Model = "gemini-3.5-flash-lite",
        BaseUrl = "https://example.test/v1beta",
        TimeoutSeconds = 30,
        MaxInputCharacters = 30_000
    };

    private static GeminiSummarizer CreateSut(
        HttpMessageHandler handler,
        GenAiOptions? options = null)
    {
        var factory = new FakeHttpClientFactory(handler);
        var opts = Options.Create(options ?? ValidOptions());
        return new GeminiSummarizer(factory, opts, NullLogger<GeminiSummarizer>.Instance);
    }

    [Fact]
    public void GenAiOptions_HasExpectedDefaults()
    {
        var options = new GenAiOptions();

        Assert.Equal(string.Empty, options.ApiKey);
        Assert.Equal("gemini-3.5-flash-lite", options.Model);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta", options.BaseUrl);
        Assert.Equal(120, options.TimeoutSeconds);
        Assert.Equal(30_000, options.MaxInputCharacters);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    public async Task SummarizeAsync_EmptyOrWhitespaceText_ThrowsArgumentException(string input)
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP should not be called."));
        var sut = CreateSut(handler);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.SummarizeAsync(input, CancellationToken.None));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task SummarizeAsync_MissingApiKey_ThrowsInvalidOperationException()
    {
        var options = ValidOptions();
        options.ApiKey = " ";
        var handler = new FakeHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP should not be called."));
        var sut = CreateSut(handler, options);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.SummarizeAsync("Rechnung 2026-12", CancellationToken.None));
    }

    [Fact]
    public async Task SummarizeAsync_MissingBaseUrlOrModel_ThrowsInvalidOperationException()
    {
        var options = ValidOptions();
        options.Model = "";
        var handler = new FakeHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP should not be called."));
        var sut = CreateSut(handler, options);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.SummarizeAsync("Rechnung 2026-12", CancellationToken.None));
    }

    [Fact]
    public async Task SummarizeAsync_ValidResponse_ReturnsTrimmedSummaryAndSendsApiKeyHeader()
    {
        var json = """
            {
              "candidates": [
                {
                  "finishReason": "STOP",
                  "content": {
                    "parts": [
                      { "text": "  Kurze Zusammenfassung.  " }
                    ]
                  }
                }
              ]
            }
            """;

        HttpRequestMessage? capturedRequest = null;
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            capturedRequest = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        var sut = CreateSut(handler);
        var result = await sut.SummarizeAsync("Rechnung über 100 EUR", CancellationToken.None);

        Assert.Equal("Kurze Zusammenfassung.", result);
        Assert.Equal(1, handler.CallCount);
        Assert.NotNull(capturedRequest);
        Assert.Equal("test-key", capturedRequest!.Headers.GetValues("x-goog-api-key").Single());
        Assert.Equal(
            "https://example.test/v1beta/models/gemini-3.5-flash-lite:generateContent",
            capturedRequest.RequestUri!.ToString());
    }

    [Fact]
    public async Task SummarizeAsync_TruncatesInputWhenExceedingMaxInputCharacters()
    {
        var options = ValidOptions();
        options.MaxInputCharacters = 10;

        string? capturedBody = null;
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = req.Content is null
                ? null
                : await req.Content.ReadAsStringAsync(ct);

            var json = """{"candidates":[{"content":{"parts":[{"text":"OK"}]}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        var sut = CreateSut(handler, options);
        var result = await sut.SummarizeAsync("0123456789ABCDEFGHIJ", CancellationToken.None);

        Assert.Equal("OK", result);
        Assert.NotNull(capturedBody);
        Assert.Contains("truncated due to length limits", capturedBody);
        Assert.Contains("0123456789", capturedBody);
        Assert.DoesNotContain("ABCDEFGHIJ", capturedBody);
    }

    [Fact]
    public async Task SummarizeAsync_Transient429_RetriesAndSucceeds()
    {
        FakeHttpMessageHandler? handler = null;
        handler = new FakeHttpMessageHandler((_, _) =>
        {
            if (handler!.CallCount == 1)
            {
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)429)
                {
                    Content = new StringContent("rate limit", Encoding.UTF8, "text/plain")
                });
            }

            var json = """{"candidates":[{"content":{"parts":[{"text":"Nach Retry OK"}]}}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        var sut = CreateSut(handler);
        var result = await sut.SummarizeAsync("Text", CancellationToken.None);

        Assert.Equal("Nach Retry OK", result);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task SummarizeAsync_Persistent503_RetriesMaxThreeTimesAndThrows()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("unavailable", Encoding.UTF8, "text/plain")
            }));

        var sut = CreateSut(handler);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            sut.SummarizeAsync("Text", CancellationToken.None));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task SummarizeAsync_SendTimeout_ThrowsTimeoutException()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            throw new TaskCanceledException("request timeout"));
        var sut = CreateSut(handler);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            sut.SummarizeAsync("Text", CancellationToken.None));
    }

    [Fact]
    public async Task SummarizeAsync_EmptyResponseBody_ThrowsInvalidOperationException()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("   ", Encoding.UTF8, "application/json")
            }));

        var sut = CreateSut(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.SummarizeAsync("Text", CancellationToken.None));
    }

    [Theory]
    [InlineData("{not-json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"candidates":[]}""")]
    [InlineData("""{"candidates":[null]}""")]
    [InlineData("""{"candidates":[{"content":{}}]}""")]
    [InlineData("""{"candidates":[{"content":{"parts":[]}}]}""")]
    [InlineData("""{"candidates":[{"content":{"parts":[{}]}}]}""")]
    [InlineData("""{"candidates":[{"content":{"parts":[{"text":"   "}]}}]}""")]
    public async Task SummarizeAsync_InvalidPayloads_ThrowsInvalidOperationException(string payload)
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            }));

        var sut = CreateSut(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.SummarizeAsync("Text", CancellationToken.None));
    }

    [Fact]
    public async Task SummarizeAsync_ClientError400_DoesNotRetryAndThrowsHttpRequestException()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("bad request", Encoding.UTF8, "text/plain")
            }));

        var sut = CreateSut(handler);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            sut.SummarizeAsync("Text", CancellationToken.None));
        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal(1, handler.CallCount);
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return responder(request, cancellationToken);
        }
    }
}
