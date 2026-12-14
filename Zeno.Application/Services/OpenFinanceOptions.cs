namespace Zeno.Application.Services;

/// <summary>
/// Configuracao do Banco MCP (MCP.AI). Nao ha secret: o Zeno se registra como cliente publico com PKCE,
/// e cada usuario autoriza o proprio acesso. Os tokens resultantes ficam guardados por usuario, criptografados.
/// </summary>
public class OpenFinanceOptions
{
    public const string SectionName = "OpenFinance";

    /// <summary>Base da API REST do Banco MCP.</summary>
    public string BaseUrl { get; set; } = "https://api.mcp.ai/api/openfinance";

    /// <summary>client_id publico do Zeno, obtido no registro OAuth na MCP.AI.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>URL de callback do backend. Precisa ser exatamente a registrada na MCP.AI.</summary>
    public string RedirectUri { get; set; } = string.Empty;

    public string AuthorizationEndpoint { get; set; } = "https://api.mcp.ai/oauth/authorize";

    public string TokenEndpoint { get; set; } = "https://api.mcp.ai/oauth/token";

    public string RevocationEndpoint { get; set; } = "https://api.mcp.ai/oauth/revoke";

    public string Scope { get; set; } = "mcp:read mcp:execute integrations:read";

    /// <summary>Intervalo minimo entre chamadas ao Banco MCP (o limite publicado e de 2 requisicoes por segundo).</summary>
    public int MinRequestIntervalMs { get; set; } = 600;
}
