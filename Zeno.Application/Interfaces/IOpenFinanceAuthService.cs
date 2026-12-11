namespace Zeno.Application.Interfaces;

/// <summary>Autorizacao OAuth (PKCE) do usuario do Zeno no Banco MCP e gestao dos seus tokens.</summary>
public interface IOpenFinanceAuthService
{
    /// <summary>Gera a URL de autorizacao do usuario. O estado fica guardado por alguns minutos, uso unico.</summary>
    string CreateAuthorizationUrl(Guid userId);

    /// <summary>Conclui o callback: troca o codigo por tokens e os guarda para o usuario do estado.</summary>
    Task CompleteAuthorizationAsync(string code, string state, CancellationToken cancellationToken = default);

    /// <summary>Token de acesso valido do usuario (renovado se preciso), ou null se ele precisa conectar de novo.</summary>
    Task<string?> GetAccessTokenAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<bool> IsConnectedAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Revoga o consentimento do usuario (melhor esforco) e apaga os tokens locais.</summary>
    Task DisconnectAsync(Guid userId, CancellationToken cancellationToken = default);
}
