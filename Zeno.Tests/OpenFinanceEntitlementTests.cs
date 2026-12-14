using Zeno.Application.OpenFinance;

namespace Zeno.Tests;

public class OpenFinanceEntitlementTests
{
    [Fact]
    public void EmptyAllowlist_ContainsNobody()
    {
        Assert.False(OpenFinanceAllowlist.ContainsEmail(string.Empty, "pessoa@exemplo.com"));
        Assert.False(OpenFinanceAllowlist.ContainsEmail(null, "pessoa@exemplo.com"));
    }

    [Fact]
    public void Allowlist_ContainsOnlyListedEmails_IgnoringCaseAndSpaces()
    {
        var list = " outra@exemplo.com , Pessoa@Exemplo.com ";

        Assert.True(OpenFinanceAllowlist.ContainsEmail(list, "pessoa@exemplo.com"));
        Assert.True(OpenFinanceAllowlist.ContainsEmail(list, "OUTRA@exemplo.com"));
        Assert.False(OpenFinanceAllowlist.ContainsEmail(list, "terceiro@exemplo.com"));
    }

    [Fact]
    public void MissingEmail_IsNotAllowed()
    {
        Assert.False(OpenFinanceAllowlist.ContainsEmail("pessoa@exemplo.com", null));
        Assert.False(OpenFinanceAllowlist.ContainsEmail("pessoa@exemplo.com", "  "));
    }
}
