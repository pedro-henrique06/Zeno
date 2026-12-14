using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Zeno.Application.Exceptions;
using Zeno.Application.Interfaces;
using Zeno.Application.Responses.OpenFinance;
using Zeno.Domain.Enum;
using Zeno.Domain.Entry;
using Zeno.Domain.Interfaces;

namespace Zeno.Application.Services;

public class OpenFinanceSyncService : IOpenFinanceSyncService
{
    private const int TransactionsPageSize = 500;
    private const int MaxTitleLength = 100;

    private readonly IOpenFinanceClient _client;
    private readonly IOpenFinanceAuthService _auth;
    private readonly IEntryRepository _entries;
    private readonly OpenFinanceOptions _options;
    private readonly ILogger<OpenFinanceSyncService> _logger;

    public OpenFinanceSyncService(
        IOpenFinanceClient client,
        IOpenFinanceAuthService auth,
        IEntryRepository entries,
        IOptions<OpenFinanceOptions> options,
        ILogger<OpenFinanceSyncService> logger)
    {
        _client = client;
        _auth = auth;
        _entries = entries;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<OpenFinanceSyncResponse> SyncAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (to < from)
            throw new AppValidationException(new FluentValidation.Results.ValidationResult(
                new List<FluentValidation.Results.ValidationFailure> { new("To", "A data final deve ser igual ou posterior à inicial.") }));

        var token = await _auth.GetAccessTokenAsync(userId, cancellationToken)
            ?? throw new OpenFinanceAuthException("Nenhum banco conectado. Conecte um banco antes de sincronizar.");

        var accounts = (await CallAsync("accounts/list", token, new { }, cancellationToken))
            .Data()
            .GetPropertyOrDefault("results");

        var candidates = new List<Entry>();
        var accountCount = 0;

        foreach (var account in accounts.EnumerateArrayOrEmpty())
        {
            accountCount++;
            var accountId = account.GetStringOrNull("id");
            var accountName = account.GetStringOrNull("name") ?? "Conta";
            var type = account.GetStringOrNull("type");

            if (accountId is null)
                continue;

            if (type == "BANK")
                candidates.AddRange(await ImportTransactionsAsync(token, userId, accountId, from, to, cancellationToken));
            else if (type == "CREDIT")
                candidates.AddRange(await ImportCardBillsAsync(token, userId, accountId, accountName, from, to, cancellationToken));
        }

        // Dedupe dentro da propria execucao e contra o que ja foi importado antes.
        var unique = candidates
            .Where(c => c.ExternalId is not null)
            .GroupBy(c => c.ExternalId!)
            .Select(g => g.First())
            .ToList();

        var existing = await _entries.GetExistingExternalIdsAsync(userId, unique.Select(c => c.ExternalId!).ToList());
        var fresh = unique.Where(c => !existing.Contains(c.ExternalId!)).ToList();

        foreach (var entry in fresh)
            await _entries.CreateAsync(entry);

        _logger.LogInformation("Sincronização do Banco MCP: {Accounts} contas, {Imported} novos, {Skipped} já existiam.",
            accountCount, fresh.Count, unique.Count - fresh.Count);

        return new OpenFinanceSyncResponse(accountCount, fresh.Count, unique.Count - fresh.Count);
    }

    private async Task<List<Entry>> ImportTransactionsAsync(string token, Guid userId, string accountId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var entries = new List<Entry>();
        var page = 1;
        int totalPages;

        do
        {
            var result = await CallAsync("transactions/list", token, new
            {
                account_id = accountId,
                from = from.ToString("yyyy-MM-dd"),
                to = to.ToString("yyyy-MM-dd"),
                page,
                page_size = TransactionsPageSize
            }, ct);

            var data = result.Data();
            totalPages = data.TryGetProperty("totalPages", out var tp) && tp.ValueKind == JsonValueKind.Number ? tp.GetInt32() : page;

            foreach (var tx in data.GetPropertyOrDefault("results").EnumerateArrayOrEmpty())
            {
                // Somente lancamentos ja efetivados: pendentes mudam e geraria duplicatas.
                if (tx.GetStringOrNull("status") != "POSTED")
                    continue;

                var id = tx.GetStringOrNull("id");
                var amountText = tx.GetStringOrNull("amount");
                var date = tx.GetStringOrNull("date");
                if (id is null || amountText is null || date is null)
                    continue;

                if (!decimal.TryParse(amountText, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || amount == 0)
                    continue;

                var isCredit = tx.GetStringOrNull("type") == "CREDIT";
                var description = tx.GetStringOrNull("description") ?? "Transação";

                // O pagamento da fatura sai da conta, mas as compras ja entram pela fatura importada: contar as duas vezes dobraria a despesa.
                if (!isCredit && IsCardBillPayment(description))
                    continue;

                entries.Add(new Entry
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    Title = Truncate(description),
                    Value = Math.Abs(amount),
                    Kind = isCredit ? EntryKind.Entrada : EntryKind.Saida,
                    Description = tx.GetStringOrNull("category") ?? string.Empty,
                    Date = DateTime.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal),
                    ExternalId = "tx:" + id
                });
            }

            page++;
        } while (page <= totalPages);

        return entries;
    }

    private async Task<List<Entry>> ImportCardBillsAsync(string token, Guid userId, string accountId, string accountName, DateOnly from, DateOnly to, CancellationToken ct)
    {
        // As compras do cartao entram pela fatura, nao pelas transacoes do cartao, para nao contar duas vezes.
        var result = await CallAsync("credit-card-bills/list", token, new { account_id = accountId }, ct);

        var entries = new List<Entry>();
        foreach (var bill in result.Data().GetPropertyOrDefault("results").EnumerateArrayOrEmpty())
        {
            var id = bill.GetStringOrNull("id");
            var dueText = bill.GetStringOrNull("dueDate");
            var amountText = bill.GetStringOrNull("totalAmount");
            if (id is null || dueText is null || amountText is null)
                continue;

            if (!decimal.TryParse(amountText, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
                continue;

            var due = DateTime.Parse(dueText, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
            if (DateOnly.FromDateTime(due) < from || DateOnly.FromDateTime(due) > to)
                continue;

            entries.Add(new Entry
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Title = Truncate("Fatura " + accountName),
                Value = amount,
                Kind = EntryKind.Cartao,
                Description = string.Empty,
                Date = due,
                ExternalId = "bill:" + id
            });
        }

        return entries;
    }

    private async Task<JsonElement> CallAsync(string path, string token, object body, CancellationToken ct)
    {
        // Respeita o limite de requisicoes por segundo do Banco MCP.
        if (_options.MinRequestIntervalMs > 0)
            await Task.Delay(_options.MinRequestIntervalMs, ct);

        return await _client.PostAsync(path, token, body, ct);
    }

    private static bool IsCardBillPayment(string description) =>
        description.Contains("PAGAMENTO DE FATURA", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= MaxTitleLength ? trimmed : trimmed[..MaxTitleLength];
    }
}

internal static class JsonElementExtensions
{
    /// <summary>O Banco MCP responde { success, message, data, errors }: o conteudo util esta em "data".</summary>
    public static JsonElement Data(this JsonElement element)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty("data", out var data) ? data : element;
    }

    public static JsonElement GetPropertyOrDefault(this JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
            return value;

        using var empty = JsonDocument.Parse("[]");
        return empty.RootElement.Clone();
    }

    public static IEnumerable<JsonElement> EnumerateArrayOrEmpty(this JsonElement element)
    {
        return element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : Enumerable.Empty<JsonElement>();
    }

    public static string? GetStringOrNull(this JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            return value.GetString();

        return null;
    }
}
