using System.Net.Http.Json;
using System.Text.Json;
using DMS.BLL.Interfaces.Repositories;
using DMS.BLL.Exceptions;

namespace DMS.DAL.Search;

public sealed class ElasticsearchDocumentSearchIndex(HttpClient client)
    : IDocumentSearchIndex
{
    public async Task<IReadOnlyList<Guid>> SearchIdsAsync(
        string query, CancellationToken cancellationToken)
    {
        try
        {
            var request = new
            {
                size = 50,
                query = new { match = new { text = query } }
            };

            using var response = await client.PostAsJsonAsync(
                "_search?_source=documentId", request, cancellationToken);

            response.EnsureSuccessStatusCode();

            await using var content =
                await response.Content.ReadAsStreamAsync(cancellationToken);

            using var result = await JsonDocument.ParseAsync(
                content, cancellationToken: cancellationToken);

            var ids = new List<Guid>();

            if (result.RootElement.ValueKind != JsonValueKind.Object ||
                !result.RootElement.TryGetProperty("hits", out var hits) ||
                hits.ValueKind != JsonValueKind.Object ||
                !hits.TryGetProperty("hits", out var documents) ||
                documents.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException(
                    "Elasticsearch response contains an invalid hits structure.");
            }

            foreach (var hit in documents.EnumerateArray())
            {
                if (hit.ValueKind != JsonValueKind.Object ||
                    !hit.TryGetProperty("_source", out var source) ||
                    source.ValueKind != JsonValueKind.Object ||
                    !source.TryGetProperty("documentId", out var documentId) ||
                    documentId.ValueKind != JsonValueKind.String ||
                    !documentId.TryGetGuid(out var id))
                {
                    throw new JsonException(
                        "Elasticsearch result contains an invalid document ID.");
                }

                ids.Add(id);
            }

            return ids;
        }
        catch (HttpRequestException ex)
        {
            throw new SearchServiceException(
                "The search service is currently unavailable.", ex);
        }
        catch (OperationCanceledException ex)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new SearchServiceException(
                "The search service request timed out.", ex);
        }
        catch (JsonException ex)
        {
            throw new SearchServiceException(
                "The search service returned an invalid response.", ex);
        }
    }
}