namespace Zeno.Application.OpenFinance;

/// <summary>Lista de e-mails liberados para Open Finance (configuração: e-mails separados por vírgula).</summary>
public static class OpenFinanceAllowlist
{
    public static bool ContainsEmail(string? commaSeparatedEmails, string? email)
    {
        if (string.IsNullOrWhiteSpace(commaSeparatedEmails) || string.IsNullOrWhiteSpace(email))
            return false;

        return commaSeparatedEmails
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(allowed => string.Equals(allowed, email.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
