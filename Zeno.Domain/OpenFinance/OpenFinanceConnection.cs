namespace Zeno.Domain.OpenFinance;

/// <summary>
/// Vinculo de um usuario do Zeno com o Banco MCP. Os tokens sao criptografados na persistencia
/// e nunca sao devolvidos pela API.
/// </summary>
public class OpenFinanceConnection
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string AccessToken { get; set; } = string.Empty;

    public string RefreshToken { get; set; } = string.Empty;

    public DateTime AccessTokenExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
