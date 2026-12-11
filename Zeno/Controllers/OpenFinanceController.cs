using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Zeno.Application.Exceptions;
using Zeno.Application.Interfaces;
using Zeno.Application.Responses.Common;
using Zeno.Application.Services;
using Zeno.Application.Responses.OpenFinance;

namespace Zeno.Controllers;

[ApiController]
[Route("api/openfinance")]
public class OpenFinanceController : AppControllerBase
{
    private const string HtmlContentType = "text/html; charset=utf-8";

    private const string SuccessPage =
        "<!DOCTYPE html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><title>Zeno</title></head>" +
        "<body><p>Conexão com o banco concluída. Você já pode fechar esta janela e voltar ao Zeno.</p></body></html>";

    private const string ErrorPage =
        "<!DOCTYPE html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><title>Zeno</title></head>" +
        "<body><p>Não foi possível concluir a conexão com o banco. Volte ao Zeno e tente novamente.</p></body></html>";

    private readonly IOpenFinanceAuthService _auth;
    private readonly IOpenFinanceSyncService _sync;

    public OpenFinanceController(IOpenFinanceAuthService auth, IOpenFinanceSyncService sync)
    {
        _auth = auth;
        _sync = sync;
    }

    /// <summary>
    /// Importa transacoes e faturas do banco conectado como lancamentos. Sem datas, usa os ultimos 30 dias.
    /// Itens ja importados sao ignorados, entao pode ser chamado de novo sem duplicar.
    /// </summary>
    [HttpPost("sync")]
    public async Task<IActionResult> Sync([FromBody] OpenFinanceSyncRequest? request, CancellationToken cancellationToken)
    {
        var to = request?.To ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var from = request?.From ?? to.AddDays(-30);

        try
        {
            var result = await _sync.SyncAsync(GetUserId(), from, to, cancellationToken);
            return Ok(ApiResponse<OpenFinanceSyncResponse>.Ok(result));
        }
        catch (OpenFinanceAuthException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (OpenFinanceException ex)
        {
            var status = ex.StatusCode is >= 400 and <= 599 ? ex.StatusCode : StatusCodes.Status502BadGateway;
            return StatusCode(status, new { code = ex.Code, message = ex.Message });
        }
    }

    /// <summary>Se o usuario ja conectou um banco via Banco MCP.</summary>
    [HttpGet("connection")]
    public async Task<IActionResult> GetStatus()
    {
        var connected = await _auth.IsConnectedAsync(GetUserId());
        return Ok(ApiResponse<OpenFinanceStatusResponse>.Ok(new OpenFinanceStatusResponse(connected)));
    }

    /// <summary>Gera a URL de autorizacao. O app abre essa URL no navegador do usuario.</summary>
    [HttpPost("connection/authorize")]
    public IActionResult Authorize()
    {
        var url = _auth.CreateAuthorizationUrl(GetUserId());
        return Ok(ApiResponse<OpenFinanceAuthorizationResponse>.Ok(new OpenFinanceAuthorizationResponse(url)));
    }

    /// <summary>
    /// Retorno do navegador apos o consentimento. Nao usa JWT: o usuario e identificado pelo state,
    /// que e de uso unico e expira.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("oauth/callback")]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error)
    {
        if (!string.IsNullOrEmpty(error))
            return Content(ErrorPage, HtmlContentType);

        try
        {
            await _auth.CompleteAuthorizationAsync(code ?? string.Empty, state ?? string.Empty);
            return Content(SuccessPage, HtmlContentType);
        }
        catch (OpenFinanceAuthException)
        {
            return Content(ErrorPage, HtmlContentType);
        }
    }

    /// <summary>Revoga o consentimento no Banco MCP e apaga os tokens locais.</summary>
    [HttpDelete("connection")]
    public async Task<IActionResult> Disconnect()
    {
        await _auth.DisconnectAsync(GetUserId());
        return NoContent();
    }
}
