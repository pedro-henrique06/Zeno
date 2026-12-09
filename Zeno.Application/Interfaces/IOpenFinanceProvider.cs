using Zeno.Application.OpenFinance;

namespace Zeno.Application.Interfaces;

/// <summary>
/// Contrato que todo provedor de Open Finance precisa cumprir.
/// Para trocar de provedor (Banco MCP -> Pluggy direto, por exemplo), basta outra implementação.
/// </summary>
public interface IOpenFinanceProvider
{
    string Name { get; }

    Task<ConnectSession> CreateConnectSessionAsync(Guid userId, CancellationToken ct = default);

    Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(Guid userId, CancellationToken ct = default);

    Task DisconnectAsync(string connectionId, CancellationToken ct = default);

    Task<IReadOnlyList<BankAccount>> ListAccountsAsync(string connectionId, CancellationToken ct = default);

    Task<IReadOnlyList<BankTransaction>> ListTransactionsAsync(TransactionQuery query, CancellationToken ct = default);

    /// <summary>
    /// Valida e interpreta um webhook. Retorna o id da conexão com novidades, ou null se for inválido ou irrelevante.
    /// </summary>
    string? ParseWebhook(IReadOnlyDictionary<string, string> headers, string rawBody);
}
