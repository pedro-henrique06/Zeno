using Microsoft.Extensions.Options;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;

namespace Zeno.Services.OpenFinance;

public sealed class OpenFinanceEntitlement : IOpenFinanceEntitlement
{
    private readonly IOptions<OpenFinanceOptions> _options;

    public OpenFinanceEntitlement(IOptions<OpenFinanceOptions> options)
    {
        _options = options;
    }

    // TODO: consultar a assinatura real do usuário quando o backend tiver cobrança.
    // Enquanto isso, RequirePaidPlan = true fecha o acesso, exceto para os usuários de AllowedUserIds.
    public Task<bool> HasAccessAsync(Guid userId, CancellationToken ct = default)
    {
        var options = _options.Value;
        if (!options.RequirePaidPlan)
            return Task.FromResult(true);

        return Task.FromResult(OpenFinanceAllowlist.Contains(options.AllowedUserIds, userId));
    }
}
