using System.Data;
using System.Data.Common;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// Binds a SQL Server session to the outbox publisher, which acts for no tenant: row-level
/// security then shows it every tenant's outbox, and nothing of any other table
/// (<see cref="TenantIsolation.AddOutbox"/>). Read-only for the rest of the session, as a
/// tenant's binding is.
/// </summary>
internal static class OutboxPublisherSession
{
    public const string Key = "OutboxPublisher";

    public static async Task BindAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "EXEC sys.sp_set_session_context @key = @key, @value = @value, @read_only = 1;";
        var key = command.CreateParameter();
        key.ParameterName = "@key";
        key.DbType = DbType.String;
        key.Value = Key;
        command.Parameters.Add(key);
        var value = command.CreateParameter();
        value.ParameterName = "@value";
        value.DbType = DbType.Boolean;
        value.Value = true;
        command.Parameters.Add(value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
