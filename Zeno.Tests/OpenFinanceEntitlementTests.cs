using Zeno.Application.OpenFinance;

namespace Zeno.Tests;

public class OpenFinanceEntitlementTests
{
    private static readonly Guid Allowed = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    [Fact]
    public void EmptyAllowlist_ContainsNobody()
    {
        Assert.False(OpenFinanceAllowlist.Contains(string.Empty, Other));
        Assert.False(OpenFinanceAllowlist.Contains(null, Other));
    }

    [Fact]
    public void Allowlist_ContainsOnlyListedUsers()
    {
        var list = $" {Guid.NewGuid()} , {Allowed} ";

        Assert.True(OpenFinanceAllowlist.Contains(list, Allowed));
        Assert.False(OpenFinanceAllowlist.Contains(list, Other));
    }

    [Fact]
    public void InvalidIdsInAllowlist_AreIgnored()
    {
        var list = $"nao-e-guid,{Allowed}";

        Assert.True(OpenFinanceAllowlist.Contains(list, Allowed));
        Assert.False(OpenFinanceAllowlist.Contains(list, Other));
    }
}
