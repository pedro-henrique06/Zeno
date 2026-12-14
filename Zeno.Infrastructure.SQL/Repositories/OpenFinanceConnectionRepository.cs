using MongoDB.Driver;
using Zeno.Domain.Interfaces;
using Zeno.Domain.OpenFinance;
using Zeno.Infrastructure.SQL.Context;

namespace Zeno.Infrastructure.SQL.Repositories;

public class OpenFinanceConnectionRepository : IOpenFinanceConnectionRepository
{
    private readonly ZenoMongoContext _context;

    public OpenFinanceConnectionRepository(ZenoMongoContext context)
    {
        _context = context;
    }

    public async Task<OpenFinanceConnection?> GetByUserAsync(Guid userId)
    {
        return await _context.OpenFinanceConnections.Find(x => x.UserId == userId).FirstOrDefaultAsync();
    }

    public async Task UpsertAsync(OpenFinanceConnection connection)
    {
        var filter = Builders<OpenFinanceConnection>.Filter.Eq(x => x.UserId, connection.UserId);
        await _context.OpenFinanceConnections.ReplaceOneAsync(filter, connection, new ReplaceOptions { IsUpsert = true });
    }

    public async Task DeleteByUserAsync(Guid userId)
    {
        await _context.OpenFinanceConnections.DeleteOneAsync(x => x.UserId == userId);
    }
}
