using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace DMS.IntegrationTests;

public class DocumentWorkflowTests
{
    private const string ApiBaseUrl = "http://localhost:8081";
    private const string SearchTerm = "sunflower";
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan PollingInterval = TimeSpan.FromSeconds(2);

    private static async Task<Guid> UploadDocumentAsync(
        HttpClient client,
        byte[] fileContent,
        string fileName,
        string description,
        CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();

        var file = new ByteArrayContent(fileContent);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");

        form.Add(file, "file", fileName);
        form.Add(new StringContent(description), "description");

        using var response = await client.PostAsync(
            "/api/documents", form, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var document = await response.Content
            .ReadFromJsonAsync<DocumentResponse>(
                cancellationToken: cancellationToken);

        Assert.NotNull(document);
        Assert.NotEqual(Guid.Empty, document.Id);

        return document.Id;
    }

    private static async Task WaitForDocumentToBeSearchableAsync(
        HttpClient client,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        using var timeoutCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeoutCts.CancelAfter(SearchTimeout);

        var searchUrl =
            $"/api/documents/search?q={Uri.EscapeDataString(SearchTerm)}";

        try
        {
            while (true)
            {
                var results = await client.GetFromJsonAsync<DocumentResponse[]>(
                    searchUrl, timeoutCts.Token);

                Assert.NotNull(results);

                if (results.Any(document => document.Id == documentId))
                {
                    return;
                }

                await Task.Delay(PollingInterval, timeoutCts.Token);
            }
        }
        catch (OperationCanceledException ex)
            when (timeoutCts.IsCancellationRequested &&
                  !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Document {documentId} did not become searchable for " +
                $"'{SearchTerm}' within {SearchTimeout.TotalSeconds} seconds.",
                ex);
        }
    }

    private sealed record DocumentResponse(
        Guid Id,
        string FileName,
        string ContentType,
        long FileSize,
        string? Description);
}