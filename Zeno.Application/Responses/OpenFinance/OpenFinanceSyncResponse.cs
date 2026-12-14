namespace Zeno.Application.Responses.OpenFinance;

/// <summary>Resultado de uma sincronizacao com o Banco MCP.</summary>
/// <param name="Accounts">Quantas contas foram lidas.</param>
/// <param name="Imported">Lancamentos novos criados.</param>
/// <param name="Skipped">Itens que ja estavam importados.</param>
/// <param name="FailedConnections">Bancos que falharam nesta sincronização. Os demais foram importados normalmente.</param>
public record OpenFinanceSyncResponse(int Accounts, int Imported, int Skipped, int FailedConnections = 0);

public record OpenFinanceSyncRequest(DateOnly? From, DateOnly? To);
