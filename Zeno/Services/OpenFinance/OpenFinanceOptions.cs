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

    /// <summary>
    /// IDs de usuário (GUID) separados por vírgula que têm acesso mesmo com RequirePaidPlan = true.
    /// Uso: testes internos antes da cobrança. Vazio = ninguém.
    /// </summary>
    public string AllowedUserIds { get; set; } = string.Empty;

    /// <summary>
    /// Página https deste backend que repassa o retorno para o app (ex.: https://api.zeno.app/openfinance/retorno).
    /// O provedor exige https, exceto em localhost.
    /// </summary>
    public string? RedirectUri { get; set; }

    public BancoMcpOptions BancoMcp { get; set; } = new();
}

public sealed class BancoMcpOptions
{
    /// <summary>Workspace API key (sk_live_...). Fica só no servidor (user-secrets / variável de ambiente).</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>install_id (mi_...), obtido em GET https://app.mcp.ai/api/mcps.</summary>
    public string InstallId { get; set; } = string.Empty;

    /// <summary>Mesmo secret cadastrado no PUT /api/installs/{mi}/webhook. Sem ele, todo webhook é rejeitado.</summary>
    public string? WebhookSecret { get; set; }

    public string BaseUrl { get; set; } = "https://api.mcp.ai/api";

    /// <summary>Intervalo mínimo entre requisições ao Banco MCP. O limite publicado é de 2 req/s por workspace.</summary>
    public int MinRequestIntervalMs { get; set; } = 600;
}
