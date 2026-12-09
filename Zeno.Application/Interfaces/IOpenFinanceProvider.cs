using Zeno.Application.OpenFinance;

namespace Zeno.Application.Interfaces;

/// <summary>
/// Contrato que todo provedor de Open Finance precisa cumprir.
/// Para trocar de provedor (Banco MCP -> Pluggy direto, por exemplo), basta outra implementação.
/// </summary>
public interface IOpenFinanceProvider
{
    string Name { get; }

    /// <summary>Cria a sessão de conexão. O redirect_uri vem da configuração do provedor.</summary>
    Task<ConnectSession> CreateConnectSessionAsync(Guid userId, string? bankId = null, CancellationToken ct = default);

    /// <summary>Todas as conexões do workspace. Quem chama filtra pelo UserId.</summary>
    Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(CancellationToken ct = default);

    Task DisconnectAsync(string connectionId, CancellationToken ct = default);

    Task<IReadOnlyList<BankAccount>> ListAccountsAsync(string connectionId, CancellationToken ct = default);

    Task<IReadOnlyList<BankTransaction>> ListTransactionsAsync(TransactionQuery query, CancellationToken ct = default);

    /// <summary>Valida a assinatura e traduz o webhook. Retorna null se a assinatura for inválida.</summary>
    OpenFinanceEvent? ParseWebhook(IReadOnlyDictionary<string, string> headers, string rawBody);
}
