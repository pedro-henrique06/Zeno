using Moq;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;
using Zeno.Application.Services;

namespace Zeno.Tests;

public class OpenFinanceServiceTests
{
    private readonly Mock<IOpenFinanceProvider> _provider = new();
    private readonly Mock<IOpenFinanceEntitlement> _entitlement = new();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _otherUserId = Guid.NewGuid();

    private OpenFinanceService CreateService() => new(_provider.Object, _entitlement.Object);

    private void SetConnections(Guid userId, params string[] connectionIds)
    {
        var connections = connectionIds
            .Select(id => new BankConnection(id, userId, "Banco Teste", BankConnectionStatus.Connected, null))
            .ToList();

        _provider.Setup(p => p.ListConnectionsAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(connections);
    }

    [Fact]
    public async Task CreateConnectSession_WithoutEntitlement_ThrowsAndDoesNotCallProvider()
    {
        _entitlement.Setup(e => e.HasAccessAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        await Assert.ThrowsAsync<OpenFinanceNotEntitledException>(
            () => CreateService().CreateConnectSessionAsync(_userId));

        _provider.Verify(
            p => p.CreateConnectSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateConnectSession_WithEntitlement_ReturnsProviderSession()
    {
        _entitlement.Setup(e => e.HasAccessAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _provider.Setup(p => p.CreateConnectSessionAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ConnectSession("https://example.test/connect", null));

        var session = await CreateService().CreateConnectSessionAsync(_userId);

        Assert.Equal("https://example.test/connect", session.Url);
    }

    [Fact]
    public async Task Disconnect_ConnectionOfAnotherUser_ThrowsAndDoesNotDisconnect()
    {
        SetConnections(_userId, "item-mine");

        await Assert.ThrowsAsync<OpenFinanceConnectionNotFoundException>(
            () => CreateService().DisconnectAsync(_userId, "item-of-someone-else"));

        _provider.Verify(p => p.DisconnectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Sync_ConnectionOfAnotherUser_ThrowsAndDoesNotFetchData()
    {
        // O usuário não tem conexões; a conexão pertence a outro usuário.
        SetConnections(_userId);
        SetConnections(_otherUserId, "item-theirs");

        await Assert.ThrowsAsync<OpenFinanceConnectionNotFoundException>(
            () => CreateService().SyncAsync(_userId, "item-theirs", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 9)));

        _provider.Verify(p => p.ListAccountsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Sync_OwnedConnection_FetchesTransactionsForEachAccount()
    {
        SetConnections(_userId, "item-1");

        IReadOnlyList<BankAccount> accounts =
        [
            new BankAccount("acc-a", "item-1", "Corrente", BankAccountType.Checking, 100m, "BRL"),
            new BankAccount("acc-b", "item-1", "Cartão", BankAccountType.CreditCard, -50m, "BRL"),
        ];
        _provider.Setup(p => p.ListAccountsAsync("item-1", It.IsAny<CancellationToken>())).ReturnsAsync(accounts);

        _provider.Setup(p => p.ListTransactionsAsync(
                It.Is<TransactionQuery>(q => q.AccountId == "acc-a"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BankTransaction>
            {
                new("tx-1", "acc-a", new DateOnly(2026, 12, 8), "PIX Mercado", -142.30m, "Mercado", BankTransactionKind.Pix),
            });

        _provider.Setup(p => p.ListTransactionsAsync(
                It.Is<TransactionQuery>(q => q.AccountId == "acc-b"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BankTransaction>
            {
                new("tx-2", "acc-b", new DateOnly(2026, 12, 9), "Fatura", -812.90m, null, BankTransactionKind.Credit),
            });

        var from = new DateOnly(2026, 12, 1);
        var to = new DateOnly(2026, 12, 9);
        var result = await CreateService().SyncAsync(_userId, "item-1", from, to);

        Assert.Equal(2, result.Accounts.Count);
        Assert.Equal(2, result.Transactions.Count);
        Assert.Contains(result.Transactions, t => t.ExternalId == "tx-1");
        Assert.Contains(result.Transactions, t => t.ExternalId == "tx-2");
        _provider.Verify(p => p.ListTransactionsAsync(
                It.Is<TransactionQuery>(q => q.From == from && q.To == to), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }
}
