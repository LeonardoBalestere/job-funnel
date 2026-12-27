using Microsoft.EntityFrameworkCore.Migrations;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// The row-level security policy that confines every session to the tenant
/// <see cref="TenantSession"/> bound it to. Every table carries a <c>TenantId</c> column, and a
/// migration that creates a table adds it to the policy with <see cref="AddTable"/>; a service
/// test fails for a table left out.
/// </summary>
/// <remarks>
/// The filter predicate hides other tenants' rows from every read, EF Core's and Dapper's alike.
/// The block predicates refuse to insert a row for another tenant or to move a row to one. A
/// session bound to no tenant sees and writes nothing.
/// </remarks>
internal static class TenantIsolation
{
    public const string PolicyName = "security.TenantIsolation";

    public static void Create(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE SCHEMA security;");
        migrationBuilder.Sql($"""
            CREATE FUNCTION security.TenantPredicate(@TenantId uniqueidentifier)
            RETURNS TABLE
            WITH SCHEMABINDING
            AS RETURN
                SELECT 1 AS Allowed
                WHERE @TenantId = CAST(SESSION_CONTEXT(N'{TenantSession.Key}') AS uniqueidentifier);
            """);
        migrationBuilder.Sql($"CREATE SECURITY POLICY {PolicyName} WITH (STATE = ON, SCHEMABINDING = ON);");
    }

    public static void AddTable(MigrationBuilder migrationBuilder, string table) =>
        migrationBuilder.Sql($"""
            ALTER SECURITY POLICY {PolicyName}
                ADD FILTER PREDICATE security.TenantPredicate(TenantId) ON {table},
                ADD BLOCK PREDICATE security.TenantPredicate(TenantId) ON {table} AFTER INSERT,
                ADD BLOCK PREDICATE security.TenantPredicate(TenantId) ON {table} AFTER UPDATE;
            """);

    /// <summary>
    /// The outbox's predicates: a session bound to a tenant sees and writes only that tenant's
    /// events, as with every table, and the outbox publisher's session
    /// (<see cref="OutboxPublisherSession"/>), bound to no tenant, reads and marks every tenant's.
    /// Only a tenant's session inserts.
    /// </summary>
    public static void AddOutbox(MigrationBuilder migrationBuilder, string table)
    {
        migrationBuilder.Sql($"""
            CREATE FUNCTION security.OutboxPredicate(@TenantId uniqueidentifier)
            RETURNS TABLE
            WITH SCHEMABINDING
            AS RETURN
                SELECT 1 AS Allowed
                WHERE @TenantId = CAST(SESSION_CONTEXT(N'{TenantSession.Key}') AS uniqueidentifier)
                   OR CAST(SESSION_CONTEXT(N'{OutboxPublisherSession.Key}') AS bit) = 1;
            """);
        migrationBuilder.Sql($"""
            ALTER SECURITY POLICY {PolicyName}
                ADD FILTER PREDICATE security.OutboxPredicate(TenantId) ON {table},
                ADD BLOCK PREDICATE security.TenantPredicate(TenantId) ON {table} AFTER INSERT,
                ADD BLOCK PREDICATE security.OutboxPredicate(TenantId) ON {table} AFTER UPDATE;
            """);
    }

    public static void DropOutbox(MigrationBuilder migrationBuilder, string table)
    {
        DropTable(migrationBuilder, table);
        migrationBuilder.Sql("DROP FUNCTION security.OutboxPredicate;");
    }

    public static void DropTable(MigrationBuilder migrationBuilder, string table) =>
        migrationBuilder.Sql($"""
            ALTER SECURITY POLICY {PolicyName}
                DROP FILTER PREDICATE ON {table},
                DROP BLOCK PREDICATE ON {table} AFTER INSERT,
                DROP BLOCK PREDICATE ON {table} AFTER UPDATE;
            """);

    public static void Drop(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql($"DROP SECURITY POLICY {PolicyName};");
        migrationBuilder.Sql("DROP FUNCTION security.TenantPredicate;");
        migrationBuilder.Sql("DROP SCHEMA security;");
    }
}
