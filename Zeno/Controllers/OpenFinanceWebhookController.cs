using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Zeno.Application.Interfaces;
using Zeno.Services.OpenFinance;

namespace Zeno.Controllers;

/// <summary>
/// Webhook do provedor (aviso de "há movimentação nova"). Não usa JWT do usuário:
/// a proteção é o segredo no caminho da URL.
/// </summary>
[ApiController]
[Route("webhooks/openfinance")]
[AllowAnonymous]
public class OpenFinanceWebhookController : ControllerBase
{
    private readonly IOpenFinanceProvider _provider;
    private readonly IOptions<OpenFinanceOptions> _options;
    private readonly ILogger<OpenFinanceWebhookController> _logger;

    public OpenFinanceWebhookController(
        IOpenFinanceProvider provider,
        IOptions<OpenFinanceOptions> options,
        ILogger<OpenFinanceWebhookController> logger)
    {
        _provider = provider;
        _options = options;
        _logger = logger;
    }

    [HttpPost("{secret}")]
    public async Task<IActionResult> Receive(string secret, CancellationToken ct)
    {
        if (!SecretMatches(secret))
            return NotFound();

        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        var headers = Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString());

        var connectionId = _provider.ParseWebhook(headers, raw);
        if (connectionId is null)
            return BadRequest();

        // TODO: marcar a conexão como "suja" para sincronizar depois, ou mandar um push silencioso ao app.
        // Isso exige persistência (tabela de conexões pendentes). Por enquanto só registra o aviso.
        _logger.LogInformation("Webhook do Open Finance recebido para a conexão {ConnectionId}.", connectionId);
        return Ok();
    }

    private bool SecretMatches(string secret)
    {
        var expected = _options.Value.WebhookPathSecret;
        if (string.IsNullOrEmpty(expected))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(expected));
    }
}
