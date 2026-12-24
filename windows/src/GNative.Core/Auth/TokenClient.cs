using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GNative.Core.Auth;

internal sealed record TokenResponse(string AccessToken, double ExpiresIn, string? RefreshToken, IReadOnlyList<string>? Scopes, string? IdToken);

/// <summary>Calls Google's token endpoint (authorization-code exchange, refresh, revoke). Every call has a deadline.</summary>
internal sealed class TokenClient(OAuthClient client, HttpClient http, TimeSpan? timeout = null)
{
    /// <summary>How long one call to the token endpoint may take.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;

    public Task<TokenResponse> ExchangeAsync(string code, string verifier, string redirectUri, CancellationToken cancellationToken) =>
        PostAsync(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["code_verifier"] = verifier,
                ["redirect_uri"] = redirectUri,
            },
            cancellationToken);

    public Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken) =>
        PostAsync(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, cancellationToken);

    /// <summary>Best effort: the credential is deleted locally either way.</summary>
    public async Task RevokeAsync(string token, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        try
        {
            using var request = Form(client.RevokeUrl, new Dictionary<string, string> { ["token"] = token });
            using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            // Revoking is best effort: an offline revoke must not keep the user signed in locally.
        }
    }

    private static string Encode(IReadOnlyDictionary<string, string> fields) =>
        string.Join('&', fields.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value)));

    private static HttpRequestMessage Form(Uri url, IReadOnlyDictionary<string, string> fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Encode(fields))) };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/x-www-form-urlencoded");
        return request;
    }

    private async Task<TokenResponse> PostAsync(Dictionary<string, string> fields, CancellationToken cancellationToken)
    {
        fields["client_id"] = client.ClientId;
        if (client.ClientSecret is { } secret)
        {
            fields["client_secret"] = secret;
        }

        int status;
        byte[] data;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        try
        {
            using var request = Form(client.TokenUrl, fields);
            using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            data = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw AuthException.Network("the token request timed out");
        }
        catch (HttpRequestException error)
        {
            throw AuthException.Network(error.HttpRequestError.ToString());
        }

        Wire? wire;
        try
        {
            wire = JsonSerializer.Deserialize<Wire>(data);
        }
        catch (JsonException)
        {
            wire = null;
        }

        if (wire is null)
        {
            throw status >= 500
                ? AuthException.TokenEndpoint(status, null, null)
                : AuthException.InvalidResponse("unreadable token response");
        }

        if (status is < 200 or >= 300)
        {
            if (wire.Error == "invalid_grant")
            {
                throw AuthException.ReauthRequired();
            }

            throw AuthException.TokenEndpoint(status, wire.Error, wire.ErrorDescription);
        }

        if (string.IsNullOrEmpty(wire.AccessToken))
        {
            throw AuthException.InvalidResponse("no access_token");
        }

        return new TokenResponse(
            wire.AccessToken,
            wire.ExpiresIn ?? 3_600,
            string.IsNullOrEmpty(wire.RefreshToken) ? null : wire.RefreshToken,
            wire.Scope?.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            wire.IdToken);
    }

    private sealed class Wire
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("expires_in")]
        public double? ExpiresIn { get; set; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("scope")]
        public string? Scope { get; set; }

        [JsonPropertyName("id_token")]
        public string? IdToken { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }

        [JsonPropertyName("error_description")]
        public string? ErrorDescription { get; set; }
    }
}
