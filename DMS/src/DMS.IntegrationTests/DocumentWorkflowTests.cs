using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DMS.IntegrationTests.Keycloak;

namespace DMS.IntegrationTests;

public class DocumentWorkflowTests
{
    private const string ApiBaseUrl = "http://localhost:8081";
    private const string SearchTerm = "sunflower";
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan PollingInterval = TimeSpan.FromSeconds(2);
    private static readonly HttpClient ElasticsearchClient = new()
    {
        BaseAddress = new Uri("http://127.0.0.1:9200/"),
        Timeout = TimeSpan.FromSeconds(15)
    };

    private const string ElasticsearchIndex = "dms-documents";

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UploadDocument_ShouldBecomeSearchableAndRetrievable()
    {
        // Arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var cancellationToken = cts.Token;

        using var client = new HttpClient
        {
            BaseAddress = new Uri(ApiBaseUrl),
            Timeout = TimeSpan.FromSeconds(30)
        };

        var accessToken = await KeycloakTokenProvider
            .GetAccessTokenAsync(cancellationToken);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", accessToken);

        var filePath = Path.Combine(
            AppContext.BaseDirectory, "TestData", "sample.pdf");

        var fileContent = await File.ReadAllBytesAsync(
            filePath, cancellationToken);

        var fileName = $"integration-test-{Guid.NewGuid():N}.pdf";
        const string description = "Automated document workflow integration test";

        Guid? documentId = null;

        try
        {
            // Act
            documentId = await UploadDocumentAsync(
                client, fileContent, fileName, description, cancellationToken);

            // Assert
            await WaitForDocumentToBeSearchableAsync(
                client, documentId.Value, cancellationToken);

            await VerifyDocumentAsync(
                client,
                documentId.Value,
                fileName,
                description,
                fileContent,
                cancellationToken);
        }
        finally
        {
            // Cleanup
            documentId ??= await FindUploadedDocumentIdAsync(
                client, fileName, description);

            if (documentId.HasValue)
            {
                await CleanupDocumentAsync(client, documentId.Value);
            }
        }
    }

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

    private static async Task VerifyDocumentAsync(
        HttpClient client,
        Guid documentId,
        string expectedFileName,
        string expectedDescription,
        byte[] expectedContent,
        CancellationToken cancellationToken)
    {
        // Verify persisted document metadata
        using var metadataResponse = await client.GetAsync(
            $"/api/documents/{documentId}", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, metadataResponse.StatusCode);

        var document = await metadataResponse.Content
            .ReadFromJsonAsync<DocumentResponse>(
                cancellationToken: cancellationToken);

        Assert.NotNull(document);
        Assert.Equal(documentId, document.Id);
        Assert.Equal(expectedFileName, document.FileName);
        Assert.Equal(expectedDescription, document.Description);
        Assert.Equal("application/pdf", document.ContentType);
        Assert.Equal(expectedContent.LongLength, document.FileSize);

        // Verify original document content
        using var downloadResponse = await client.GetAsync(
            $"/api/documents/{documentId}/download", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, downloadResponse.StatusCode);
        Assert.Equal("application/pdf",
            downloadResponse.Content.Headers.ContentType?.MediaType);

        var downloadedContent = await downloadResponse.Content
            .ReadAsByteArrayAsync(cancellationToken);

        Assert.Equal(expectedContent, downloadedContent);
    }

    private static async Task<Guid?> FindUploadedDocumentIdAsync(
        HttpClient client,
        string fileName,
        string description)
    {
        using var cts = new CancellationTokenSource(
            TimeSpan.FromSeconds(15));

        var documents = await client.GetFromJsonAsync<DocumentResponse[]>(
            "/api/documents", cts.Token);

        return documents?
            .SingleOrDefault(document =>
                document.FileName == fileName &&
                document.Description == description)
            ?.Id;
    }

    private static async Task CleanupDocumentAsync(
        HttpClient client,
        Guid documentId)
    {
        using var cleanupCts =
            new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var cancellationToken = cleanupCts.Token;

        async Task DeleteDocumentAsync()
        {
            using var response = await client.DeleteAsync(
                $"/api/documents/{documentId}", cancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        async Task DeleteSearchIndexEntryAsync()
        {
            using var response = await ElasticsearchClient.DeleteAsync(
                $"{ElasticsearchIndex}/_doc/{documentId:D}?refresh=wait_for",
                cancellationToken);

            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
            }
        }

        await Task.WhenAll(
            DeleteDocumentAsync(),
            DeleteSearchIndexEntryAsync());
    }

    private sealed record DocumentResponse(
        Guid Id,
        string FileName,
        string ContentType,
        long FileSize,
        string? Description);
}