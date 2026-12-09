using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;
using Zeno.Application.Responses.Common;

namespace Zeno.Controllers;

public sealed record ConnectRequest(string? BankId);

[ApiController]
[Route("api/openfinance")]
public class OpenFinanceController : AppControllerBase
{
    private readonly IOpenFinanceService _service;

    public OpenFinanceController(IOpenFinanceService service)
    {
        _service = service;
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

    /// <summary>Contas e transações desde <paramref name="from"/> (yyyy-MM-dd). Sem "from", usa os últimos 90 dias.</summary>
    [HttpGet("connections/{id}/sync")]
    public async Task<IActionResult> Sync(string id, [FromQuery] string? from, CancellationToken ct)
    {
        var userId = GetUserId();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var fromDate = today.AddDays(-90);

        if (!string.IsNullOrWhiteSpace(from) &&
            !DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out fromDate))
        {
            return BadRequest(ApiResponse<bool>.Fail("O parâmetro 'from' deve estar no formato yyyy-MM-dd."));
        }

        try
        {
            var result = await _service.SyncAsync(userId, id, fromDate, today, ct);
            return Ok(ApiResponse<OpenFinanceSyncResult>.Ok(result));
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

    private ObjectResult ProviderUnavailable() =>
        StatusCode(
            StatusCodes.Status502BadGateway,
            ApiResponse<bool>.Fail("Falha ao consultar o provedor de Open Finance. Tente novamente."));
}
