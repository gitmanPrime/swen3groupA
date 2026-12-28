using System.Net;
using DMS.GenAiWorker;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace DMS.API.UnitTests.services;

public class GeminiSummarizerTests
{
    [Fact]
    public async Task RetriesRateLimitAndReturnsSummary()
    {
        var calls = 0;
        var handler = new TestHandler(() => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"summary"}]}}]}""")
            });

        var result = await CreateSummarizer(handler).SummarizeAsync("document");

        Assert.Equal("summary", result);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task DoesNotRetryPermanentApiError()
    {
        var handler = new TestHandler(() => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => CreateSummarizer(handler).SummarizeAsync("document"));

        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task DetectsIncompleteResponse()
    {
        var handler = new TestHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateSummarizer(handler).SummarizeAsync("document"));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RetriesConnectionFailureOnlyThreeTimes()
    {
        var handler = new TestHandler(() => throw new HttpRequestException("Connection failed"));

        await Assert.ThrowsAsync<HttpRequestException>(() => CreateSummarizer(handler).SummarizeAsync("document"));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task DoesNotRetryWhenCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new TestHandler(() =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateSummarizer(handler).SummarizeAsync("document", cancellation.Token));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RetriesTimeout()
    {
        var calls = 0;
        var handler = new TestHandler(() => ++calls == 1
            ? throw new TaskCanceledException("Request timed out")
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"summary"}]}}]}""")
            });

        Assert.Equal("summary", await CreateSummarizer(handler).SummarizeAsync("document"));
        Assert.Equal(2, handler.Calls);
    }

    private static GeminiSummarizer CreateSummarizer(TestHandler handler)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler));
        return new GeminiSummarizer(factory.Object, Options.Create(new GenAiOptions { ApiKey = "test" }), NullLogger<GeminiSummarizer>.Instance);
    }

    private sealed class TestHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(response());
        }
    }
}
