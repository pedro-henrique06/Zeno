namespace Zeno.Application.OpenFinance;

/// <summary>Evento do provedor, já traduzido para o vocabulário do Zeno. Sem dados bancários.</summary>
public abstract record OpenFinanceEvent;

/// <summary>Nova conexão. O UserId vem do client_ref gravado na connect session.</summary>
public sealed record ConnectionCreatedEvent(string ConnectionId, Guid? UserId) : OpenFinanceEvent;

/// <summary>Há movimentação nova. Buscar os dados pela API.</summary>
public sealed record ConnectionUpdatedEvent(string ConnectionId) : OpenFinanceEvent;

/// <summary>Erro, consentimento vencido ou revogado. A conexão continua cobrada até ser desconectada.</summary>
public sealed record ConnectionErrorEvent(string ConnectionId) : OpenFinanceEvent;

public sealed record IgnoredEvent : OpenFinanceEvent;
