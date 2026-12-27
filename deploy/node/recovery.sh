#!/bin/bash
# Reports what the recovery drill and the memory measurement need from the node. Runs on the node
# as root, through Systems Manager Run Command, sent by deploy/recovery/recovery.sh. It reads only.
# See deploy/recovery.md.
#
# Inputs, from the environment:
#   ACTION          measure: the memory the node, its pods and its own processes use
#                   state: the cluster's nodes and pods, and a fingerprint of the cluster's node
#                   and volumes and of DATABASE's data
#   SAMPLE_SECONDS  measure: how long to sample for, every five seconds; one sample unless set
#   DATABASE        state: the database to fingerprint, such as Funnel
#   TENANTS         state: the ids of the tenants whose rows the fingerprint covers, separated by
#                   commas. Row-level security hides every row from a session bound to no tenant,
#                   so the rows are read one tenant at a time; a row of a tenant left out fails it
set -Eeuo pipefail
# Command substitutions fail on the first error too, as the rest of the script does.
shopt -s inherit_errexit

: "${ACTION:?}"

NAMESPACE=job-funnel
SQL_SERVER=sql-server
POD="$SQL_SERVER-0"
SAMPLE_INTERVAL_SECONDS=5

export PATH="$PATH:/usr/local/bin"
export KUBECONFIG=${KUBECONFIG:-/etc/rancher/k3s/k3s.yaml}

log() { echo "$(date -u +%FT%TZ) $*"; }
trap 'trap - ERR; log "ERROR: the $ACTION failed"' ERR

# sqlcmd inside SQL Server's pod, as sa, with the password from the pod's own environment, so it
# never appears on a command line. Standard input is passed through.
sqlcmd_in_pod() {
  # shellcheck disable=SC2016 # expanded in the pod
  kubectl exec -i --namespace "$NAMESPACE" "$POD" --container "$SQL_SERVER" -- /bin/bash -c \
    'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" exec /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b "$@"' sqlcmd "$@"
}

# The node's memory in MiB, as "total used": used is total less what the kernel says is available,
# so the page cache, which it gives back under pressure, does not count.
node_memory() { free -m | awk '$1 == "Mem:" { print $2, $2 - $7 }'; }

# Each pod's working set in MiB, as "namespace/name MiB" lines, from the cluster's metrics server.
# It has nothing for a pod in its first seconds, and nothing at all right after the node starts.
pod_memory() {
  kubectl top pods --all-namespaces --no-headers 2>/dev/null |
    awk '{ sub(/Mi$/, "", $4); print $1 "/" $2, $4 }' || true
}

measure() {
  local seconds=${SAMPLE_SECONDS:-0} samples=0 deadline total used pod mib sum
  local used_low="" used_high=0 pods_low="" pods_high=0
  local -A pod_low=() pod_high=()

  deadline=$(($(date +%s) + seconds))
  while :; do
    read -r total used < <(node_memory)
    if [[ -z "$used_low" || "$used" -lt "$used_low" ]]; then used_low=$used; fi
    if [[ "$used" -gt "$used_high" ]]; then used_high=$used; fi

    sum=0
    while read -r pod mib; do
      [[ "$mib" =~ ^[0-9]+$ ]] || continue
      sum=$((sum + mib))
      if [[ -z "${pod_low[$pod]:-}" || "$mib" -lt "${pod_low[$pod]}" ]]; then pod_low[$pod]=$mib; fi
      if [[ "$mib" -gt "${pod_high[$pod]:-0}" ]]; then pod_high[$pod]=$mib; fi
    done < <(pod_memory)
    if [[ "$sum" -gt 0 ]]; then
      if [[ -z "$pods_low" || "$sum" -lt "$pods_low" ]]; then pods_low=$sum; fi
      if [[ "$sum" -gt "$pods_high" ]]; then pods_high=$sum; fi
    fi

    samples=$((samples + 1))
    [[ "$(date +%s)" -lt "$deadline" ]] || break
    sleep "$SAMPLE_INTERVAL_SECONDS"
  done

  echo "Memory in MiB, lowest and highest of $samples samples over $seconds seconds"
  echo
  printf '%-58s %7s %7s\n' "" lowest highest
  printf '%-58s %7s %7s\n' "node, of $total: used" "$used_low" "$used_high"
  printf '%-58s %7s %7s\n' "node: left" "$((total - used_high))" "$((total - used_low))"
  printf '%-58s %7s %7s\n' "all pods" "${pods_low:--}" "${pods_high:--}"
  for pod in $(printf '%s\n' "${!pod_low[@]}" | sort); do
    printf '%-58s %7s %7s\n' "  $pod" "${pod_low[$pod]}" "${pod_high[$pod]:-0}"
  done

  echo
  echo "What each pod asks for and is limited to, per container:"
  kubectl get pods --all-namespaces --output custom-columns='NAMESPACE:.metadata.namespace,NAME:.metadata.name,REQUESTS:.spec.containers[*].resources.requests.memory,LIMITS:.spec.containers[*].resources.limits.memory'

  echo
  echo "The largest processes on the node, resident, now (pods' processes included):"
  ps -eo rss=,comm= | awk '{ mib[$2] += $1 / 1024 } END { for (name in mib) printf "%7d %s\n", mib[name], name }' |
    sort -rn | awk 'NR <= 12'
}

# Prints one line per table and tenant: its rows and a hash of them, every column of every row.
# Two fingerprints are equal exactly when the data is. Each table's total row count, which
# row-level security does not filter, must be the sum of the tenants' rows, so a row of a tenant
# that was not listed cannot go unnoticed.
fingerprint() {
  local tenant
  for tenant in ${TENANTS//,/ }; do
    [[ "$tenant" =~ ^[0-9a-fA-F-]{36}$ ]] || { log "ERROR: '$tenant' is not a tenant id"; return 1; }
  done
  [[ "$DATABASE" =~ ^[A-Za-z0-9_]+$ ]] || { log "ERROR: '$DATABASE' is not a plain database name"; return 1; }

  sqlcmd_in_pod -v Database="$DATABASE" Tenants="$TENANTS" -i /dev/stdin <<'SQL'
SET NOCOUNT ON;
USE [$(Database)];

-- label is for messages: sqlcmd drops a message's leading [name] as if it were the driver's prefix.
DECLARE @tables TABLE (id int IDENTITY PRIMARY KEY, name nvarchar(300), label nvarchar(300), tenanted bit);
INSERT INTO @tables (name, label, tenanted)
SELECT QUOTENAME(s.name) + N'.' + QUOTENAME(t.name), s.name + N'.' + t.name,
       CASE WHEN EXISTS (SELECT 1 FROM sys.security_predicates p
                         WHERE p.target_object_id = t.object_id AND p.predicate_type = 0) THEN 1 ELSE 0 END
FROM sys.tables t
JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE t.is_ms_shipped = 0
ORDER BY 1;

DECLARE @tenants TABLE (tenantId uniqueidentifier PRIMARY KEY);
INSERT INTO @tenants SELECT DISTINCT CAST(value AS uniqueidentifier) FROM STRING_SPLIT(N'$(Tenants)', N',') WHERE value <> N'';

DECLARE @id int = 0, @name nvarchar(300), @label nvarchar(300), @tenanted bit, @sql nvarchar(max),
        @total bigint, @rows bigint, @seen bigint, @hash varchar(64), @tenant uniqueidentifier;

WHILE 1 = 1
BEGIN
    SELECT TOP (1) @id = id, @name = name, @label = label, @tenanted = tenanted
    FROM @tables WHERE id > @id ORDER BY id;
    IF @@ROWCOUNT = 0 BREAK;

    SELECT @total = SUM(row_count) FROM sys.dm_db_partition_stats
    WHERE object_id = OBJECT_ID(@name) AND index_id IN (0, 1);

    -- Each row as JSON, so every column type hashes, json included.
    SET @sql = N'SELECT @n = COUNT_BIG(*), @h = CONVERT(varchar(64), HASHBYTES(''SHA2_256'',
        STRING_AGG(d.r, NCHAR(10)) WITHIN GROUP (ORDER BY d.r)), 2)
        FROM (SELECT CAST((SELECT x.* FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES) AS nvarchar(max)) AS r
              FROM ' + @name + N' AS x) AS d;';

    IF @tenanted = 1
    BEGIN
        SELECT @seen = 0, @tenant = NULL;
        WHILE 1 = 1
        BEGIN
            SELECT TOP (1) @tenant = tenantId FROM @tenants
            WHERE @tenant IS NULL OR tenantId > @tenant ORDER BY tenantId;
            IF @@ROWCOUNT = 0 BREAK;
            EXEC sys.sp_set_session_context @key = N'TenantId', @value = @tenant;
            EXEC sp_executesql @sql, N'@n bigint OUTPUT, @h varchar(64) OUTPUT', @n = @rows OUTPUT, @h = @hash OUTPUT;
            PRINT CONCAT(N'fingerprint: ', @label, N' tenant ', LOWER(CAST(@tenant AS nvarchar(36))), N' rows ', @rows,
                         N' sha256 ', ISNULL(@hash, N'-'));
            SET @seen += @rows;
        END;
        IF @seen <> @total
        BEGIN
            DECLARE @message nvarchar(400) = CONCAT(@label, N' has ', @total, N' rows, ', @seen,
                N' of them of the tenants listed: a tenant is missing from the fingerprint.');
            THROW 50000, @message, 1;
        END;
    END
    ELSE
    BEGIN
        EXEC sp_executesql @sql, N'@n bigint OUTPUT, @h varchar(64) OUTPUT', @n = @rows OUTPUT, @h = @hash OUTPUT;
        PRINT CONCAT(N'fingerprint: ', @label, N' rows ', @rows, N' sha256 ', ISNULL(@hash, N'-'));
    END;
END;
SQL
}

state() {
  : "${DATABASE:?}" "${TENANTS:?}"
  echo "The node's instance has been up since $(uptime --since)"
  kubectl get nodes
  kubectl get pods --all-namespaces
  kubectl get persistentvolumeclaims --all-namespaces
  # The cluster's own identity: a node or a volume that was created anew has a new uid.
  kubectl get nodes,persistentvolumes --output \
    jsonpath='{range .items[*]}fingerprint: cluster {.kind} {.metadata.name} uid {.metadata.uid}{"\n"}{end}'
  fingerprint
}

case "$ACTION" in
  measure) measure ;;
  state) state ;;
  *)
    log "ERROR: unknown action $ACTION"
    exit 1
    ;;
esac
