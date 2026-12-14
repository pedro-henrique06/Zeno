using Moq;
using Microsoft.Extensions.Logging.Abstractions;
using Zeno.Application.Exceptions;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;
using Zeno.Application.Services;
using Zeno.Domain.Enum;
using Zeno.Domain.Interfaces;
using EntryEntity = Zeno.Domain.Entry.Entry;

namespace Zeno.Tests;

public class OpenFinanceSyncServiceTests
{
    private static readonly DateOnly From = new(2026, 12, 1);
    private static readonly DateOnly To = new(2026, 12, 31);

    private readonly Mock<IOpenFinanceProvider> _provider = new();
    private readonly Mock<IEntryRepository> _entries = new();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _otherUserId = Guid.NewGuid();
    private readonly List<EntryEntity> _created = new();

    public OpenFinanceSyncServiceTests()
    {
        _entries.Setup(e => e.GetExistingExternalIdsAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<string>>()))
            .ReturnsAsync(new HashSet<string>());
        _entries.Setup(e => e.CreateAsync(It.IsAny<EntryEntity>()))
            .Callback<EntryEntity>(e => _created.Add(e))
            .ReturnsAsync((EntryEntity e) => e);
    }

    private OpenFinanceSyncService CreateService() =>
        new(_provider.Object, _entries.Object, NullLogger<OpenFinanceSyncService>.Instance);

    private static BankConnection Connection(string id, Guid? owner, BankConnectionStatus status = BankConnectionStatus.Connected) =>
        new(id, owner, "Banco Teste", status, null);

    private void SetConnections(params BankConnection[] connections)
    {
        IReadOnlyList<BankConnection> list = connections;
        _provider.Setup(p => p.ListConnectionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(list);
    }

    private void SetAccounts(string connectionId, params BankAccount[] accounts)
    {
        IReadOnlyList<BankAccount> list = accounts;
        _provider.Setup(p => p.ListAccountsAsync(connectionId, It.IsAny<CancellationToken>())).ReturnsAsync(list);
    }

    [Fact]
    public async Task Sync_ImportsPostedTransactions_WithSignAndExternalId()
    {
        SetConnections(Connection("item-1", _userId));
        SetAccounts("item-1", new BankAccount("acc-cc", "item-1", "Corrente", BankAccountType.Checking, 0m, "BRL"));
        _provider.Setup(p => p.ListTransactionsAsync(It.IsAny<TransactionQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BankTransaction>
            {
                new("tx-1", "acc-cc", new DateOnly(2026, 12, 8), "PIX Mercado", -142.30m, "Mercado", BankTransactionKind.Pix),
                new("tx-2", "acc-cc", new DateOnly(2026, 12, 9), "Salário", 5200m, "Renda", BankTransactionKind.Transfer),
            });

        var result = await CreateService().SyncAsync(_userId, From, To);

        Assert.Equal(2, result.Imported);
        Assert.Equal(0, result.Skipped);
        var expense = Assert.Single(_created, e => e.ExternalId == "tx:tx-1");
        Assert.Equal(EntryKind.Saida, expense.Kind);
        Assert.Equal(142.30m, expense.Value);
        Assert.Equal("Mercado", expense.Description);
        var income = Assert.Single(_created, e => e.ExternalId == "tx:tx-2");
        Assert.Equal(EntryKind.Entrada, income.Kind);
    }

    [Fact]
    public async Task Sync_SkipsCardBillPayments_AndZeroAmounts()
    {
        SetConnections(Connection("item-1", _userId));
        SetAccounts("item-1", new BankAccount("acc-cc", "item-1", "Corrente", BankAccountType.Checking, 0m, "BRL"));
        _provider.Setup(p => p.ListTransactionsAsync(It.IsAny<TransactionQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BankTransaction>
            {
                new("tx-pay", "acc-cc", From, "PAGAMENTO DE FATURA CARTAO", -812.90m, null, BankTransactionKind.Other),
                new("tx-zero", "acc-cc", From, "Ajuste", 0m, null, BankTransactionKind.Other),
            });

        var result = await CreateService().SyncAsync(_userId, From, To);

        Assert.Equal(0, result.Imported);
        Assert.Empty(_created);
    }

    [Fact]
    public async Task Sync_ImportsCardBills_AsCartao_OnlyInsideThePeriod()
    {
        SetConnections(Connection("item-1", _userId));
        SetAccounts("item-1", new BankAccount("acc-card", "item-1", "Nubank", BankAccountType.CreditCard, 0m, "BRL"));
        _provider.Setup(p => p.ListCardBillsAsync("acc-card", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<CardBill>
            {
                new("bill-dec", "acc-card", new DateOnly(2026, 12, 15), 812.90m),
                new("bill-jan", "acc-card", new DateOnly(2027, 1, 15), 300m),
            });

        var result = await CreateService().SyncAsync(_userId, From, To);

        Assert.Equal(1, result.Imported);
        var bill = Assert.Single(_created);
        Assert.Equal("bill:bill-dec", bill.ExternalId);
        Assert.Equal(EntryKind.Cartao, bill.Kind);
        Assert.Equal(812.90m, bill.Value);
        Assert.Equal("Fatura Nubank", bill.Title);
    }

    [Fact]
    public async Task Sync_IgnoresConnectionsOfOtherUsers_AndNotConnectedOnes()
    {
        SetConnections(
            Connection("item-theirs", _otherUserId),
            Connection("item-error", _userId, BankConnectionStatus.Error));

        var result = await CreateService().SyncAsync(_userId, From, To);

        Assert.Equal(0, result.Accounts);
        _provider.Verify(p => p.ListAccountsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_created);
    }

    [Fact]
    public async Task Sync_SkipsItemsAlreadyImported()
    {
        SetConnections(Connection("item-1", _userId));
        SetAccounts("item-1", new BankAccount("acc-cc", "item-1", "Corrente", BankAccountType.Checking, 0m, "BRL"));
        _provider.Setup(p => p.ListTransactionsAsync(It.IsAny<TransactionQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BankTransaction>
            {
                new("tx-1", "acc-cc", From, "PIX", -10m, null, BankTransactionKind.Pix),
                new("tx-2", "acc-cc", From, "PIX", -20m, null, BankTransactionKind.Pix),
            });
        _entries.Setup(e => e.GetExistingExternalIdsAsync(_userId, It.IsAny<IReadOnlyCollection<string>>()))
            .ReturnsAsync(new HashSet<string> { "tx:tx-1" });

        var result = await CreateService().SyncAsync(_userId, From, To);

        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.Skipped);
        Assert.Equal("tx:tx-2", Assert.Single(_created).ExternalId);
    }

    [Fact]
    public async Task Sync_ImportsFromEveryBankOfTheUser()
    {
        SetConnections(Connection("item-1", _userId), Connection("item-2", _userId));
        SetAccounts("item-1", new BankAccount("acc-a", "item-1", "Nubank", BankAccountType.Checking, 0m, "BRL"));
        SetAccounts("item-2", new BankAccount("acc-b", "item-2", "Itaú", BankAccountType.Checking, 0m, "BRL"));
        _provider.Setup(p => p.ListTransactionsAsync(It.Is<TransactionQuery>(q => q.AccountId == "acc-a"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BankTransaction> { new("tx-a", "acc-a", From, "PIX A", -10m, null, BankTransactionKind.Pix) });
        _provider.Setup(p => p.ListTransactionsAsync(It.Is<TransactionQuery>(q => q.AccountId == "acc-b"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BankTransaction> { new("tx-b", "acc-b", From, "PIX B", -20m, null, BankTransactionKind.Pix) });

        var result = await CreateService().SyncAsync(_userId, From, To);

        Assert.Equal(2, result.Accounts);
        Assert.Equal(2, result.Imported);
        Assert.Equal(0, result.FailedConnections);
        Assert.Contains(_created, e => e.ExternalId == "tx:tx-a");
        Assert.Contains(_created, e => e.ExternalId == "tx:tx-b");
    }

    [Fact]
    public async Task Sync_OneBankFails_OthersAreStillImported()
    {
        SetConnections(Connection("item-1", _userId), Connection("item-2", _userId));
        SetAccounts("item-1", new BankAccount("acc-a", "item-1", "Nubank", BankAccountType.Checking, 0m, "BRL"));
        _provider.Setup(p => p.ListAccountsAsync("item-2", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ProviderException("Banco MCP accounts/list: 503", 503, true));
        _provider.Setup(p => p.ListTransactionsAsync(It.IsAny<TransactionQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BankTransaction> { new("tx-a", "acc-a", From, "PIX A", -10m, null, BankTransactionKind.Pix) });

        var result = await CreateService().SyncAsync(_userId, From, To);

        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.FailedConnections);
        Assert.Equal("tx:tx-a", Assert.Single(_created).ExternalId);
    }

    [Fact]
    public async Task Sync_EveryBankFails_Throws()
    {
        SetConnections(Connection("item-1", _userId), Connection("item-2", _userId));
        _provider.Setup(p => p.ListAccountsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ProviderException("Banco MCP accounts/list: 503", 503, true));

        await Assert.ThrowsAsync<ProviderException>(() => CreateService().SyncAsync(_userId, From, To));

        Assert.Empty(_created);
    }

    [Fact]
    public async Task Sync_ReversedPeriod_Throws()
    {
        await Assert.ThrowsAsync<AppValidationException>(() => CreateService().SyncAsync(_userId, To, From));

        _provider.Verify(p => p.ListConnectionsAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
