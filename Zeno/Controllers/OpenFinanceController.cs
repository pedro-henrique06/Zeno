using Microsoft.AspNetCore.Mvc;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;
using Zeno.Application.Responses.Common;
using Zeno.Application.Responses.OpenFinance;

namespace Zeno.Controllers;

public sealed record ConnectRequest(string? BankId);

[ApiController]
[Route("api/openfinance")]
public class OpenFinanceController : AppControllerBase
{
    private readonly IOpenFinanceService _service;
    private readonly IOpenFinanceSyncService _sync;

    public OpenFinanceController(IOpenFinanceService service, IOpenFinanceSyncService sync)
    {
        _service = service;
        _sync = sync;
    }

    /// <summary>Cria a connect session. O app abre connect_url no navegador. 402 sem plano pago.</summary>
    [HttpPost("connect")]
    public async Task<IActionResult> Connect([FromBody] ConnectRequest? request, CancellationToken ct)
    {
        var userId = GetUserId();
        try
        {
            var session = await _service.CreateConnectSessionAsync(userId, request?.BankId, ct);
            return Ok(ApiResponse<ConnectSession>.Ok(session));
        }
        catch (OpenFinanceNotEntitledException ex)
        {
            return StatusCode(StatusCodes.Status402PaymentRequired, ApiResponse<bool>.Fail(ex.Message));
        }
        catch (ProviderException)
        {
            return ProviderUnavailable();
        }
    }

    /// <summary>Busca bancos pelo nome, para o usuário escolher no app antes de conectar.</summary>
    [HttpGet("banks")]
    public async Task<IActionResult> SearchBanks([FromQuery] string? q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
            return BadRequest(ApiResponse<bool>.Fail("Digite pelo menos 2 letras para buscar o banco."));

        try
        {
            var banks = await _service.SearchBanksAsync(q, ct);
            return Ok(ApiResponse<IReadOnlyList<BankConnector>>.Ok(banks));
        }
        catch (ProviderException)
        {
            return ProviderUnavailable();
        }
    }

    [HttpGet("connections")]
    public async Task<IActionResult> ListConnections(CancellationToken ct)
    {
        var userId = GetUserId();
        try
        {
            var connections = await _service.ListConnectionsAsync(userId, ct);
            return Ok(ApiResponse<IReadOnlyList<BankConnection>>.Ok(connections));
        }
        catch (ProviderException)
        {
            return ProviderUnavailable();
        }
    }

    [HttpDelete("connections/{id}")]
    public async Task<IActionResult> Disconnect(string id, CancellationToken ct)
    {
        var userId = GetUserId();
        try
        {
            await _service.DisconnectAsync(userId, id, ct);
            return Ok(ApiResponse<bool>.Ok(true));
        }
        catch (OpenFinanceConnectionNotFoundException ex)
        {
            return NotFound(ApiResponse<bool>.Fail(ex.Message));
        }
        catch (ProviderException)
        {
            return ProviderUnavailable();
        }
    }

    /// <summary>
    /// Importa para os lançamentos do usuário as transações e faturas das conexões dele no período.
    /// Sem datas, usa os últimos 90 dias. Itens já importados são ignorados.
    /// </summary>
    [HttpPost("sync")]
    public async Task<IActionResult> Sync([FromBody] OpenFinanceSyncRequest? request, CancellationToken ct)
    {
        var userId = GetUserId();
        var to = request?.To ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var from = request?.From ?? to.AddDays(-90);

        try
        {
            var result = await _sync.SyncAsync(userId, from, to, ct);
            return Ok(ApiResponse<OpenFinanceSyncResponse>.Ok(result));
        }
        catch (ProviderException)
        {
            return ProviderUnavailable();
        }
    }

    private ObjectResult ProviderUnavailable() =>
        StatusCode(
            StatusCodes.Status502BadGateway,
            ApiResponse<bool>.Fail("Falha ao consultar o provedor de Open Finance. Tente novamente."));
}
