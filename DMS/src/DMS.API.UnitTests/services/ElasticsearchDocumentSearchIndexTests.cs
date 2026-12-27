using System.Net;
using System.Text.Json;
using DMS.BLL.Exceptions;
using DMS.DAL.Search;

namespace DMS.API.UnitTests.services;

public class ElasticsearchDocumentSearchIndexTests
{
    [Fact]
    public async Task SearchIdsAsync_ValidResponse_ReturnsDocumentIds()
    {
        var id = Guid.NewGuid();

        var json = JsonSerializer.Serialize(new
        {
            hits = new
            {
                hits = new[]
                {
                    new { _source = new { documentId = id } }
                }
            }
        });

        using var client = CreateClient(() => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json)
        });

        var searchIndex = new ElasticsearchDocumentSearchIndex(client);

        var result = await searchIndex.SearchIdsAsync(
            "document", CancellationToken.None);

        Assert.Single(result);
        Assert.Equal(id, result[0]);
    }

    [Fact]
    public async Task SearchIdsAsync_NoResults_ReturnsEmptyList()
    {
        using var client = CreateClient(() => new(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"hits":{"hits":[]}}""")
        });

        var searchIndex = new ElasticsearchDocumentSearchIndex(client);

        var result = await searchIndex.SearchIdsAsync(
            "document", CancellationToken.None);

        Assert.Empty(result);
    }

    [Theory]
    [InlineData("invalid json")]
    [InlineData("{}")]
    [InlineData("""{"hits":{}}""")]
    [InlineData("""{"hits":{"hits":{}}}""")]
    [InlineData("""{"hits":{"hits":[{}]}}""")]
    [InlineData("""{"hits":{"hits":[{"_source":{}}]}}""")]
    [InlineData("""{"hits":{"hits":[{"_source":{"documentId":"invalid"}}]}}""")]
    public async Task SearchIdsAsync_InvalidResponse_ThrowsSearchServiceException(
        string json)
    {
        using var client = CreateClient(() => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json)
        });

        var searchIndex = new ElasticsearchDocumentSearchIndex(client);

        var exception = await Assert.ThrowsAsync<SearchServiceException>(
            () => searchIndex.SearchIdsAsync(
                "document", CancellationToken.None));

        Assert.IsAssignableFrom<JsonException>(exception.InnerException);
    }

    [Fact]
    public async Task SearchIdsAsync_ServiceUnavailable_ThrowsSearchServiceException()
    {
        using var client = CreateClient(
            () => new(HttpStatusCode.ServiceUnavailable));

        var searchIndex = new ElasticsearchDocumentSearchIndex(client);

        var exception = await Assert.ThrowsAsync<SearchServiceException>(
            () => searchIndex.SearchIdsAsync(
                "document", CancellationToken.None));

        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Fact]
    public async Task SearchIdsAsync_Timeout_ThrowsSearchServiceException()
    {
        using var client = CreateClient(
            () => throw new TaskCanceledException("Request timed out."));

        var searchIndex = new ElasticsearchDocumentSearchIndex(client);

        var exception = await Assert.ThrowsAsync<SearchServiceException>(
            () => searchIndex.SearchIdsAsync(
                "document", CancellationToken.None));

        Assert.IsAssignableFrom<OperationCanceledException>(
            exception.InnerException);
    }

    [Fact]
    public async Task SearchIdsAsync_CallerCancellation_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();

        using var client = CreateClient(() =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        var searchIndex = new ElasticsearchDocumentSearchIndex(client);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => searchIndex.SearchIdsAsync(
                "document", cancellation.Token));
    }

    private static HttpClient CreateClient(Func<HttpResponseMessage> response)
    {
        return new HttpClient(new TestHandler(response))
        {
            BaseAddress = new Uri("http://localhost:9200/")
        };
    }

    private sealed class TestHandler(Func<HttpResponseMessage> response)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(response());
        }
    }
}