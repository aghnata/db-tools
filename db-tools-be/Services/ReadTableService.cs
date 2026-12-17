using System.Text;
using System.Text.RegularExpressions;
using db_tools_be.Exceptions;
using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.Data.SqlClient;

namespace db_tools_be.Services;

public sealed class ReadTableService : IReadTableService
{
    private readonly IDbConnectionFactory _connectionFactory;
    private readonly ILogger<ReadTableService> _logger;

    public ReadTableService(IDbConnectionFactory connectionFactory, ILogger<ReadTableService> logger)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Public entry point
    // ─────────────────────────────────────────────────────────────────────────

    public async Task<List<string>> GetSuggestionsAsync(string connectionKey, string search)
    {
        await using var conn = _connectionFactory.Create(connectionKey);
        await conn.OpenAsync();

        const string sql = """
            SELECT TOP 20
                '[' + s.name + '].[' + o.name + ']'
            FROM sys.objects o
            JOIN sys.schemas s ON o.schema_id = s.schema_id
            WHERE o.type IN ('U', 'V')
              AND (o.name LIKE @search OR s.name LIKE @search)
            ORDER BY s.name, o.name
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@search", $"%{search}%");

        var results = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            results.Add(reader.GetString(0));

        return results;
    }

    public async Task<ReadTableResult> ReadAsync(ReadTableRequest request)
    {
        var result = new ReadTableResult { TableName = request.TableName };

        await using var conn = _connectionFactory.Create(request.ConnectionKey);
        await conn.OpenAsync();

        var (schema, found) = await GetTableSchemaAsync(conn, request.TableName);
        if (!found)
            throw new NotFoundException($"Table '{request.TableName}' was not found in the selected database.");

        var parts    = request.TableName.Split('.', 2);
        var name     = parts.Length == 2 ? parts[1].Trim('[', ']') : request.TableName.Trim('[', ']');
        var fullName = $"{schema}.{name}";

        result.SchemaName = schema;
        result.TableName  = name;

        result.Columns        = await GetColumnsAsync(conn, fullName);
        result.Indexes        = await GetIndexesAsync(conn, fullName);
        result.ForeignKeys    = await GetForeignKeysAsync(conn, fullName);
        result.Constraints    = await GetConstraintsAsync(conn, fullName);
        result.Triggers       = await GetTriggersAsync(conn, fullName);
        result.Stats          = await GetTableStatsAsync(conn, fullName);
        result.RelatedObjects = await GetRelatedObjectsAsync(conn, fullName, schema, name);

        result.HasIdentityColumn   = result.Columns.Any(c => c.IsIdentity);
        result.HasComputedColumns  = result.Columns.Any(c => c.IsComputed);
        result.HasTriggers         = result.Triggers.Count > 0;
        result.HasCheckConstraints = result.Constraints.Any(c => c.Type == "CHECK");
        var (insertProcedures, updateProcedures) = await GetWriteProceduresAsync(conn, schema, name, null);
        result.InsertProcedures = insertProcedures;
        result.UpdateProcedures = updateProcedures;

        await using var serverCommand = new SqlCommand("SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ServerName'))", conn);
        var targetServer = (string?)await serverCommand.ExecuteScalarAsync()
            ?? throw new InvalidOperationException("Could not determine the selected database server name.");

        // Other connections may reference this table through a database-qualified name.
        foreach (var key in _connectionFactory.GetConnectionKeys())
        {
            if (string.Equals(key, request.ConnectionKey, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                await using var other = _connectionFactory.Create(key);
                await other.OpenAsync();
                if (string.Equals(other.DataSource, conn.DataSource, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(other.Database, conn.Database, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    var (otherInserts, otherUpdates) =
                        await GetWriteProceduresAsync(other, schema, name, conn.Database);
                    result.InsertProcedures.AddRange(otherInserts);
                    result.UpdateProcedures.AddRange(otherUpdates);
                }
                catch (SqlException ex)
                {
                    WarnConnectionSearch(result, key, "write procedures", ex);
                }

                try
                {
                    result.RelatedObjects.AddRange(await GetCrossDatabaseRelatedObjectsAsync(
                        other, key, targetServer, conn.Database, schema, name));
                }
                catch (SqlException ex)
                {
                    WarnConnectionSearch(result, key, "object dependencies", ex);
                }
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or ArgumentException)
            {
                WarnConnectionSearch(result, key, "table references", ex);
            }
        }

        result.GeneratedSummary = BuildSummary(result);

        return result;
    }

    private void WarnConnectionSearch(ReadTableResult result, string key, string search, Exception exception)
    {
        _logger.LogWarning(exception, "Unable to search connection {ConnectionKey} for {Search}", key, search);
        result.ConnectionWarnings.Add($"Could not search connection '{key}' for {search}.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Table existence / schema lookup
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<(string Schema, bool Found)> GetTableSchemaAsync(
        SqlConnection conn, string tableName)
    {
        var parts  = tableName.Split('.', 2);
        var schema = parts.Length == 2 ? parts[0].Trim('[', ']') : null;
        var name   = parts.Length == 2 ? parts[1].Trim('[', ']') : tableName.Trim('[', ']');

        const string sql = """
            SELECT TOP 1 s.name
            FROM sys.objects o
            JOIN sys.schemas s ON o.schema_id = s.schema_id
            WHERE o.name = @name
              AND (@schema IS NULL OR s.name = @schema)
              AND o.type IN ('U', 'V')
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@name",   name);
        cmd.Parameters.AddWithValue("@schema", (object?)schema ?? DBNull.Value);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
            return (reader.GetString(0), true);

        return (string.Empty, false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Columns
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<List<TableColumnInfo>> GetColumnsAsync(
        SqlConnection conn, string fullName)
    {
        const string sql = """
            SELECT
                c.column_id,
                c.name AS column_name,
                CASE
                    WHEN tp.name IN ('varchar','char','varbinary','binary')
                        THEN tp.name + '(' + CASE WHEN c.max_length = -1 THEN 'MAX' ELSE CAST(c.max_length AS varchar) END + ')'
                    WHEN tp.name IN ('nvarchar','nchar')
                        THEN tp.name + '(' + CASE WHEN c.max_length = -1 THEN 'MAX' ELSE CAST(c.max_length / 2 AS varchar) END + ')'
                    WHEN tp.name IN ('decimal','numeric')
                        THEN tp.name + '(' + CAST(c.precision AS varchar) + ',' + CAST(c.scale AS varchar) + ')'
                    WHEN tp.name IN ('datetime2','time','datetimeoffset')
                        THEN tp.name + '(' + CAST(c.scale AS varchar) + ')'
                    ELSE tp.name
                END AS data_type,
                c.is_nullable,
                dc.definition      AS default_value,
                c.is_identity,
                c.is_computed,
                CASE WHEN pk.column_id IS NOT NULL THEN 1 ELSE 0 END AS is_pk,
                fk.ref_schema,
                fk.ref_table,
                fk.ref_column
            FROM sys.columns c
            JOIN sys.types tp ON c.user_type_id = tp.user_type_id
            LEFT JOIN sys.default_constraints dc
                ON c.default_object_id = dc.object_id
            LEFT JOIN (
                SELECT ic.column_id
                FROM sys.indexes i
                JOIN sys.index_columns ic
                    ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                WHERE i.object_id = OBJECT_ID(@tableName) AND i.is_primary_key = 1
            ) pk ON c.column_id = pk.column_id
            LEFT JOIN (
                SELECT DISTINCT fkc.parent_column_id,
                    rs.name AS ref_schema,
                    rt.name AS ref_table,
                    rc.name AS ref_column
                FROM sys.foreign_keys fke
                JOIN sys.foreign_key_columns fkc ON fke.object_id = fkc.constraint_object_id
                JOIN sys.tables rt  ON fke.referenced_object_id  = rt.object_id
                JOIN sys.schemas rs ON rt.schema_id              = rs.schema_id
                JOIN sys.columns rc ON fkc.referenced_object_id  = rc.object_id
                    AND fkc.referenced_column_id = rc.column_id
                WHERE fke.parent_object_id = OBJECT_ID(@tableName)
            ) fk ON c.column_id = fk.parent_column_id
            WHERE c.object_id = OBJECT_ID(@tableName)
            ORDER BY c.column_id
            """;

        var columns = new List<TableColumnInfo>();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@tableName", fullName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns.Add(new TableColumnInfo
            {
                OrdinalPosition = reader.GetInt32(0),
                Name            = reader.GetString(1),
                DataType        = reader.GetString(2),
                IsNullable      = reader.GetBoolean(3),
                DefaultValue    = reader.IsDBNull(4) ? null : reader.GetString(4),
                IsIdentity      = reader.GetBoolean(5),
                IsComputed      = reader.GetBoolean(6),
                IsPrimaryKey    = reader.GetInt32(7) == 1,
                FkRefSchema     = reader.IsDBNull(8) ? null : reader.GetString(8),
                FkRefTable      = reader.IsDBNull(9) ? null : reader.GetString(9),
                FkRefColumn     = reader.IsDBNull(10) ? null : reader.GetString(10),
            });
        }

        return columns;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Indexes
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<List<TableIndexInfo>> GetIndexesAsync(
        SqlConnection conn, string fullName)
    {
        const string sql = """
            SELECT
                i.name,
                i.type_desc AS index_type,
                i.is_unique,
                i.is_primary_key,
                STRING_AGG(CASE WHEN ic.is_included_column = 0 THEN c.name ELSE NULL END, ', ')
                    WITHIN GROUP (ORDER BY ic.index_column_id)  AS key_columns,
                STRING_AGG(CASE WHEN ic.is_included_column = 1 THEN c.name ELSE NULL END, ', ')
                    WITHIN GROUP (ORDER BY ic.index_column_id)  AS included_columns
            FROM sys.indexes i
            JOIN sys.index_columns ic
                ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            JOIN sys.columns c
                ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            WHERE i.object_id = OBJECT_ID(@tableName)
              AND i.type IN (1, 2)   -- CLUSTERED, NONCLUSTERED
            GROUP BY i.name, i.type_desc, i.is_unique, i.is_primary_key
            ORDER BY i.is_primary_key DESC, i.is_unique DESC, i.name
            """;

        var indexes = new List<TableIndexInfo>();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@tableName", fullName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var keyCols = reader.IsDBNull(4) ? "" : reader.GetString(4);
            var incCols = reader.IsDBNull(5) ? "" : reader.GetString(5);
            indexes.Add(new TableIndexInfo
            {
                Name            = reader.GetString(0),
                IndexType       = reader.GetString(1),
                IsUnique        = reader.GetBoolean(2),
                IsPrimaryKey    = reader.GetBoolean(3),
                KeyColumns      = keyCols.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                IncludedColumns = incCols.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            });
        }

        return indexes;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Foreign keys (both directions)
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<List<TableForeignKeyInfo>> GetForeignKeysAsync(
        SqlConnection conn, string fullName)
    {
        const string sql = """
            SELECT fk.name, 'OUTBOUND' AS direction,
                ps.name, pt.name, pc.name,
                rs.name, rt.name, rc.name
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns fkc ON fk.object_id         = fkc.constraint_object_id
            JOIN sys.tables  pt ON fk.parent_object_id               = pt.object_id
            JOIN sys.schemas ps ON pt.schema_id                      = ps.schema_id
            JOIN sys.columns pc ON fkc.parent_object_id              = pc.object_id
                AND fkc.parent_column_id    = pc.column_id
            JOIN sys.tables  rt ON fk.referenced_object_id           = rt.object_id
            JOIN sys.schemas rs ON rt.schema_id                      = rs.schema_id
            JOIN sys.columns rc ON fkc.referenced_object_id          = rc.object_id
                AND fkc.referenced_column_id = rc.column_id
            WHERE fk.parent_object_id = OBJECT_ID(@tableName)

            UNION ALL

            SELECT fk.name, 'INBOUND',
                ps.name, pt.name, pc.name,
                rs.name, rt.name, rc.name
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns fkc ON fk.object_id         = fkc.constraint_object_id
            JOIN sys.tables  pt ON fk.parent_object_id               = pt.object_id
            JOIN sys.schemas ps ON pt.schema_id                      = ps.schema_id
            JOIN sys.columns pc ON fkc.parent_object_id              = pc.object_id
                AND fkc.parent_column_id    = pc.column_id
            JOIN sys.tables  rt ON fk.referenced_object_id           = rt.object_id
            JOIN sys.schemas rs ON rt.schema_id                      = rs.schema_id
            JOIN sys.columns rc ON fkc.referenced_object_id          = rc.object_id
                AND fkc.referenced_column_id = rc.column_id
            WHERE fk.referenced_object_id = OBJECT_ID(@tableName)

            ORDER BY direction, fk.name
            """;

        var fks = new List<TableForeignKeyInfo>();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@tableName", fullName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            fks.Add(new TableForeignKeyInfo
            {
                Name       = reader.GetString(0),
                Direction  = reader.GetString(1),
                FromSchema = reader.GetString(2),
                FromTable  = reader.GetString(3),
                FromColumn = reader.GetString(4),
                ToSchema   = reader.GetString(5),
                ToTable    = reader.GetString(6),
                ToColumn   = reader.GetString(7),
            });
        }

        return fks;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Check constraints
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<List<TableConstraintInfo>> GetConstraintsAsync(
        SqlConnection conn, string fullName)
    {
        const string sql = """
            SELECT
                cc.name,
                'CHECK'    AS constraint_type,
                cc.definition,
                c.name     AS column_name
            FROM sys.check_constraints cc
            LEFT JOIN sys.columns c
                ON cc.parent_column_id > 0
                AND cc.parent_column_id = c.column_id
                AND cc.parent_object_id = c.object_id
            WHERE cc.parent_object_id = OBJECT_ID(@tableName)
            ORDER BY cc.name
            """;

        var constraints = new List<TableConstraintInfo>();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@tableName", fullName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            constraints.Add(new TableConstraintInfo
            {
                Name       = reader.GetString(0),
                Type       = reader.GetString(1),
                Definition = reader.IsDBNull(2) ? null : reader.GetString(2),
                Column     = reader.IsDBNull(3) ? null : reader.GetString(3),
            });
        }

        return constraints;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Triggers
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<List<TableTriggerInfo>> GetTriggersAsync(
        SqlConnection conn, string fullName)
    {
        const string sql = """
            SELECT
                t.name,
                RTRIM(
                    CASE WHEN te.has_insert = 1 THEN 'INSERT ' ELSE '' END +
                    CASE WHEN te.has_update = 1 THEN 'UPDATE ' ELSE '' END +
                    CASE WHEN te.has_delete = 1 THEN 'DELETE'  ELSE '' END
                ) AS events,
                CASE WHEN t.is_disabled = 1 THEN 0 ELSE 1 END AS is_enabled,
                sm.definition
            FROM sys.triggers t
            JOIN sys.sql_modules sm ON t.object_id = sm.object_id
            CROSS APPLY (
                SELECT
                    MAX(CASE WHEN type_desc = 'INSERT' THEN 1 ELSE 0 END) AS has_insert,
                    MAX(CASE WHEN type_desc = 'UPDATE' THEN 1 ELSE 0 END) AS has_update,
                    MAX(CASE WHEN type_desc = 'DELETE' THEN 1 ELSE 0 END) AS has_delete
                FROM sys.trigger_events te2
                WHERE te2.object_id = t.object_id
            ) te
            WHERE t.parent_id = OBJECT_ID(@tableName)
            ORDER BY t.name
            """;

        var triggers = new List<TableTriggerInfo>();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@tableName", fullName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            triggers.Add(new TableTriggerInfo
            {
                Name       = reader.GetString(0),
                Events     = reader.GetString(1).Trim(),
                IsEnabled  = reader.GetInt32(2) == 1,
                Definition = reader.IsDBNull(3) ? null : reader.GetString(3),
            });
        }

        return triggers;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Table size stats
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<TableStats?> GetTableStatsAsync(
        SqlConnection conn, string fullName)
    {
        const string sql = """
            SELECT
                SUM(CASE WHEN index_id IN (0, 1) THEN row_count               ELSE 0 END) AS row_count,
                CAST(SUM(CASE WHEN index_id IN (0, 1) THEN reserved_page_count ELSE 0 END) * 8.0 / 1024 AS decimal(10,2)) AS data_mb,
                CAST(SUM(CASE WHEN index_id  >  1     THEN reserved_page_count ELSE 0 END) * 8.0 / 1024 AS decimal(10,2)) AS index_mb
            FROM sys.dm_db_partition_stats
            WHERE object_id = OBJECT_ID(@tableName)
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@tableName", fullName);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync() || reader.IsDBNull(0)) return null;

        return new TableStats
        {
            RowCount    = reader.GetInt64(0),
            DataSizeMB  = reader.GetDecimal(1),
            IndexSizeMB = reader.GetDecimal(2),
        };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Related objects (SPs, views, functions that reference this table)
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<List<TableRelatedObject>> GetRelatedObjectsAsync(
        SqlConnection conn, string fullName, string schema, string tableName)
    {
        const string sql = """
            SELECT DISTINCT s.name, o.name, o.type_desc
            FROM sys.sql_expression_dependencies d
            JOIN sys.objects o ON d.referencing_id = o.object_id
            JOIN sys.schemas s ON o.schema_id      = s.schema_id
            LEFT JOIN sys.servers linked ON linked.name = d.referenced_server_name
            WHERE (d.referenced_id = OBJECT_ID(@tableName)
              OR (d.referenced_database_name = DB_NAME()
                  AND d.referenced_schema_name = @schema
                  AND d.referenced_entity_name = @table
                  AND (d.referenced_server_name IS NULL
                       OR d.referenced_server_name = CONVERT(nvarchar(128), SERVERPROPERTY('ServerName'))
                       OR linked.data_source = CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')))))
              AND o.type_desc <> 'SQL_TRIGGER'
            ORDER BY o.type_desc, s.name, o.name
            """;

        var results = new List<TableRelatedObject>();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@tableName", fullName);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@table", tableName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(new TableRelatedObject
            {
                SchemaName = reader.GetString(0),
                ObjectName = reader.GetString(1),
                ObjectType = reader.GetString(2),
            });
        }

        return results;
    }

    private static async Task<List<TableRelatedObject>> GetCrossDatabaseRelatedObjectsAsync(
        SqlConnection conn, string connectionKey, string targetServer, string database, string schema, string tableName)
    {
        const string sql = """
            SELECT DISTINCT s.name, o.name, o.type_desc
            FROM sys.sql_expression_dependencies d
            JOIN sys.objects o ON d.referencing_id = o.object_id
            JOIN sys.schemas s ON o.schema_id = s.schema_id
            LEFT JOIN sys.servers linked ON linked.name = d.referenced_server_name
            WHERE d.referenced_database_name = @database
              AND d.referenced_schema_name = @schema
              AND d.referenced_entity_name = @table
              AND o.type_desc <> 'SQL_TRIGGER'
              AND (
                  (d.referenced_server_name IS NULL
                   AND CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')) = @server)
                  OR d.referenced_server_name = @server
                  OR linked.data_source = @server
              )
            ORDER BY o.type_desc, s.name, o.name
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@database", database);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@table", tableName);
        cmd.Parameters.AddWithValue("@server", targetServer);

        var results = new List<TableRelatedObject>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(new TableRelatedObject
            {
                SchemaName = reader.GetString(0),
                ObjectName = reader.GetString(1),
                ObjectType = reader.GetString(2),
                DatabaseName = conn.Database,
                ConnectionKey = connectionKey,
            });
        }

        return results;
    }

    private static async Task<(List<TableRelatedObject> Inserts, List<TableRelatedObject> Updates)> GetWriteProceduresAsync(
        SqlConnection conn, string schema, string tableName, string? requiredDatabase)
    {
        const string sql = """
            SELECT s.name, o.name, sm.definition
            FROM sys.objects o
            JOIN sys.schemas s ON o.schema_id = s.schema_id
            JOIN sys.sql_modules sm ON o.object_id = sm.object_id
            WHERE o.type = 'P'
              AND sm.definition IS NOT NULL
              AND CHARINDEX(UPPER(@table), UPPER(sm.definition)) > 0
            ORDER BY s.name, o.name
            """;

        var inserts = new List<TableRelatedObject>();
        var updates = new List<TableRelatedObject>();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@table", tableName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var definition = reader.GetString(2);
            var procedure = new TableRelatedObject
            {
                SchemaName = reader.GetString(0),
                ObjectName = reader.GetString(1),
                ObjectType = "SQL_STORED_PROCEDURE",
                DatabaseName = requiredDatabase == null ? string.Empty : conn.Database,
            };

            if (UsesTableOperation(definition, schema, tableName, "INSERT", requiredDatabase))
                inserts.Add(procedure);
            if (UsesTableOperation(definition, schema, tableName, "UPDATE", requiredDatabase))
                updates.Add(procedure);
        }

        return (inserts, updates);
    }

    private static bool UsesTableOperation(
        string definition, string schema, string tableName, string operation,
        string? requiredDatabase = null)
    {
        var body = Regex.Replace(definition, @"/\*[\s\S]*?\*/|--[^\r\n]*", " ");
        var escapedSchema = Regex.Escape(schema);
        var escapedTable = Regex.Escape(tableName);
        var databasePrefix = requiredDatabase == null
            ? @"(?:\[[^\]]+\]|[\w@$#]+)\s*\.\s*"
            : $@"(?:\[{Regex.Escape(requiredDatabase)}\]|{Regex.Escape(requiredDatabase)})\s*\.\s*";
        var schemaAndTable =
            $@"(?:\[{escapedSchema}\]|{escapedSchema})\s*\.\s*(?:\[{escapedTable}\]|{escapedTable})";
        var qualifiedTarget = requiredDatabase == null
            ? $@"(?:(?<![\w#\.]){schemaAndTable}|(?<![\w#]){databasePrefix}{schemaAndTable})(?![\w])"
            : $@"(?<![\w#]){databasePrefix}{schemaAndTable}(?![\w])";
        var unqualifiedTarget = requiredDatabase == null
            ? $@"(?<![\w#\.])(?:\[{escapedTable}\]|{escapedTable})(?![\w\.])"
            : "(?!)";
        var operationPattern = operation switch
        {
            "INSERT" => @"INSERT\s+(?:INTO\s+)?",
            "UPDATE" => @"UPDATE\s+",
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unsupported table operation.")
        };

        return Regex.IsMatch(
            body,
            $@"\b{operationPattern}(?:{qualifiedTarget}|{unqualifiedTarget})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Summary builder
    // ─────────────────────────────────────────────────────────────────────────

    private static string BuildSummary(ReadTableResult r)
    {
        var sb = new StringBuilder();
        sb.Append($"[{r.SchemaName}].[{r.TableName}] is a user table");

        if (r.Stats != null)
        {
            sb.Append($" containing approximately {r.Stats.RowCount:N0} row(s)");
            if (r.Stats.DataSizeMB > 0)
                sb.Append($" ({r.Stats.DataSizeMB:F1} MB data");
            if (r.Stats.IndexSizeMB > 0)
                sb.Append($", {r.Stats.IndexSizeMB:F1} MB indexes)");
            else
                sb.Append(")");
        }
        sb.Append('.');

        if (r.Columns.Count > 0)
        {
            var pkCols   = r.Columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            var nullable = r.Columns.Count(c => c.IsNullable);
            sb.Append($" It has {r.Columns.Count} column(s)");
            if (nullable > 0) sb.Append($" ({nullable} nullable)");
            if (pkCols.Count > 0)
                sb.Append($", with primary key on: {string.Join(", ", pkCols)}");
            sb.Append('.');
        }

        var outFks = r.ForeignKeys.Where(fk => fk.Direction == "OUTBOUND").ToList();
        var inFks  = r.ForeignKeys.Where(fk => fk.Direction == "INBOUND").ToList();

        if (outFks.Count > 0)
        {
            var tables = outFks.Select(f => f.ToTable).Distinct().ToList();
            sb.Append($" References {tables.Count} other table(s): {string.Join(", ", tables)}.");
        }
        if (inFks.Count > 0)
        {
            var tables = inFks.Select(f => f.FromTable).Distinct().ToList();
            sb.Append($" Referenced by {tables.Count} table(s): {string.Join(", ", tables)}.");
        }
        if (r.HasTriggers)
            sb.Append($" Has {r.Triggers.Count} trigger(s).");
        if (r.HasIdentityColumn)
            sb.Append(" Contains an IDENTITY column.");

        return sb.ToString();
    }
}
