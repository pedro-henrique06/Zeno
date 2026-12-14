using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Zeno.Application.Exceptions;
using Zeno.Application.Interfaces;
using Zeno.Application.Services;
using Zeno.Domain.Entry;
using Zeno.Domain.Enum;
using Zeno.Domain.Interfaces;

namespace Zeno.Tests;

public class OpenFinanceSyncServiceTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateOnly From = new(2026, 12, 1);
    private static readonly DateOnly To = new(2026, 12, 31);

    private readonly Mock<IOpenFinanceClient> _client = new();
    private readonly Mock<IOpenFinanceAuthService> _auth = new();
    private readonly Mock<IEntryRepository> _entries = new();
    private readonly List<Entry> _created = new();

    public OpenFinanceSyncServiceTests()
    {
        _auth.Setup(a => a.GetAccessTokenAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync("token");

        _entries.Setup(r => r.CreateAsync(It.IsAny<Entry>()))
            .Callback((Entry e) => _created.Add(e))
            .ReturnsAsync((Entry e) => e);

        _entries.Setup(r => r.GetExistingExternalIdsAsync(UserId, It.IsAny<IReadOnlyCollection<string>>()))
            .ReturnsAsync(new HashSet<string>());
    }

    private OpenFinanceSyncService CreateService() => new(
        _client.Object,
        _auth.Object,
        _entries.Object,
        Options.Create(new OpenFinanceOptions { MinRequestIntervalMs = 0 }),
        NullLogger<OpenFinanceSyncService>.Instance);

    private void SetupProvider(string accountsJson, string transactionsJson, string billsJson)
    {
        _client.Setup(c => c.PostAsync("accounts/list", It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Json(accountsJson));
        _client.Setup(c => c.PostAsync("transactions/list", It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Json(transactionsJson));
        _client.Setup(c => c.PostAsync("credit-card-bills/list", It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Json(billsJson));
    }

    private const string Accounts = """
        {"success":true,"data":{"total":2,"results":[
          {"id":"acc-1","name":"XP","type":"BANK"},
          {"id":"card-1","name":"Cartão XP Visa","type":"CREDIT"}
        ]}}
        """;

    private const string Transactions = """
        {"success":true,"data":{"total":3,"page":1,"totalPages":1,"results":[
          {"id":"t1","status":"POSTED","amount":"-37.30","type":"DEBIT","date":"2026-12-07T13:57:13.935Z","description":"RODOSNACK","category":"Eating out"},
          {"id":"t2","status":"POSTED","amount":"191.63","type":"CREDIT","date":"2026-12-09T01:51:00.472Z","description":"Pix recebido"},
          {"id":"t3","status":"PENDING","amount":"-10.00","type":"DEBIT","date":"2026-12-09T01:51:00.472Z","description":"Pendente"},
          {"id":"t4","status":"POSTED","amount":"-2113.49","type":"DEBIT","date":"2026-12-03T23:51:10.102Z","description":"PAGAMENTO DE FATURA"}
        ]}}
        """;

    private const string Bills = """
        {"success":true,"data":{"total":2,"results":[
          {"id":"b1","dueDate":"2026-12-25T00:00:00.000Z","totalAmount":"3514.51"},
          {"id":"b2","dueDate":"2027-01-25T00:00:00.000Z","totalAmount":"120.00"}
        ]}}
        """;

    [Fact]
    public async Task Sync_ImportsPostedTransactionsAndBillsInRange()
    {
        SetupProvider(Accounts, Transactions, Bills);

        var result = await CreateService().SyncAsync(UserId, From, To);

        Assert.Equal(2, result.Accounts);
        Assert.Equal(3, result.Imported);
        Assert.Equal(0, result.Skipped);

        Assert.Equal(3, _created.Count);

        var expense = _created.Single(e => e.ExternalId == "tx:t1");
        Assert.Equal(EntryKind.Saida, expense.Kind);
        Assert.Equal(37.30m, expense.Value);

        var income = _created.Single(e => e.ExternalId == "tx:t2");
        Assert.Equal(EntryKind.Entrada, income.Kind);
        Assert.Equal(191.63m, income.Value);

        var bill = _created.Single(e => e.ExternalId == "bill:b1");
        Assert.Equal(EntryKind.Cartao, bill.Kind);
        Assert.Equal(3514.51m, bill.Value);
        Assert.Equal(new DateTime(2026, 12, 25), bill.Date.Date);
        Assert.All(_created, e => Assert.Equal(UserId, e.UserId));

        // O pagamento da fatura nao pode virar despesa: a fatura ja foi importada como "Cartao".
        Assert.DoesNotContain(_created, e => e.ExternalId == "tx:t4");
    }

    [Fact]
    public async Task Sync_SkipsItemsAlreadyImported()
    {
        SetupProvider(Accounts, Transactions, Bills);
        _entries.Setup(r => r.GetExistingExternalIdsAsync(UserId, It.IsAny<IReadOnlyCollection<string>>()))
            .ReturnsAsync(new HashSet<string> { "tx:t1", "bill:b1" });

        var result = await CreateService().SyncAsync(UserId, From, To);

        Assert.Equal(1, result.Imported);
        Assert.Equal(2, result.Skipped);
        Assert.Single(_created);
        Assert.Equal("tx:t2", _created[0].ExternalId);
    }

    [Fact]
    public async Task Sync_ThrowsWhenNoBankIsConnected()
    {
        _auth.Setup(a => a.GetAccessTokenAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

        await Assert.ThrowsAsync<OpenFinanceAuthException>(() => CreateService().SyncAsync(UserId, From, To));

        _client.Verify(c => c.PostAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Sync_RejectsEndDateBeforeStartDate()
    {
        await Assert.ThrowsAsync<AppValidationException>(() => CreateService().SyncAsync(UserId, To, From));
    }

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
