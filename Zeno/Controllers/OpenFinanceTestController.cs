using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Zeno.Application.Interfaces;
using Zeno.Application.Responses.Common;
using Zeno.Application.Services;

namespace Zeno.Controllers;

/// <summary>
/// Endpoints de teste do Banco MCP. Chamam apenas ferramentas de leitura, usando o token do proprio usuario logado.
/// Nada aqui sincroniza, desconecta ou altera categorias. Pode ser removido antes de producao.
/// </summary>
[ApiController]
[Route("api/openfinance/test")]
public class OpenFinanceTestController : AppControllerBase
{
    /// <summary>Nome amigavel da ferramenta -> caminho REST no Banco MCP (todas sao POST).</summary>
    private static readonly IReadOnlyDictionary<string, string> ReadOnlyTools = new Dictionary<string, string>
    {
        ["connectors-search"] = "connectors/search",
        ["connections"] = "connections/list",
        ["connection-status"] = "connections/status",
        ["provider-status"] = "provider/status",
        ["accounts"] = "accounts/list",
        ["account-details"] = "accounts/detail",
        ["account-balance"] = "accounts/balance",
        ["transactions"] = "transactions/list",
        ["transactions-by-item"] = "transactions/by-item",
        ["credit-card-bills"] = "credit-card-bills/list",
        ["credit-card-bill-details"] = "credit-card-bills/detail",
        ["investments"] = "investments/list",
        ["investment-transactions"] = "investments/transactions/list",
        ["loans"] = "loans/list",
        ["loan-details"] = "loans/detail",
        ["categories"] = "categories/list"
    };

    private readonly IOpenFinanceAuthService _auth;
    private readonly IOpenFinanceClient _client;

    public OpenFinanceTestController(IOpenFinanceAuthService auth, IOpenFinanceClient client)
    {
        _auth = auth;
        _client = client;
    }

    /// <summary>Lista as ferramentas liberadas para teste.</summary>
    [HttpGet("tools")]
    public IActionResult ListTools()
    {
        return Ok(ApiResponse<IEnumerable<string>>.Ok(ReadOnlyTools.Keys.ToList()));
    }

    /// <summary>
    /// Chama uma ferramenta de leitura do Banco MCP. O corpo JSON e repassado como esta (ex.: {"item":"612"}).
    /// </summary>
    [HttpPost("{tool}")]
    public async Task<IActionResult> Call(string tool, [FromBody] JsonElement? body, CancellationToken cancellationToken)
    {
        if (!ReadOnlyTools.TryGetValue(tool, out var path))
        {
            return NotFound(new { message = $"Ferramenta '{tool}' não está liberada para teste. Use GET api/openfinance/test/tools." });
        }

        var token = await _auth.GetAccessTokenAsync(GetUserId(), cancellationToken);
        if (token is null)
        {
            return Conflict(new { message = "Nenhum banco conectado. Chame POST api/openfinance/connection/authorize e conclua a autorização." });
        }

        try
        {
            var result = await _client.PostAsync(path, token, body, cancellationToken);
            return Ok(ApiResponse<JsonElement>.Ok(result));
        }
        catch (OpenFinanceException ex)
        {
            var status = ex.StatusCode is >= 400 and <= 599 ? ex.StatusCode : StatusCodes.Status502BadGateway;
            // Devolve o corpo original do provedor: ele pode trazer links (ex.: connect_url) que o teste precisa ver.
            if (!string.IsNullOrWhiteSpace(ex.RawBody))
                return StatusCode(status, JsonSerializer.Deserialize<JsonElement>(ex.RawBody));
            return StatusCode(status, new { code = ex.Code, message = ex.Message });
        }
    }
}
