using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;

namespace Zeno.Services.OpenFinance;

/// <summary>
/// Adaptador do Banco MCP (DL WEB LTDA; a agregação é feita via Pluggy).
///
/// Confirmado pelo suporte (ticket tkt_vo_Hiinus5Zv, 09/12/2026): base URL, POST em todas as rotas,
/// envelope { ok, tool, result }, nomes dos parâmetros, connect session, webhooks e assinatura HMAC.
/// Ainda NÃO confirmado: os nomes exatos dos CAMPOS dentro de `result`. O mapeamento aceita variações
/// (camelCase, snake_case, estilo Pluggy). Conferir no OpenAPI ou numa resposta real antes de produção.
/// </summary>
public sealed class BancoMcpProvider : IOpenFinanceProvider
{
    private const int MaxAttempts = 5;
    private const int PageSize = 500;
    private const double MaxWaitMs = 30_000;
    private const int SignatureToleranceMs = 5 * 60 * 1000;

    private static readonly JsonSerializerOptions BodyOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly OpenFinanceOptions _root;
    private readonly BancoMcpOptions _options;
    private readonly ILogger<BancoMcpProvider> _logger;

    // Espaçamento entre requisições. O provedor é singleton: o semáforo serializa só a marcação do horário.
    private readonly SemaphoreSlim _paceGate = new(1, 1);
    private DateTime _lastRequestUtc = DateTime.MinValue;

    public BancoMcpProvider(HttpClient http, IOptions<OpenFinanceOptions> options, ILogger<BancoMcpProvider> logger)
    {
        _http = http;
        _root = options.Value;
        _options = options.Value.BancoMcp;
        _logger = logger;
    }

    public string Name => "banco-mcp";

    private string ApiBase => _options.BaseUrl.TrimEnd('/');

    private string OpenFinanceBase => $"{ApiBase}/openfinance";

    public async Task<ConnectSession> CreateConnectSessionAsync(Guid userId, string? bankId = null, CancellationToken ct = default)
    {
        // client_ref é gravado na conexão (custom_label): é assim que sabemos de quem ela é.
        var body = new
        {
            install_id = _options.InstallId,
            client_ref = userId.ToString(),
            redirect_uri = _root.RedirectUri,
            bank_id = bankId,
        };

        using var doc = await SendWithRetryAsync($"{ApiBase}/connect-sessions", body, ct);
        var root = doc.RootElement;
        var session = TryProp(root, "session", out var s) ? s : root;

        var id = ReadString(session, "id") ?? throw new ProviderException("Banco MCP: connect session sem id.");
        var url = ReadString(root, "connect_url") ?? throw new ProviderException("Banco MCP: connect session sem connect_url.");
        return new ConnectSession(id, url, ReadDateTime(session, "expires_at"));
    }

    public async Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(CancellationToken ct = default)
    {
        using var doc = await CallAsync("connections/list", new { }, ct);
        var connections = new List<BankConnection>();

        foreach (var c in ItemsOf(ResultOf(doc), "connections"))
        {
            var id = ReadString(c, "id") ?? ReadString(c, "item") ?? ReadString(c, "itemId")
                ?? ReadString(c, "connection_id") ?? ReadString(c, "key");
            if (string.IsNullOrEmpty(id))
                continue;

            // custom_label guarda o client_ref. Sem ele (ou se não for um Guid), a conexão não tem dono conhecido.
            var owner = ReadString(c, "custom_label") ?? ReadString(c, "client_ref") ?? ReadString(c, "label");
            connections.Add(new BankConnection(
                Id: id,
                UserId: owner is not null && Guid.TryParse(owner, out var userId) ? (Guid?)userId : null,
                InstitutionName: ReadString(c, "connector_name") ?? ReadNested(c, "connector", "name") ?? ReadString(c, "bank") ?? "Banco",
                Status: MapStatus(ReadString(c, "status")),
                LastSyncAt: ReadDateTime(c, "lastUpdatedAt") ?? ReadDateTime(c, "last_updated_at") ?? ReadDateTime(c, "updated_at")));
        }

        return connections;
    }

    public async Task DisconnectAsync(string connectionId, CancellationToken ct = default)
    {
        // Libera a vaga em minutos (cobrança proporcional).
        using var doc = await CallAsync("connections/disconnect", new { item = connectionId }, ct);
    }

    public async Task<IReadOnlyList<BankAccount>> ListAccountsAsync(string connectionId, CancellationToken ct = default)
    {
        using var doc = await CallAsync("accounts/list", new { item = connectionId }, ct);
        var accounts = new List<BankAccount>();

        foreach (var a in ItemsOf(ResultOf(doc), "accounts"))
        {
            var id = ReadString(a, "id") ?? ReadString(a, "account_id");
            if (string.IsNullOrEmpty(id))
                continue;

            accounts.Add(new BankAccount(
                Id: id,
                ConnectionId: connectionId,
                Name: ReadString(a, "name") ?? ReadString(a, "marketingName") ?? ReadString(a, "marketing_name") ?? "Conta",
                Type: MapAccountType(ReadString(a, "type"), ReadString(a, "subtype")),
                Balance: ReadDecimal(a, "balance") ?? 0m,
                Currency: "BRL"));
        }

        return accounts;
    }

    public async Task<IReadOnlyList<BankConnector>> SearchConnectorsAsync(string keyword, CancellationToken ct = default)
    {
        using var doc = await CallAsync("connectors/search", new { keywords = new[] { keyword } }, ct);
        var banks = new List<BankConnector>();

        foreach (var b in ItemsOf(ResultOf(doc), "banks"))
        {
            var id = ReadString(b, "id");
            var name = ReadString(b, "name");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name))
                continue;

            banks.Add(new BankConnector(id, name, ReadString(b, "access") ?? string.Empty, ReadString(b, "type") ?? string.Empty));
        }

        return banks;
    }

    public async Task<IReadOnlyList<CardBill>> ListCardBillsAsync(string accountId, CancellationToken ct = default)
    {
        // As compras do cartão entram pela fatura, não pelas transações do cartão: assim não há contagem dupla.
        using var doc = await CallAsync("credit-card-bills/list", new { account_id = accountId }, ct);
        var bills = new List<CardBill>();

        foreach (var b in ItemsOf(ResultOf(doc), "bills"))
        {
            var id = ReadString(b, "id") ?? ReadString(b, "bill_id");
            var due = ReadDateOnly(b, "dueDate") ?? ReadDateOnly(b, "due_date");
            var amount = ReadDecimal(b, "totalAmount") ?? ReadDecimal(b, "total_amount");
            if (string.IsNullOrEmpty(id) || due is null || amount is null)
                continue;

            bills.Add(new CardBill(id, accountId, due.Value, amount.Value));
        }

        return bills;
    }

    public async Task<IReadOnlyList<BankTransaction>> ListTransactionsAsync(TransactionQuery query, CancellationToken ct = default)
    {
        var from = query.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = query.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var transactions = new List<BankTransaction>();

        // Paginado: até 500 por página. Resposta traz total, page, totalPages, results.
        for (var page = 1; ; page++)
        {
            using var doc = await CallAsync(
                "transactions/list",
                new { account_id = query.AccountId, from, to, page, page_size = PageSize },
                ct);

            var result = ResultOf(doc);
            if (TryProp(result, "truncated", out var truncated) && truncated.ValueKind == JsonValueKind.True)
                _logger.LogWarning("Banco MCP truncou as transações da conta {AccountId} (acima de 5.000). Reduza o período.", query.AccountId);

            foreach (var t in ItemsOf(result, "transactions"))
            {
                // Só lançamentos efetivados: pendentes mudam e gerariam duplicatas. Sem status, mantém.
                var status = ReadString(t, "status");
                if (status is not null && !status.Equals("POSTED", StringComparison.OrdinalIgnoreCase))
                    continue;

                var externalId = ReadString(t, "id") ?? ReadString(t, "transaction_id");
                var date = ReadDateOnly(t, "date");
                if (string.IsNullOrEmpty(externalId) || date is null)
                    continue;

                transactions.Add(MapTransaction(t, externalId, query.AccountId, date.Value));
            }

            var totalPages = ReadInt(result, "totalPages") ?? ReadInt(result, "total_pages") ?? 1;
            if (page >= totalPages)
                break;
        }

        return transactions;
    }

    /// <summary>
    /// Valida a assinatura (X-MCP-Signature: t=..,v1=hmac-sha256(secret, "t.corpo")) e traduz o evento.
    /// Sem segredo configurado, rejeita tudo (fail closed).
    /// </summary>
    public OpenFinanceEvent? ParseWebhook(IReadOnlyDictionary<string, string> headers, string rawBody)
    {
        var secret = _options.WebhookSecret;
        if (string.IsNullOrEmpty(secret))
            return null;

        headers.TryGetValue("X-MCP-Signature", out var signature);
        if (!VerifySignature(signature ?? string.Empty, rawBody, secret))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            var evt = ReadString(root, "event");

            if (evt == "connection.created")
            {
                var connectionId = ReadString(root, "connection_id");
                if (string.IsNullOrEmpty(connectionId))
                    return new IgnoredEvent();

                var owner = ReadString(root, "client_ref");
                var userId = owner is not null && Guid.TryParse(owner, out var parsed) ? (Guid?)parsed : null;
                return new ConnectionCreatedEvent(connectionId, userId);
            }

            if (evt == "pluggy.inbound")
            {
                var connectionId = ReadString(root, "itemId") ?? ReadString(root, "external_id")
                    ?? ReadNested(root, "connection", "key");
                if (string.IsNullOrEmpty(connectionId))
                    return new IgnoredEvent();

                var pluggyEvent = ReadString(root, "pluggy_event") ?? string.Empty;
                if (pluggyEvent is "item/error" or "item/login_error")
                    return new ConnectionErrorEvent(connectionId);
                if (pluggyEvent == "item/updated" || pluggyEvent.StartsWith("transactions/", StringComparison.Ordinal))
                    return new ConnectionUpdatedEvent(connectionId);
            }

            return new IgnoredEvent();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---------- HTTP ----------

    /// <summary>Chama uma rota do Open Finance e confere o envelope { ok, tool, result }. Dono do documento: quem chama.</summary>
    private async Task<JsonDocument> CallAsync(string tool, object body, CancellationToken ct)
    {
        var doc = await SendWithRetryAsync($"{OpenFinanceBase}/{tool}", body, ct);
        if (!(TryProp(doc.RootElement, "ok", out var ok) && ok.ValueKind == JsonValueKind.True))
        {
            doc.Dispose();
            throw new ProviderException($"Banco MCP {tool}: resposta sem ok=true.");
        }
        return doc;
    }

    /// <summary>
    /// POST com JSON. Em 429 (limite de 2 req/s com burst 10 por workspace, ou limite compartilhado)
    /// espera o tempo indicado por retry_after_ms ou Retry-After e tenta de novo.
    /// </summary>
    /// <summary>Espera o necessário para respeitar MinRequestIntervalMs entre duas requisições.</summary>
    private async Task PaceAsync(CancellationToken ct)
    {
        var interval = _options.MinRequestIntervalMs;
        if (interval <= 0)
            return;

        await _paceGate.WaitAsync(ct);
        try
        {
            var wait = _lastRequestUtc.AddMilliseconds(interval) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct);

            _lastRequestUtc = DateTime.UtcNow;
        }
        finally
        {
            _paceGate.Release();
        }
    }

    private async Task<JsonDocument> SendWithRetryAsync(string url, object body, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(body, BodyOptions);

        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

            await PaceAsync(ct);
            using var response = await _http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
            {
                await Task.Delay(RetryDelay(response, text, attempt), ct);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                // Não inclui o corpo da resposta na mensagem: pode trazer dados sensíveis.
                throw new ProviderException($"Banco MCP {PathOf(url)}: {status}", status, status >= 500 || status == 429);
            }

            try
            {
                return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
            }
            catch (JsonException)
            {
                throw new ProviderException($"Banco MCP {PathOf(url)}: resposta não é JSON válido.");
            }
        }
    }

    private static TimeSpan RetryDelay(HttpResponseMessage response, string text, int attempt)
    {
        double? waitMs = null;

        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (TryProp(doc.RootElement, "retry_after_ms", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
                    waitMs = d;
            }
            catch (JsonException)
            {
                // Corpo não é JSON: cai no header ou no backoff padrão.
            }
        }

        waitMs ??= response.Headers.RetryAfter?.Delta?.TotalMilliseconds;
        return TimeSpan.FromMilliseconds(Math.Min(waitMs ?? 600d * attempt, MaxWaitMs));
    }

    private static string PathOf(string url) => url.Split('?')[0];

    // ---------- Assinatura ----------

    private static bool VerifySignature(string header, string rawBody, string secret)
    {
        var t = Regex.Match(header, @"t=(\d+)");
        var v1 = Regex.Match(header, @"v1=([a-f0-9]+)");
        if (!t.Success || !v1.Success)
            return false;

        if (!long.TryParse(t.Groups[1].Value, CultureInfo.InvariantCulture, out var timestamp))
            return false;

        // Anti-replay: aceita só timestamps de até 5 minutos.
        if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - timestamp) > SignatureToleranceMs)
            return false;

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{t.Groups[1].Value}.{rawBody}")))
            .ToLowerInvariant();

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(v1.Groups[1].Value),
            Encoding.UTF8.GetBytes(expected));
    }

    // ---------- Leitura tolerante do JSON ----------

    private static JsonElement ResultOf(JsonDocument doc) =>
        TryProp(doc.RootElement, "result", out var result) ? result : doc.RootElement;

    /// <summary>Aceita o array direto ou dentro de results / {key} / items.</summary>
    private static IEnumerable<JsonElement> ItemsOf(JsonElement element, string key)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray();

        foreach (var name in new[] { "results", key, "items" })
        {
            if (TryProp(element, name, out var array) && array.ValueKind == JsonValueKind.Array)
                return array.EnumerateArray();
        }

        return Enumerable.Empty<JsonElement>();
    }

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

    private static string? ReadNested(JsonElement element, string outer, string name) =>
        TryProp(element, outer, out var inner) ? ReadString(inner, name) : null;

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

        // Aceita "2026-12-09" e "2026-12-09T00:00:00...": usa só os 10 primeiros caracteres.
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
            "LOGIN_ERROR" or "OUTDATED" or "ERROR" or "EXPIRED" or "REVOKED" => BankConnectionStatus.Error,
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

    /// <summary>
    /// Estilo Pluggy: amount sempre positivo + type DEBIT/CREDIT. Normaliza para o sinal do Zeno
    /// (negativo = saída). TODO: conferir o sinal na primeira resposta real.
    /// </summary>
    private static BankTransaction MapTransaction(JsonElement t, string externalId, string accountId, DateOnly date)
    {
        var amount = ReadDecimal(t, "amount") ?? 0m;
        var type = (ReadString(t, "type") ?? string.Empty).ToUpperInvariant();
        var signed = type == "DEBIT" && amount > 0 ? -amount : amount;

        var description = ReadString(t, "description") ?? ReadString(t, "descriptionRaw") ?? string.Empty;
        var paymentMethod = ReadNested(t, "paymentData", "paymentMethod") ?? ReadString(t, "payment_method") ?? string.Empty;

        return new BankTransaction(
            ExternalId: externalId,
            AccountId: accountId,
            Date: date,
            Description: description,
            Amount: signed,
            Category: ReadString(t, "category"),
            Kind: MapKind(type, $"{description} {paymentMethod}"));
    }

    /// <summary>Heurística: PIX/TED/DOC pelo texto; crédito/débito pelo type do provedor.</summary>
    private static BankTransactionKind MapKind(string type, string text)
    {
        var upper = text.ToUpperInvariant();

        if (upper.Contains("PIX"))
            return BankTransactionKind.Pix;
        if (upper.Contains("TED") || upper.Contains("DOC") || upper.Contains("TRANSF"))
            return BankTransactionKind.Transfer;
        if (type == "CREDIT")
            return BankTransactionKind.Credit;
        if (type == "DEBIT")
            return BankTransactionKind.Debit;
        return BankTransactionKind.Other;
    }
}
