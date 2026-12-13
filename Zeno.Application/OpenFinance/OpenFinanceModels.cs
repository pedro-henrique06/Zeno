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

/// <summary>Sessão de conexão. Url é o connect_url que o app abre para o usuário autorizar o banco.</summary>
public sealed record ConnectSession(string Id, string Url, DateTime? ExpiresAt);

/// <summary>
/// Id é o id da conexão no provedor (item). UserId vem do custom_label, que guarda o client_ref
/// enviado na connect session. É ele que define a posse da conexão. Null = conexão sem dono conhecido.
/// </summary>
public sealed record BankConnection(
    string Id,
    Guid? UserId,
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

/// <summary>Banco disponível para conexão. Id é o connector_id usado como bank_id na connect session.</summary>
public sealed record BankConnector(string Id, string Name, string Access, string Type);

/// <summary>Fatura de cartão. ExternalId é estável no provedor (evita duplicar a fatura no sync).</summary>
public sealed record CardBill(string ExternalId, string AccountId, DateOnly DueDate, decimal Amount);
