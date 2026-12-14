using Zeno.Domain.OpenFinance;

namespace Zeno.Domain.Interfaces;

public interface IOpenFinanceConnectionRepository
{
    Task<OpenFinanceConnection?> GetByUserAsync(Guid userId);
    Task UpsertAsync(OpenFinanceConnection connection);
    Task DeleteByUserAsync(Guid userId);
}
