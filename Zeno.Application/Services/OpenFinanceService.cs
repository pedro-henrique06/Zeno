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

    public async Task<ConnectSession> CreateConnectSessionAsync(Guid userId, string? bankId = null, CancellationToken ct = default)
    {
        if (!await _entitlement.HasAccessAsync(userId, ct))
            throw new OpenFinanceNotEntitledException();

        return await _provider.CreateConnectSessionAsync(userId, bankId, ct);
    }

    public async Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(Guid userId, CancellationToken ct = default)
    {
        var all = await _provider.ListConnectionsAsync(ct);
        return all.Where(c => c.UserId == userId).ToList();
    }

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

        // Sequencial de propósito: o limite é de 2 req/s por workspace.
        foreach (var account in accounts)
        {
            var batch = await _provider.ListTransactionsAsync(new TransactionQuery(account.Id, from, to), ct);
            transactions.AddRange(batch);
        }

        return new OpenFinanceSyncResult(accounts, transactions, DateTime.UtcNow);
    }

    private async Task EnsureOwnsAsync(Guid userId, string connectionId, CancellationToken ct)
    {
        var owned = await ListConnectionsAsync(userId, ct);
        if (!owned.Any(c => c.Id == connectionId))
            throw new OpenFinanceConnectionNotFoundException();
    }
}
