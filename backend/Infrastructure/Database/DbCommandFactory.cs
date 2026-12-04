using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace Poultry.Infrastructure.Database;

public static class DbCommandFactory
{
    public static DbCommand Create(
        string commandText,
        DbConnection connection,
        DbTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = commandText;
        command.Transaction = transaction;
        return command;
    }

    public static DbParameter AddWithValue(this DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
        return parameter;
    }

    public static void AddJson(this DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value is null || value is DBNull
            ? DBNull.Value
            : System.Text.Json.JsonSerializer.Serialize(value);
        command.Parameters.Add(parameter);
    }

    public static void AddTimestamp(this DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.DateTime;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    public static bool IsUniqueViolation(DbException exception) =>
        exception is SqlException { Number: 2601 or 2627 };

    public static bool IsForeignKeyViolation(DbException exception) =>
        exception is SqlException { Number: 547 };
}
