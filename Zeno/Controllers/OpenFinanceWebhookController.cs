using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;

namespace Zeno.Controllers;

/// <summary>
/// Webhook do Banco MCP. Sem JWT do usuário: a autenticidade vem da assinatura HMAC (X-MCP-Signature),
/// verificada pelo provedor sobre o corpo cru. Não há reentrega: o job de reconciliação cobre eventos perdidos.
/// </summary>
[ApiController]
[Route("webhooks/openfinance")]
[AllowAnonymous]
public class OpenFinanceWebhookController : ControllerBase
{
    private readonly IOpenFinanceProvider _provider;
    private readonly ILogger<OpenFinanceWebhookController> _logger;

    public OpenFinanceWebhookController(IOpenFinanceProvider provider, ILogger<OpenFinanceWebhookController> logger)
    {
        _provider = provider;
        _logger = logger;
    }

    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in Request.Headers)
            headers[header.Key] = header.Value.ToString();

        var evt = _provider.ParseWebhook(headers, raw);
        if (evt is null)
            return Unauthorized();

        switch (evt)
        {
            case ConnectionCreatedEvent created:
                // O dono da conexão já vem no custom_label, então não há mapeamento local para gravar.
                _logger.LogInformation("Open Finance: conexão {ConnectionId} criada.", created.ConnectionId);
                break;

            case ConnectionUpdatedEvent updated:
                // TODO: marcar a conexão para sincronizar (ou push silencioso). Exige persistência.
                _logger.LogInformation("Open Finance: movimentação nova na conexão {ConnectionId}.", updated.ConnectionId);
                break;

            case ConnectionErrorEvent error:
                // TODO: avisar o usuário para reconectar. A conexão continua cobrada até ser desconectada (reconciliação).
                _logger.LogWarning("Open Finance: erro ou consentimento vencido na conexão {ConnectionId}.", error.ConnectionId);
                break;
        }

        return Ok();
    }
}
