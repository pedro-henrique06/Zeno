using System.Text.Json.Serialization;

namespace Zeno.Application.OpenFinance;

// Modelos do domínio do Zeno. Nenhum tipo do provedor (Banco MCP, Pluggy...) sai da camada de provedores.

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BankConnectionStatus
{
    Pending,
    Connected,
    Error,
    Disconnected,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BankAccountType
{
    Checking,
    Savings,
    CreditCard,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BankTransactionKind
{
    Pix,
    Debit,
    Credit,
    Transfer,
    Other,
}

/// <summary>URL que o app abre para o usuário autorizar um banco.</summary>
public sealed record ConnectSession(string Url, DateTime? ExpiresAt);

/// <summary>Id é o id da conexão no provedor (ex.: item_id).</summary>
public sealed record BankConnection(
    string Id,
    Guid UserId,
    string InstitutionName,
    BankConnectionStatus Status,
    DateTime? LastSyncAt);

public sealed record BankAccount(
    string Id,
    string ConnectionId,
    string Name,
    BankAccountType Type,
    decimal Balance,
    string Currency);

/// <summary>Amount negativo = saída, positivo = entrada. ExternalId é estável no provedor (evita duplicar).</summary>
public sealed record BankTransaction(
    string ExternalId,
    string AccountId,
    DateOnly Date,
    string Description,
    decimal Amount,
    string? Category,
    BankTransactionKind Kind);

public sealed record TransactionQuery(string AccountId, DateOnly From, DateOnly To);

public sealed record OpenFinanceSyncResult(
    IReadOnlyList<BankAccount> Accounts,
    IReadOnlyList<BankTransaction> Transactions,
    DateTime SyncedAt);
