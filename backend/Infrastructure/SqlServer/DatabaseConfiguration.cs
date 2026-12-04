using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Poultry.Infrastructure.SqlServer;

/// <summary>
/// SQL Server connection string: ConnectionStrings:Poultry (appsettings or ConnectionStrings__Poultry), or
/// SQLSERVER_CONNECTION from the environment / nearest .env.
/// </summary>
public static class DatabaseConfiguration
{
    public static string GetConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Poultry");
        if (string.IsNullOrWhiteSpace(connectionString))
            connectionString = configuration["SQLSERVER_CONNECTION"];
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Configure ConnectionStrings:Poultry or SQLSERVER_CONNECTION before starting the API.");

        var builder = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrEmpty(builder.ApplicationName) || builder.ApplicationName == "Core Microsoft SqlClient Data Provider")
            builder.ApplicationName = "Poultry ERP";
        return builder.ConnectionString;
    }
}
