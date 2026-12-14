using Zeno.Application.OpenFinance;

namespace Zeno.Application.Interfaces;

public interface IOpenFinanceService
{
    /// <exception cref="OpenFinanceNotEntitledException">Usuário sem plano pago.</exception>
    Task<ConnectSession> CreateConnectSessionAsync(Guid userId, string? bankId = null, CancellationToken ct = default);

    /// <summary>Bancos disponíveis para conexão, pelo nome. Não exige plano pago.</summary>
    Task<IReadOnlyList<BankConnector>> SearchBanksAsync(string query, CancellationToken ct = default);

    /// <summary>Somente as conexões do usuário.</summary>
    Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(Guid userId, CancellationToken ct = default);

    /// <exception cref="OpenFinanceConnectionNotFoundException">A conexão não é do usuário.</exception>
    Task DisconnectAsync(Guid userId, string connectionId, CancellationToken ct = default);

    /// <summary>Desconecta todos os bancos do usuário. Usado na exclusão de conta: uma falha interrompe a exclusão.</summary>
    Task DisconnectAllAsync(Guid userId, CancellationToken ct = default);
}
