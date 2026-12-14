namespace Zeno.Application.OpenFinance;

/// <summary>Lista de usuários liberados para Open Finance (configuração: GUIDs separados por vírgula).</summary>
public static class OpenFinanceAllowlist
{
    public static bool Contains(string? commaSeparatedIds, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(commaSeparatedIds))
            return false;

        return commaSeparatedIds
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(id => Guid.TryParse(id, out var parsed) && parsed == userId);
    }
}
