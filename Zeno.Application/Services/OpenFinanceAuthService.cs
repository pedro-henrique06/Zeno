using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Zeno.Application.Exceptions;
using Zeno.Application.Interfaces;
using Zeno.Domain.Interfaces;
using Zeno.Domain.OpenFinance;

namespace Zeno.Application.Services;

/// <summary>
/// Fluxo OAuth 2.0 com PKCE do Banco MCP. O estado (state e code_verifier) vive no cache por alguns minutos
/// e so vale uma vez. Os tokens do usuario sao guardados criptografados pelo repositorio.
/// </summary>
public class OpenFinanceAuthService : IOpenFinanceAuthService
{
    private static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(1);
    private const string StateKeyPrefix = "openfinance:oauth-state:";

    private readonly HttpClient _httpClient;
    private readonly IMemoryCache _cache;
    private readonly IOpenFinanceConnectionRepository _repository;
    private readonly OpenFinanceOptions _options;
    private readonly ILogger<OpenFinanceAuthService> _logger;

    public OpenFinanceAuthService(
        HttpClient httpClient,
        IMemoryCache cache,
        IOpenFinanceConnectionRepository repository,
        IOptions<OpenFinanceOptions> options,
        ILogger<OpenFinanceAuthService> logger)
    {
        _httpClient = httpClient;
        _cache = cache;
        _repository = repository;
        _options = options.Value;
        _logger = logger;
    }

    public string CreateAuthorizationUrl(Guid userId)
    {
        EnsureConfigured();

        var state = ToBase64Url(RandomNumberGenerator.GetBytes(32));
        var codeVerifier = ToBase64Url(RandomNumberGenerator.GetBytes(32));
        var codeChallenge = ToBase64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

        _cache.Set(StateKeyPrefix + state, new PendingAuthorization(userId, codeVerifier), StateLifetime);

        var parameters = new (string Name, string Value)[]
        {
            ("response_type", "code"),
            ("client_id", _options.ClientId),
            ("redirect_uri", _options.RedirectUri),
            ("scope", _options.Scope),
            ("state", state),
            ("code_challenge", codeChallenge),
            ("code_challenge_method", "S256")
        };

        var query = string.Join("&", parameters.Select(p => $"{Uri.EscapeDataString(p.Name)}={Uri.EscapeDataString(p.Value)}"));
        return $"{_options.AuthorizationEndpoint}?{query}";
    }

    public async Task CompleteAuthorizationAsync(string code, string state, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        var cacheKey = StateKeyPrefix + state;
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state) ||
            !_cache.TryGetValue(cacheKey, out PendingAuthorization? pending) || pending is null)
        {
            throw new OpenFinanceAuthException("Autorização expirada ou inválida. Tente conectar o banco novamente.");
        }

        // Uso unico: o estado sai do cache antes da troca, para que um callback repetido nao sirva.
        _cache.Remove(cacheKey);

        var token = await RequestTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = _options.RedirectUri,
            ["client_id"] = _options.ClientId,
            ["code_verifier"] = pending.CodeVerifier
        }, cancellationToken);

        var now = DateTime.UtcNow;
        var connection = await _repository.GetByUserAsync(pending.UserId) ?? new OpenFinanceConnection
        {
            Id = Guid.NewGuid(),
            UserId = pending.UserId,
            CreatedAt = now
        };

        connection.AccessToken = token.AccessToken;
        connection.RefreshToken = token.RefreshToken ?? connection.RefreshToken;
        connection.AccessTokenExpiresAt = now.AddSeconds(token.ExpiresIn ?? 3600);
        connection.UpdatedAt = now;

        await _repository.UpsertAsync(connection);
    }

    public async Task<string?> GetAccessTokenAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var connection = await _repository.GetByUserAsync(userId);
        if (connection is null)
            return null;

        if (connection.AccessTokenExpiresAt > DateTime.UtcNow.Add(RefreshMargin))
            return connection.AccessToken;

        if (string.IsNullOrEmpty(connection.RefreshToken))
        {
            await _repository.DeleteByUserAsync(userId);
            return null;
        }

        TokenResponse token;
        try
        {
            token = await RequestTokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = connection.RefreshToken,
                ["client_id"] = _options.ClientId
            }, cancellationToken);
        }
        catch (OpenFinanceAuthException ex) when (ex.ProviderStatusCode is 400 or 401)
        {
            // O provedor recusou o refresh token: o usuario precisa conectar de novo.
            _logger.LogWarning("Refresh do Banco MCP recusado; a conexão do usuário foi removida.");
            await _repository.DeleteByUserAsync(userId);
            return null;
        }

        var now = DateTime.UtcNow;
        connection.AccessToken = token.AccessToken;
        connection.RefreshToken = token.RefreshToken ?? connection.RefreshToken;
        connection.AccessTokenExpiresAt = now.AddSeconds(token.ExpiresIn ?? 3600);
        connection.UpdatedAt = now;
        await _repository.UpsertAsync(connection);

        return connection.AccessToken;
    }

    public async Task<bool> IsConnectedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await _repository.GetByUserAsync(userId) is not null;
    }

    public async Task DisconnectAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var connection = await _repository.GetByUserAsync(userId);

        if (connection is not null && !string.IsNullOrEmpty(connection.RefreshToken) && !string.IsNullOrEmpty(_options.RevocationEndpoint))
        {
            try
            {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["token"] = connection.RefreshToken,
                    ["token_type_hint"] = "refresh_token",
                    ["client_id"] = _options.ClientId
                });
                using var response = await _httpClient.PostAsync(_options.RevocationEndpoint, content, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    _logger.LogWarning("Revogação no Banco MCP respondeu {StatusCode}.", (int)response.StatusCode);
            }
            catch (HttpRequestException ex)
            {
                // Melhor esforço: a remocao local acontece mesmo sem o provedor responder.
                _logger.LogWarning(ex, "Falha de rede ao revogar a conexão do Banco MCP.");
            }
        }

        await _repository.DeleteByUserAsync(userId);
    }

    private async Task<TokenResponse> RequestTokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await _httpClient.PostAsync(_options.TokenEndpoint, content, cancellationToken);

        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Token do Banco MCP respondeu {StatusCode}. Campos recebidos: {Fields}",
                (int)response.StatusCode, DescribeFields(json));
            throw new OpenFinanceAuthException(
                "Não foi possível concluir a conexão com o Banco MCP.",
                (int)response.StatusCode);
        }

        TokenResponse? token = null;
        try
        {
            token = JsonSerializer.Deserialize<TokenResponse>(json);
        }
        catch (JsonException)
        {
            // Tratado abaixo: resposta que nao e o JSON esperado.
        }

        if (token is null || string.IsNullOrWhiteSpace(token.AccessToken))
        {
            // So os nomes dos campos vao para o log. Os valores (tokens) nunca sao registrados.
            _logger.LogWarning("Resposta do token do Banco MCP sem access_token. Campos recebidos: {Fields}", DescribeFields(json));
            throw new OpenFinanceAuthException("Resposta inválida do Banco MCP.", (int)response.StatusCode);
        }

        return token;
    }

    private static string DescribeFields(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? string.Join(", ", document.RootElement.EnumerateObject().Select(p => p.Name))
                : document.RootElement.ValueKind.ToString();
        }
        catch (JsonException)
        {
            return "corpo não é JSON";
        }
    }

    private void EnsureConfigured()
    {
        if (string.IsNullOrWhiteSpace(_options.ClientId) || string.IsNullOrWhiteSpace(_options.RedirectUri))
            throw new InvalidOperationException("OpenFinance:ClientId e OpenFinance:RedirectUri precisam estar configurados.");
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record PendingAuthorization(Guid UserId, string CodeVerifier);

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("expires_in")]
        public int? ExpiresIn { get; set; }
    }
}
