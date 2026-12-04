using System.Data.Common;

namespace Poultry.Application.Database;

public interface IDatabaseConnectionFactory
{
    ValueTask<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken = default);
}
