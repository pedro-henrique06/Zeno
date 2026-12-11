using Zeno.Application.Responses.OpenFinance;

namespace Zeno.Application.Interfaces;

/// <summary>Importa transacoes e faturas do Banco MCP como lancamentos do usuario.</summary>
public interface IOpenFinanceSyncService
{
    /// <summary>
    /// Importa o periodo informado. Contas correntes viram lancamentos por transacao (somente as ja lancadas, POSTED);
    /// cartoes viram um lancamento "Cartao" por fatura, no vencimento. Itens ja importados sao ignorados.
    /// </summary>
    Task<OpenFinanceSyncResponse> SyncAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}
