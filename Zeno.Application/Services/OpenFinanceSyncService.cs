using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using Zeno.Application.Exceptions;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;
using Zeno.Application.Responses.OpenFinance;
using Zeno.Domain.Entry;
using Zeno.Domain.Enum;
using Zeno.Domain.Interfaces;
using EntryEntity = Zeno.Domain.Entry.Entry;

namespace Zeno.Application.Services;

/// <summary>
/// Importa o que o provedor tem das conexões do usuário como lançamentos (Entry):
/// contas correntes viram um lançamento por transação já efetivada (POSTED);
/// cartões viram um lançamento "Cartão" por fatura, no vencimento.
/// A deduplicação usa ExternalId ("tx:..." e "bill:...") dentro dos lançamentos do usuário.
/// </summary>
public class OpenFinanceSyncService : IOpenFinanceSyncService
{
    private const int MaxTitleLength = 100;
    private const string BillPaymentMarker = "PAGAMENTO DE FATURA";

    private readonly IOpenFinanceProvider _provider;
    private readonly IEntryRepository _entries;
    private readonly ILogger<OpenFinanceSyncService> _logger;

    public OpenFinanceSyncService(
        IOpenFinanceProvider provider,
        IEntryRepository entries,
        ILogger<OpenFinanceSyncService> logger)
    {
        _provider = provider;
        _entries = entries;
        _logger = logger;
    }

    public async Task<OpenFinanceSyncResponse> SyncAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (to < from)
            throw new AppValidationException(new ValidationResult(
                new List<ValidationFailure> { new("To", "A data final deve ser igual ou posterior à inicial.") }));

        // Só conexões do usuário e em estado Connected. Conexões em erro são ignoradas e aparecem no status.
        var connections = (await _provider.ListConnectionsAsync(cancellationToken))
            .Where(c => c.UserId == userId && c.Status == BankConnectionStatus.Connected)
            .ToList();

        var candidates = new List<EntryEntity>();
        var accountCount = 0;

        // Sequencial de propósito: o limite é de 2 req/s por workspace.
        foreach (var connection in connections)
        {
            var accounts = await _provider.ListAccountsAsync(connection.Id, cancellationToken);
            accountCount += accounts.Count;

            foreach (var account in accounts)
            {
                if (account.Type == BankAccountType.CreditCard)
                    candidates.AddRange(await ImportCardBillsAsync(userId, account, from, to, cancellationToken));
                else
                    candidates.AddRange(await ImportTransactionsAsync(userId, account, from, to, cancellationToken));
            }
        }

        // Dedupe dentro da própria execução e contra o que já foi importado antes.
        var unique = candidates
            .GroupBy(c => c.ExternalId!)
            .Select(g => g.First())
            .ToList();

        var existing = await _entries.GetExistingExternalIdsAsync(userId, unique.Select(c => c.ExternalId!).ToList());
        var fresh = unique.Where(c => !existing.Contains(c.ExternalId!)).ToList();

        foreach (var entry in fresh)
            await _entries.CreateAsync(entry);

        _logger.LogInformation(
            "Sincronização Open Finance: {Connections} conexões, {Accounts} contas, {Imported} novos, {Skipped} já existiam.",
            connections.Count, accountCount, fresh.Count, unique.Count - fresh.Count);

        return new OpenFinanceSyncResponse(accountCount, fresh.Count, unique.Count - fresh.Count);
    }

    private async Task<List<EntryEntity>> ImportTransactionsAsync(
        Guid userId,
        BankAccount account,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var transactions = await _provider.ListTransactionsAsync(new TransactionQuery(account.Id, from, to), ct);
        var entries = new List<EntryEntity>();

        foreach (var tx in transactions)
        {
            if (tx.Amount == 0)
                continue;

            // O pagamento da fatura sai da conta, mas as compras já entram pela fatura do cartão:
            // contar as duas vezes dobraria a despesa.
            if (tx.Amount < 0 && tx.Description.Contains(BillPaymentMarker, StringComparison.OrdinalIgnoreCase))
                continue;

            entries.Add(new EntryEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Title = Truncate(string.IsNullOrWhiteSpace(tx.Description) ? "Transação" : tx.Description),
                Value = Math.Abs(tx.Amount),
                Kind = tx.Amount > 0 ? EntryKind.Entrada : EntryKind.Saida,
                Description = tx.Category ?? string.Empty,
                Date = DateTime.SpecifyKind(tx.Date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc),
                ExternalId = "tx:" + tx.ExternalId,
            });
        }

        return entries;
    }

    private async Task<List<EntryEntity>> ImportCardBillsAsync(
        Guid userId,
        BankAccount account,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var bills = await _provider.ListCardBillsAsync(account.Id, ct);
        var entries = new List<EntryEntity>();

        foreach (var bill in bills)
        {
            if (bill.Amount <= 0 || bill.DueDate < from || bill.DueDate > to)
                continue;

            entries.Add(new EntryEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Title = Truncate("Fatura " + account.Name),
                Value = bill.Amount,
                Kind = EntryKind.Cartao,
                Description = string.Empty,
                Date = DateTime.SpecifyKind(bill.DueDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc),
                ExternalId = "bill:" + bill.ExternalId,
            });
        }

        return entries;
    }

    private static string Truncate(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= MaxTitleLength ? trimmed : trimmed[..MaxTitleLength];
    }
}
