using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;

namespace Zeno.Services.OpenFinance;

/// <summary>
/// Adaptador do Banco MCP (DL WEB LTDA, que usa a agregação da Pluggy por baixo).
///
/// ATENÇÃO: a documentação pública confirma só GET /v1/openfinance/accounts. Os demais caminhos e nomes
/// de campos são suposições baseadas no modelo da Pluggy e estão marcados com TODO(confirmar).
/// Valide com o contato do Banco MCP antes de ligar em produção.
/// </summary>
public sealed class BancoMcpProvider : IOpenFinanceProvider
{
    private const int MaxAttempts = 3;
    private const int PageSize = 500;

    private readonly HttpClient _http;
    private readonly BancoMcpOptions _options;
    private readonly ILogger<BancoMcpProvider> _logger;

    public BancoMcpProvider(HttpClient http, IOptions<OpenFinanceOptions> options, ILogger<BancoMcpProvider> logger)
    {
        _http = http;
        _options = options.Value.BancoMcp;
        _logger = logger;

        _http.BaseAddress = new Uri(_options.BaseUrl, UriKind.Absolute);
        // TODO(confirmar): formato do header de autenticação (aqui: Bearer).
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
    }

    public string Name => "banco-mcp";

    public async Task<ConnectSession> CreateConnectSessionAsync(Guid userId, CancellationToken ct = default)
    {
        // Plano Enterprise: connect sessions com client_ref. Usamos o id do usuário do Zeno.
        // TODO(confirmar): caminho e corpo da connect session.
        var doc = await SendAsync(HttpMethod.Post, "/v1/connect-sessions", new { client_ref = userId.ToString() }, ct);
        using (doc)
        {
            var root = RequireRoot(doc, "connect session");
            var url = ReadString(root, "url")
                ?? throw new ProviderException("Banco MCP: connect session sem url.");
            return new ConnectSession(url, ReadDateTime(root, "expires_at"));
        }
    }

    public async Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(Guid userId, CancellationToken ct = default)
    {
        // TODO(confirmar): filtro client_ref no endpoint de conexões. Ele é o que garante a posse da conexão.
        var path = $"/v1/openfinance/connections?client_ref={Uri.EscapeDataString(userId.ToString())}";
        var doc = await SendAsync(HttpMethod.Get, path, null, ct);
        using (doc)
        {
            var connections = new List<BankConnection>();
            foreach (var item in ResultsOf(RequireRoot(doc, "connections")))
            {
                var id = ReadString(item, "item_id");
                if (string.IsNullOrEmpty(id))
                    continue;

                connections.Add(new BankConnection(
                    Id: id,
                    UserId: userId,
                    InstitutionName: ReadString(item, "connector_name") ?? ReadString(item, "institution") ?? "Banco",
                    Status: MapStatus(ReadString(item, "status")),
                    LastSyncAt: ReadDateTime(item, "last_updated_at")));
            }
            return connections;
        }
    }

    public async Task DisconnectAsync(string connectionId, CancellationToken ct = default)
    {
        // TODO(confirmar): verbo e caminho do cancelamento de conexão.
        var doc = await SendAsync(HttpMethod.Delete, $"/v1/openfinance/connections/{Uri.EscapeDataString(connectionId)}", null, ct);
        doc?.Dispose();
    }

    public async Task<IReadOnlyList<BankAccount>> ListAccountsAsync(string connectionId, CancellationToken ct = default)
    {
        // Caminho confirmado publicamente. TODO(confirmar): nome do filtro (aqui: item_id).
        var path = $"/v1/openfinance/accounts?item_id={Uri.EscapeDataString(connectionId)}";
        var doc = await SendAsync(HttpMethod.Get, path, null, ct);
        using (doc)
        {
            var accounts = new List<BankAccount>();
            foreach (var item in ResultsOf(RequireRoot(doc, "accounts")))
            {
                var id = ReadString(item, "account_id") ?? ReadString(item, "id");
                if (string.IsNullOrEmpty(id))
                    continue;

                accounts.Add(new BankAccount(
                    Id: id,
                    ConnectionId: connectionId,
                    Name: ReadString(item, "name") ?? "Conta",
                    Type: MapAccountType(ReadString(item, "type"), ReadString(item, "subtype")),
                    Balance: ReadDecimal(item, "balance") ?? 0m,
                    Currency: "BRL"));
            }
            return accounts;
        }
    }

    public async Task<IReadOnlyList<BankTransaction>> ListTransactionsAsync(TransactionQuery query, CancellationToken ct = default)
    {
        var from = query.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = query.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var transactions = new List<BankTransaction>();

        // Paginação de até 500 por página (documentado no MCP). TODO(confirmar): nomes dos parâmetros.
        for (var page = 1; ; page++)
        {
            var path = $"/v1/openfinance/transactions?account_id={Uri.EscapeDataString(query.AccountId)}" +
                       $"&from={from}&to={to}&page={page}&page_size={PageSize}";

            var doc = await SendAsync(HttpMethod.Get, path, null, ct);
            using (doc)
            {
                var root = RequireRoot(doc, "transactions");

                if (TryProp(root, "truncated", out var truncated) && truncated.ValueKind == JsonValueKind.True)
                    _logger.LogWarning(
                        "Banco MCP truncou as transações da conta {AccountId} (acima de 5.000). Reduza o período.",
                        query.AccountId);

                foreach (var item in ResultsOf(root))
                {
                    var externalId = ReadString(item, "id");
                    var date = ReadDateOnly(item, "date");
                    if (string.IsNullOrEmpty(externalId) || date is null)
                        continue;

                    transactions.Add(new BankTransaction(
                        ExternalId: externalId,
                        AccountId: query.AccountId,
                        Date: date.Value,
                        Description: ReadString(item, "description") ?? string.Empty,
                        Amount: ReadDecimal(item, "amount") ?? 0m,
                        Category: ReadString(item, "category"),
                        Kind: MapKind(item)));
                }

                var totalPages = ReadInt(root, "total_pages");
                if (totalPages is null || page >= totalPages.Value)
                    break;
            }
        }

        return transactions;
    }

    /// <summary>
    /// O webhook do Banco MCP só avisa "há movimentação nova", sem valores. Depois do aviso,
    /// os dados são buscados pela API.
    /// </summary>
    public string? ParseWebhook(IReadOnlyDictionary<string, string> headers, string rawBody)
    {
        // TODO(confirmar): se existe assinatura (HMAC em algum header). Enquanto não existir,
        // a rota é protegida pelo segredo na URL.
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            return ReadString(root, "item_id") ?? ReadString(root, "connection_id");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---------- HTTP ----------

    /// <summary>
    /// Envia a requisição e devolve o JSON (ou null, se a resposta vier vazia, como num 204).
    /// Respeita o limite de ~2 req/s: em 429, espera e tenta de novo.
    /// </summary>
    private async Task<JsonDocument?> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var response = await _http.SendAsync(request, ct);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(600 * attempt), ct);
                continue;
            }

            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                // Não inclui o corpo da resposta na exceção: pode trazer dados sensíveis.
                throw new ProviderException(
                    $"Banco MCP {method} {path.Split('?')[0]}: {status}",
                    status,
                    status >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests);
            }

            return string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text);
        }
    }

    // ---------- Leitura segura do JSON ----------

    private static JsonElement RequireRoot(JsonDocument? doc, string what) =>
        doc?.RootElement ?? throw new ProviderException($"Banco MCP: resposta vazia ({what}).");

    private static IEnumerable<JsonElement> ResultsOf(JsonElement root) =>
        TryProp(root, "results", out var results) && results.ValueKind == JsonValueKind.Array
            ? results.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    private static bool TryProp(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    private static string? ReadString(JsonElement element, string name)
    {
        if (!TryProp(element, name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static decimal? ReadDecimal(JsonElement element, string name)
    {
        if (!TryProp(element, name, out var value))
            return null;

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
            return number;

        if (value.ValueKind == JsonValueKind.String &&
            decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return parsed;

        return null;
    }

    private static int? ReadInt(JsonElement element, string name)
    {
        if (TryProp(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number;

        return null;
    }

    private static DateTime? ReadDateTime(JsonElement element, string name)
    {
        var text = ReadString(element, name);
        if (text is not null &&
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed;

        return null;
    }

    private static DateOnly? ReadDateOnly(JsonElement element, string name)
    {
        var text = ReadString(element, name);
        if (text is null || text.Length < 10)
            return null;

        // Aceita "2026-12-09" e "2026-12-09T00:00:00...": pega só os 10 primeiros caracteres.
        if (DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date;

        return null;
    }

    // ---------- Mapeamentos ----------

    private static BankConnectionStatus MapStatus(string? status) =>
        (status ?? string.Empty).ToUpperInvariant() switch
        {
            "UPDATED" or "CONNECTED" => BankConnectionStatus.Connected,
            "UPDATING" or "WAITING_USER_INPUT" or "PENDING" => BankConnectionStatus.Pending,
            "LOGIN_ERROR" or "OUTDATED" or "ERROR" => BankConnectionStatus.Error,
            _ => BankConnectionStatus.Disconnected,
        };

    private static BankAccountType MapAccountType(string? type, string? subtype)
    {
        var t = (type ?? string.Empty).ToUpperInvariant();
        var s = (subtype ?? string.Empty).ToUpperInvariant();

        if (t == "CREDIT" || s == "CREDIT_CARD")
            return BankAccountType.CreditCard;
        if (s == "SAVINGS_ACCOUNT")
            return BankAccountType.Savings;
        return BankAccountType.Checking;
    }

    /// <summary>Heurística pelo texto da transação. Ajustar quando o formato real for confirmado.</summary>
    private static BankTransactionKind MapKind(JsonElement item)
    {
        var type = (ReadString(item, "type") ?? string.Empty).ToUpperInvariant();
        var text = $"{type} {ReadString(item, "description") ?? string.Empty} {ReadString(item, "payment_method") ?? string.Empty}"
            .ToUpperInvariant();

        if (text.Contains("PIX"))
            return BankTransactionKind.Pix;
        if (text.Contains("TED") || text.Contains("DOC") || text.Contains("TRANSF"))
            return BankTransactionKind.Transfer;
        if (type == "CREDIT")
            return BankTransactionKind.Credit;
        if (type == "DEBIT")
            return BankTransactionKind.Debit;
        return BankTransactionKind.Other;
    }
}
