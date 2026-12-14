using Microsoft.Extensions.Options;
using Zeno.Application.Interfaces;

namespace Zeno.Services.OpenFinance;

public sealed class OpenFinanceEntitlement : IOpenFinanceEntitlement
{
    private readonly IOptions<OpenFinanceOptions> _options;

    public OpenFinanceEntitlement(IOptions<OpenFinanceOptions> options)
    {
        _options = options;
    }

    // TODO: consultar a assinatura real do usuário quando o backend tiver cobrança.
    // Enquanto isso, RequirePaidPlan = true fecha o acesso para todos.
    public Task<bool> HasAccessAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult(!_options.Value.RequirePaidPlan);
}
