using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace DMS.IntegrationTests;

public class DocumentWorkflowTests
{
    private const string ApiBaseUrl = "http://localhost:8081";
    private const string SearchTerm = "sunflower";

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

    private sealed record DocumentResponse(
        Guid Id,
        string FileName,
        string ContentType,
        long FileSize,
        string? Description);
}