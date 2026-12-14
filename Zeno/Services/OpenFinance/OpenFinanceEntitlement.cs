using Microsoft.Extensions.Options;
using Zeno.Application.Interfaces;
using Zeno.Application.OpenFinance;
using Zeno.Domain.Interfaces;

namespace Zeno.Services.OpenFinance;

public sealed class OpenFinanceEntitlement : IOpenFinanceEntitlement
{
    private readonly IOptions<OpenFinanceOptions> _options;
    private readonly IUserRepository _users;

    public OpenFinanceEntitlement(IOptions<OpenFinanceOptions> options, IUserRepository users)
    {
        _options = options;
        _users = users;
    }

    // TODO: consultar a assinatura real do usuário quando o backend tiver cobrança.
    // Enquanto isso, RequirePaidPlan = true fecha o acesso, exceto para os e-mails de AllowedEmails.
    public async Task<bool> HasAccessAsync(Guid userId, CancellationToken ct = default)
    {
        var options = _options.Value;
        if (!options.RequirePaidPlan)
            return true;

        var user = await _users.GetByIdAsync(userId);
        return user is not null && OpenFinanceAllowlist.ContainsEmail(options.AllowedEmails, user.Email);
    }
}
