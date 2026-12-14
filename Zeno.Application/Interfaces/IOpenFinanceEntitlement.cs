namespace Zeno.Application.Interfaces;

/// <summary>Decide se o usuário pode conectar bancos (hoje: plano pago).</summary>
public interface IOpenFinanceEntitlement
{
    Task<bool> HasAccessAsync(Guid userId, CancellationToken ct = default);
}
