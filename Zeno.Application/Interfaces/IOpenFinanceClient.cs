using System.Text.Json;

namespace Zeno.Application.Interfaces;

/// <summary>
/// Cliente REST do Banco MCP (Open Finance). Toda chamada recebe o token do usuario dono dos dados,
/// para que um usuario nunca alcance as conexoes de outro.
/// </summary>
public interface IOpenFinanceClient
{
    /// <summary>Chama um endpoint <c>POST</c> e devolve o campo <c>result</c> da resposta.</summary>
    Task<JsonElement> PostAsync(string path, string userToken, object? body = null, CancellationToken cancellationToken = default);
}
