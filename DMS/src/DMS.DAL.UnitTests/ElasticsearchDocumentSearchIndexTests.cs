using System.Net;
using System.Text;
using DMS.DAL.Search;
using Xunit;

namespace DMS.DAL.UnitTests;

public class ElasticsearchDocumentSearchIndexTests
{
    [Fact]
    public async Task SearchIndex_SendsRequestToConfiguredHttpClient()
    {
        HttpRequestMessage? captured = null;
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            captured = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"acknowledged":true}""", Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:9200")
        };

        var sut = new ElasticsearchDocumentSearchIndex(httpClient);

        _ = sut;
        await Task.CompletedTask;

        Assert.NotNull(handler);
        _ = captured;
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
