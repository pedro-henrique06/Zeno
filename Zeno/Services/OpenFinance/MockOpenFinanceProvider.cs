using System.Collections.Concurrent;
using System.Text.Json;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;

namespace Zeno.Services.OpenFinance;

/// <summary>
/// Provedor falso para desenvolver e testar o fluxo inteiro sem custo.
/// Só é aceito em Development (ver Program.cs): nunca mostrar dados falsos a um usuário real.
/// </summary>
public sealed class MockOpenFinanceProvider : IOpenFinanceProvider
{
    private readonly ConcurrentDictionary<string, BankConnection> _connections = new();

    public string Name => "mock";

    public Task<ConnectSession> CreateConnectSessionAsync(Guid userId, CancellationToken ct = default)
    {
        var id = $"mock-item-{userId}";
        _connections[id] = new BankConnection(id, userId, "Banco Teste", BankConnectionStatus.Connected, DateTime.UtcNow);
        return Task.FromResult(new ConnectSession($"zeno://openfinance/callback?item={id}", null));
    }

    public Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(Guid userId, CancellationToken ct = default)
    {
        IReadOnlyList<BankConnection> list = _connections.Values.Where(c => c.UserId == userId).ToList();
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

    public string? ParseWebhook(IReadOnlyDictionary<string, string> headers, string rawBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("connectionId", out var value) &&
                value.ValueKind == JsonValueKind.String)
                return value.GetString();

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
