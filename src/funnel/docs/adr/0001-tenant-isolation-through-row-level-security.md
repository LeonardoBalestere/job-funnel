---
status: accepted
---

# Tenant isolation through SQL Server row-level security

ADR 0008 requires tenant filtering to be applied globally in data access, not per query. Funnel writes with EF Core and reads with Dapper (ADR 0006), so a filter that lives in one of them leaves the other open. The filter lives in the database instead: every connection is bound to one tenant through `SESSION_CONTEXT`, set read-only as soon as it opens, and a row-level security policy filters every table by it and blocks writes for any other tenant.

## Considered options

- **EF Core global query filters.** Rejected: they do not apply to Dapper, which serves every read, nor to any raw SQL.
- **A tenant parameter in every query, checked by review.** Rejected: one forgotten `WHERE` exposes the owner's notes, which is the failure ADR 0008 names.

## Consequences

- All access goes through `FunnelDbContext`'s connection, which an interceptor binds to the scope's tenant: a `TenantScope` bound once, by `TenantResolution` for an HTTP request and by the consumer for an event, and that fails when read before it is bound. Dapper uses that connection; nothing opens one of its own.
- A session bound to no tenant reads and writes nothing, so a missing binding fails closed.
- Every table carries a `TenantId` column and is added to the policy by the migration that creates it. A service test fails for a table that is not.
- The predicate costs one comparison per row, against the leading column of each table's tenant indexes.
- Operating on the data by hand, as a restore check does, needs `sp_set_session_context` first, or the tables look empty.
