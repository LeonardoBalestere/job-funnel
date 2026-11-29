using System.Data;
using System.Data.Common;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// Binds a SQL Server session to one tenant. The row-level security policy created by the
/// migrations filters every read and blocks every write by this value, so a query that forgets
/// the tenant still sees only its own rows, and a session without a tenant sees none.
/// </summary>
/// <remarks>
/// The key is read-only for the rest of the session, so nothing that runs on the connection
/// afterwards can switch tenants. A pooled connection is reset, clearing the key, before it is
/// handed out again.
/// </remarks>
internal static class TenantSession
{
    public const string Key = "TenantId";

    public static void Bind(DbConnection connection, TenantId tenant)
    {
        using var command = CreateCommand(connection, tenant);
        command.ExecuteNonQuery();
    }

    public static async Task BindAsync(DbConnection connection, TenantId tenant, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, tenant);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DbCommand CreateCommand(DbConnection connection, TenantId tenant)
    {
        var command = connection.CreateCommand();
        command.CommandText = "EXEC sys.sp_set_session_context @key = @key, @value = @value, @read_only = 1;";

        var key = command.CreateParameter();
        key.ParameterName = "@key";
        key.DbType = DbType.String;
        key.Value = Key;
        command.Parameters.Add(key);

        var value = command.CreateParameter();
        value.ParameterName = "@value";
        value.DbType = DbType.Guid;
        value.Value = tenant.Value;
        command.Parameters.Add(value);

        return command;
    }
}
