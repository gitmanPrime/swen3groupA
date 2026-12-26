using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace DMS.IntegrationTests.Keycloak;

internal static class KeycloakTokenProvider
{
    private const string TokenEndpoint =
        "http://localhost:8082/realms/dms/protocol/openid-connect/token";

    private const string ClientId = "dms-integration-tests";

    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public static async Task<string> GetAccessTokenAsync(
        CancellationToken cancellationToken = default)
    {
        var clientSecret =
            Environment.GetEnvironmentVariable("DMS_TEST_CLIENT_SECRET");

        if (string.IsNullOrWhiteSpace(clientSecret))
        {
            throw new InvalidOperationException(
                "The DMS_TEST_CLIENT_SECRET environment variable is missing.");
        }

        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = ClientId,
                ["client_secret"] = clientSecret
            });

        using var response = await HttpClient.PostAsync(
            TokenEndpoint, content, cancellationToken);

        response.EnsureSuccessStatusCode();

        var tokenResponse = await response.Content
            .ReadFromJsonAsync<TokenResponse>(
                cancellationToken: cancellationToken);

        if (string.IsNullOrWhiteSpace(tokenResponse?.AccessToken))
        {
            throw new InvalidOperationException(
                "Keycloak did not return an access token.");
        }

        return tokenResponse.AccessToken;
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken);
}