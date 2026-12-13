using System.Collections.Concurrent;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;

namespace Zeno.Services.OpenFinance;

/// <summary>
/// Provedor falso para desenvolver e testar o fluxo inteiro sem custo. Não há sandbox no Banco MCP.
/// Só é aceito em Development (ver Program.cs): nunca mostrar dados falsos a um usuário real.
/// </summary>
public sealed class MockOpenFinanceProvider : IOpenFinanceProvider
{
    private readonly ConcurrentDictionary<string, BankConnection> _connections = new();

    public string Name => "mock";

    public Task<ConnectSession> CreateConnectSessionAsync(Guid userId, string? bankId = null, CancellationToken ct = default)
    {
        var id = $"mock-item-{userId}";
        _connections[id] = new BankConnection(id, userId, "Banco Teste", BankConnectionStatus.Connected, DateTime.UtcNow);
        return Task.FromResult(new ConnectSession($"cs_mock_{userId}", $"zeno://openfinance/callback?status=connected&item={id}", null));
    }

    public Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<BankConnection> list = _connections.Values.ToList();
        return Task.FromResult(list);
    }

    public Task DisconnectAsync(string connectionId, CancellationToken ct = default)
    {
        _connections.TryRemove(connectionId, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<BankAccount>> ListAccountsAsync(string connectionId, CancellationToken ct = default)
    {
        IReadOnlyList<BankAccount> list =
        [
            new BankAccount($"{connectionId}-cc", connectionId, "Conta corrente", BankAccountType.Checking, 2350.40m, "BRL"),
            new BankAccount($"{connectionId}-card", connectionId, "Cartão", BankAccountType.CreditCard, -812.90m, "BRL"),
        ];
        return Task.FromResult(list);
    }

    public Task<IReadOnlyList<BankTransaction>> ListTransactionsAsync(TransactionQuery query, CancellationToken ct = default)
    {
        IReadOnlyList<BankTransaction> list =
        [
            new BankTransaction($"{query.AccountId}-1", query.AccountId, query.To, "PIX Mercado", -142.30m, "Mercado", BankTransactionKind.Pix),
            new BankTransaction($"{query.AccountId}-2", query.AccountId, query.To, "Salário", 5200m, "Renda", BankTransactionKind.Transfer),
        ];
        return Task.FromResult(list);
    }

    public Task<IReadOnlyList<BankConnector>> SearchConnectorsAsync(string keyword, CancellationToken ct = default)
    {
        IReadOnlyList<BankConnector> list =
        [
            new BankConnector("612", "Nubank", "open_finance", "PERSONAL_BANK"),
            new BankConnector("999", "Banco Teste", "open_finance", "PERSONAL_BANK"),
        ];
        var matches = list.Where(b => b.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
        return Task.FromResult<IReadOnlyList<BankConnector>>(matches);
    }

    public Task<IReadOnlyList<CardBill>> ListCardBillsAsync(string accountId, CancellationToken ct = default)
    {
        IReadOnlyList<CardBill> list =
        [
            new CardBill($"{accountId}-bill-1", accountId, new DateOnly(2026, 12, 15), 812.90m),
        ];
        return Task.FromResult(list);
    }

    /// <summary>O mock não envia webhooks: qualquer chamada é rejeitada.</summary>
    public OpenFinanceEvent? ParseWebhook(IReadOnlyDictionary<string, string> headers, string rawBody) => null;
}
