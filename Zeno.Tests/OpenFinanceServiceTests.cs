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

    /// <summary>Lista do workspace inteiro, como o provedor devolve. A posse vem do UserId de cada conexão.</summary>
    private void SetWorkspaceConnections(params BankConnection[] connections)
    {
        IReadOnlyList<BankConnection> list = connections;
        _provider.Setup(p => p.ListConnectionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(list);
    }

    private static BankConnection Connection(string id, Guid? owner) =>
        new(id, owner, "Banco Teste", BankConnectionStatus.Connected, null);

    [Fact]
    public async Task CreateConnectSession_WithoutEntitlement_ThrowsAndDoesNotCallProvider()
    {
        _entitlement.Setup(e => e.HasAccessAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        await Assert.ThrowsAsync<OpenFinanceNotEntitledException>(
            () => CreateService().CreateConnectSessionAsync(_userId));

        _provider.Verify(
            p => p.CreateConnectSessionAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateConnectSession_WithEntitlement_ReturnsProviderSession()
    {
        _entitlement.Setup(e => e.HasAccessAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _provider.Setup(p => p.CreateConnectSessionAsync(_userId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ConnectSession("cs_1", "https://example.test/connect", null));

        var session = await CreateService().CreateConnectSessionAsync(_userId);

        Assert.Equal("cs_1", session.Id);
        Assert.Equal("https://example.test/connect", session.Url);
    }

    [Fact]
    public async Task SearchBanks_TrimsTheQuery_AndReturnsProviderBanks()
    {
        IReadOnlyList<BankConnector> banks = [new BankConnector("612", "Nubank", "open_finance", "PERSONAL_BANK")];
        _provider.Setup(p => p.SearchConnectorsAsync("nubank", It.IsAny<CancellationToken>())).ReturnsAsync(banks);

        var result = await CreateService().SearchBanksAsync("  nubank ");

        Assert.Equal("612", Assert.Single(result).Id);
        _entitlement.Verify(e => e.HasAccessAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ListConnections_ReturnsOnlyTheUsersConnections()
    {
        SetWorkspaceConnections(
            Connection("item-mine", _userId),
            Connection("item-theirs", _otherUserId),
            Connection("item-unowned", null));

        var result = await CreateService().ListConnectionsAsync(_userId);

        var only = Assert.Single(result);
        Assert.Equal("item-mine", only.Id);
    }

    [Fact]
    public async Task Disconnect_ConnectionOfAnotherUser_ThrowsAndDoesNotDisconnect()
    {
        SetWorkspaceConnections(Connection("item-theirs", _otherUserId));

        await Assert.ThrowsAsync<OpenFinanceConnectionNotFoundException>(
            () => CreateService().DisconnectAsync(_userId, "item-theirs"));

        _provider.Verify(p => p.DisconnectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DisconnectAll_DisconnectsOnlyTheUsersConnections()
    {
        SetWorkspaceConnections(
            Connection("item-mine-1", _userId),
            Connection("item-mine-2", _userId),
            Connection("item-theirs", _otherUserId));

        await CreateService().DisconnectAllAsync(_userId);

        _provider.Verify(p => p.DisconnectAsync("item-mine-1", It.IsAny<CancellationToken>()), Times.Once);
        _provider.Verify(p => p.DisconnectAsync("item-mine-2", It.IsAny<CancellationToken>()), Times.Once);
        _provider.Verify(p => p.DisconnectAsync("item-theirs", It.IsAny<CancellationToken>()), Times.Never);
    }
}
