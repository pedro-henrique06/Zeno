using Zeno.Application.OpenFinance;

namespace Zeno.Application.Interfaces;

public interface IOpenFinanceService
{
    /// <exception cref="OpenFinanceNotEntitledException">Usuário sem plano pago.</exception>
    Task<ConnectSession> CreateConnectSessionAsync(Guid userId, string? bankId = null, CancellationToken ct = default);

    /// <summary>Somente as conexões do usuário.</summary>
    Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(Guid userId, CancellationToken ct = default);

    /// <exception cref="OpenFinanceConnectionNotFoundException">A conexão não é do usuário.</exception>
    Task DisconnectAsync(Guid userId, string connectionId, CancellationToken ct = default);

    /// <exception cref="OpenFinanceConnectionNotFoundException">A conexão não é do usuário.</exception>
    Task<OpenFinanceSyncResult> SyncAsync(Guid userId, string connectionId, DateOnly from, DateOnly to, CancellationToken ct = default);
}
