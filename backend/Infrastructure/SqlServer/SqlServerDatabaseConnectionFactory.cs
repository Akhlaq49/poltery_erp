using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace Poultry.Infrastructure.SqlServer;

public sealed class SqlServerDatabaseConnectionFactory(string connectionString) : Poultry.Application.Database.IDatabaseConnectionFactory
{
    public async ValueTask<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
