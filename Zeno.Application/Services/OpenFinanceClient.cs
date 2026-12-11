using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Zeno.Application.Interfaces;

namespace Zeno.Application.Services;

public class OpenFinanceClient : IOpenFinanceClient
{
    private readonly HttpClient _httpClient;
    private readonly string _baseUrl;

    public OpenFinanceClient(HttpClient httpClient, IOptions<OpenFinanceOptions> options)
    {
        _httpClient = httpClient;
        _baseUrl = options.Value.BaseUrl.TrimEnd('/');
    }

    public async Task<JsonElement> PostAsync(string path, string userToken, object? body = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userToken))
            throw new ArgumentException("Token do Banco MCP ausente.", nameof(userToken));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/{path.TrimStart('/')}")
        {
            Content = JsonContent.Create(body ?? new { })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userToken);

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        using var document = JsonDocument.Parse(json.Length == 0 ? "{}" : json);
        var root = document.RootElement;

        if (!response.IsSuccessStatusCode)
        {
            string code = "unknown";
            string message = "Erro ao chamar o Banco MCP.";
            if (root.TryGetProperty("error", out var error))
            {
                if (error.TryGetProperty("code", out var c)) code = c.GetString() ?? code;
                if (error.TryGetProperty("message", out var m)) message = m.GetString() ?? message;
            }
            throw new OpenFinanceException((int)response.StatusCode, code, message, json);
        }

        if (!root.TryGetProperty("result", out var result))
            throw new OpenFinanceException((int)response.StatusCode, "missing_result", "Resposta do Banco MCP sem o campo result.");

        return result.Clone();
    }
}

public class OpenFinanceException : Exception
{
    public OpenFinanceException(int statusCode, string code, string message, string? rawBody = null) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
        RawBody = rawBody;
    }

    public int StatusCode { get; }

    /// <summary>Codigo do erro do provedor, ex.: not_connected, unauthorized, rate_limited.</summary>
    public string Code { get; }

    /// <summary>Corpo JSON original da resposta de erro do provedor (usado pelos endpoints de teste).</summary>
    public string? RawBody { get; }
}
