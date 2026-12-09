using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;

namespace Zeno.Application.Services;

public sealed class OpenFinanceService : IOpenFinanceService
{
    private readonly IOpenFinanceProvider _provider;
    private readonly IOpenFinanceEntitlement _entitlement;

    public OpenFinanceService(IOpenFinanceProvider provider, IOpenFinanceEntitlement entitlement)
    {
        _provider = provider;
        _entitlement = entitlement;
    }

    public async Task<ConnectSession> CreateConnectSessionAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await _entitlement.HasAccessAsync(userId, ct))
            throw new OpenFinanceNotEntitledException();

        return await _provider.CreateConnectSessionAsync(userId, ct);
    }

    public Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(Guid userId, CancellationToken ct = default) =>
        _provider.ListConnectionsAsync(userId, ct);

    public async Task DisconnectAsync(Guid userId, string connectionId, CancellationToken ct = default)
    {
        await EnsureOwnsAsync(userId, connectionId, ct);
        await _provider.DisconnectAsync(connectionId, ct);
    }

    public async Task<OpenFinanceSyncResult> SyncAsync(
        Guid userId,
        string connectionId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct = default)
    {
        await EnsureOwnsAsync(userId, connectionId, ct);

        var accounts = await _provider.ListAccountsAsync(connectionId, ct);
        var transactions = new List<BankTransaction>();

        // Sequencial de propósito: o provedor tem limite de ~2 req/s por app.
        foreach (var account in accounts)
        {
            var batch = await _provider.ListTransactionsAsync(new TransactionQuery(account.Id, from, to), ct);
            transactions.AddRange(batch);
        }

        return new OpenFinanceSyncResult(accounts, transactions, DateTime.UtcNow);
    }

    /// <summary>
    /// A posse vem do próprio provedor: ListConnections filtra pelo client_ref (id do usuário).
    /// Assim não precisamos de tabela local de conexões.
    /// </summary>
    private async Task EnsureOwnsAsync(Guid userId, string connectionId, CancellationToken ct)
    {
        var connections = await _provider.ListConnectionsAsync(userId, ct);
        if (!connections.Any(c => c.Id == connectionId))
            throw new OpenFinanceConnectionNotFoundException();
    }
}
