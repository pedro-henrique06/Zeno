namespace Zeno.Services.OpenFinance;

public sealed class OpenFinanceOptions
{
    public const string SectionName = "OpenFinance";

    /// <summary>"mock" (desenvolvimento, sem custo) ou "banco-mcp". O mock só é aceito em Development.</summary>
    public string Provider { get; set; } = "mock";

    /// <summary>
    /// Conexão bancária só para plano pago. Mantenha true em produção até existir cobrança no backend:
    /// sem cobrança, ninguém deve conseguir conectar bancos.
    /// </summary>
    public bool RequirePaidPlan { get; set; } = true;

    /// <summary>Segredo que compõe a URL do webhook: POST /webhooks/openfinance/{WebhookPathSecret}.</summary>
    public string? WebhookPathSecret { get; set; }

    public BancoMcpOptions BancoMcp { get; set; } = new();
}

public sealed class BancoMcpOptions
{
    /// <summary>Chave de API. Fica só no servidor (user-secrets / variável de ambiente), nunca no app.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>TODO(confirmar): URL base da API REST. A documentação pública não informa.</summary>
    public string BaseUrl { get; set; } = "https://api.mcp.ai/banco";
}
