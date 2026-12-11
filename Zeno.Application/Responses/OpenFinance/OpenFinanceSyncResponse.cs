namespace Zeno.Application.Responses.OpenFinance;

/// <summary>Resultado de uma sincronizacao com o Banco MCP.</summary>
/// <param name="Accounts">Quantas contas foram lidas.</param>
/// <param name="Imported">Lancamentos novos criados.</param>
/// <param name="Skipped">Itens que ja estavam importados.</param>
public record OpenFinanceSyncResponse(int Accounts, int Imported, int Skipped);

public record OpenFinanceSyncRequest(DateOnly? From, DateOnly? To);
