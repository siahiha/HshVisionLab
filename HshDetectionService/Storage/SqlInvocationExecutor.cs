using System.Data;
using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

namespace HshDetectionService;

internal sealed class SqlInvocationExecutor : ISqlInvocationExecutor
{
    public async Task<InvocationExecutionResult> ExecuteSqlAsync(
        InvocationDefinition definition,
        DetectionEventEnvelope envelope,
        Func<InvocationDefinition, DetectionEventEnvelope, Dictionary<string, object?>> resolveParameters,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(definition.Sql.ConnectionString))
            return new(false, null, null, "SQL connection string is empty.", null);
        if (string.IsNullOrWhiteSpace(definition.Sql.CommandText))
            return new(false, null, null, "SQL command text is empty.", null);
        await using DbConnection connection = definition.Sql.Provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)
            ? new SqlConnection(definition.Sql.ConnectionString)
            : new SqliteConnection(definition.Sql.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = definition.Sql.CommandText;
        command.CommandType = definition.Sql.CommandType.Equals("StoredProcedure", StringComparison.OrdinalIgnoreCase) ? CommandType.StoredProcedure : CommandType.Text;
        Dictionary<string, object?> values = resolveParameters(definition, envelope);
        foreach ((string key, object? value) in values)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = key.StartsWith('@') ? key : "@" + key;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        int affected = await command.ExecuteNonQueryAsync(cancellationToken);
        return new(true, null, $"Rows affected: {affected}", null, JsonSerializer.Serialize(values, ServiceJson.Options));
    }
}
