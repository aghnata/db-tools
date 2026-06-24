using System.Text.RegularExpressions;
using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.Data.SqlClient;

namespace db_tools_be.Services.SpOptimize;

public sealed class MissingIndexDetector : IMissingIndexDetector
{
    // ─────────────────────────────────────────────────────────────────────────
    // DMV approach
    // ─────────────────────────────────────────────────────────────────────────

    public async Task<List<MissingIndexRecommendation>> GetFromDmvAsync(SqlConnection conn, string definition)
    {
        var results = new List<MissingIndexRecommendation>();

        var tableNames = ExtractTableNames(definition);
        if (tableNames.Count == 0) return results;

        const string sql = """
            SELECT
                mid.statement                                    AS table_name,
                mid.equality_columns,
                mid.inequality_columns,
                mid.included_columns,
                CAST(migs.avg_user_impact AS decimal(5,1))       AS avg_user_impact,
                migs.user_seeks,
                migs.user_scans
            FROM sys.dm_db_missing_index_details     mid
            JOIN sys.dm_db_missing_index_groups      mig  ON mid.index_handle       = mig.index_handle
            JOIN sys.dm_db_missing_index_group_stats migs ON mig.index_group_handle = migs.group_handle
            WHERE mid.database_id = DB_ID()
            ORDER BY migs.avg_user_impact DESC
            """;

        await using var cmd    = new SqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            var fullTableName = reader.GetString(0);
            var tablePart     = fullTableName.Split('.').Last().Trim('[', ']');

            if (!tableNames.Contains(tablePart, StringComparer.OrdinalIgnoreCase))
                continue;

            var eq   = reader.IsDBNull(1) ? null : reader.GetString(1);
            var ineq = reader.IsDBNull(2) ? null : reader.GetString(2);
            var inc  = reader.IsDBNull(3) ? null : reader.GetString(3);

            results.Add(new MissingIndexRecommendation
            {
                TableName         = fullTableName,
                EqualityColumns   = eq,
                InequalityColumns = ineq,
                IncludedColumns   = inc,
                AvgUserImpact     = reader.GetDecimal(4),
                UserSeeks         = reader.GetInt64(5),
                UserScans         = reader.GetInt64(6),
                CreateIndexScript = BuildCreateIndexScript(fullTableName, eq, ineq, inc)
            });
        }

        return results;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Execution-plan approach
    // ─────────────────────────────────────────────────────────────────────────

    public async Task<List<MissingIndexRecommendation>> GetFromExecutionPlanAsync(
        SqlConnection conn, string spName, string schema)
    {
        var namePart   = spName.Split('.').Last().Trim('[', ']');
        var schemaPart = string.IsNullOrEmpty(schema) ? "dbo" : schema;
        var fullName   = $"[{schemaPart}].[{namePart}]";

        const string sql = """
            SELECT qp.query_plan
            FROM sys.dm_exec_cached_plans cp
            CROSS APPLY sys.dm_exec_query_plan(cp.plan_handle) qp
            WHERE cp.objtype = 'Proc'
              AND qp.objectid = OBJECT_ID(@fullName)
              AND qp.query_plan IS NOT NULL
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@fullName", fullName);

        var allXmls = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                if (!reader.IsDBNull(0))
                    allXmls.Add(reader.GetString(0));
            }
        }

        if (allXmls.Count == 0)
            throw new InvalidOperationException(
                "Run the SP with parameters that cause long execution times and have optimization potential.");

        var seen    = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<MissingIndexRecommendation>();

        foreach (var xml in allXmls)
        {
            foreach (var rec in ParseMissingIndexesFromPlan(xml))
            {
                var key = $"{rec.TableName}|{rec.EqualityColumns}|{rec.InequalityColumns}|{rec.IncludedColumns}";
                if (seen.Add(key))
                    results.Add(rec);
            }
        }

        return results;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Private helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static List<MissingIndexRecommendation> ParseMissingIndexesFromPlan(string planXml)
    {
        var results = new List<MissingIndexRecommendation>();
        try
        {
            const string ns  = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
            var doc = System.Xml.Linq.XDocument.Parse(planXml);
            var xns = System.Xml.Linq.XNamespace.Get(ns);

            foreach (var grp in doc.Descendants(xns + "MissingIndexGroup"))
            {
                var impact = (double?)grp.Attribute("Impact") ?? 0;
                foreach (var idx in grp.Elements(xns + "MissingIndex"))
                {
                    var db   = ((string?)idx.Attribute("Database"))?.Trim('[', ']') ?? "";
                    var sch  = ((string?)idx.Attribute("Schema"))?.Trim('[', ']')   ?? "dbo";
                    var tbl  = ((string?)idx.Attribute("Table"))?.Trim('[', ']')    ?? "";
                    var full = $"[{db}].[{sch}].[{tbl}]";

                    var eqCols   = new List<string>();
                    var ineqCols = new List<string>();
                    var incCols  = new List<string>();

                    foreach (var cg in idx.Elements(xns + "ColumnGroup"))
                    {
                        var usage = (string?)cg.Attribute("Usage") ?? "";
                        var cols  = cg.Elements(xns + "Column")
                                      .Select(c => ((string?)c.Attribute("Name"))?.Trim('[', ']') ?? "")
                                      .Where(c => c.Length > 0);
                        if (usage.Equals("EQUALITY",   StringComparison.OrdinalIgnoreCase)) eqCols.AddRange(cols);
                        else if (usage.Equals("INEQUALITY", StringComparison.OrdinalIgnoreCase)) ineqCols.AddRange(cols);
                        else if (usage.Equals("INCLUDE",    StringComparison.OrdinalIgnoreCase)) incCols.AddRange(cols);
                    }

                    var eq   = eqCols.Count   > 0 ? string.Join(", ", eqCols)   : null;
                    var ineq = ineqCols.Count > 0 ? string.Join(", ", ineqCols) : null;
                    var inc  = incCols.Count  > 0 ? string.Join(", ", incCols)  : null;

                    results.Add(new MissingIndexRecommendation
                    {
                        TableName         = full,
                        EqualityColumns   = eq,
                        InequalityColumns = ineq,
                        IncludedColumns   = inc,
                        AvgUserImpact     = (decimal)Math.Round(impact, 1),
                        UserSeeks         = 0,
                        UserScans         = 0,
                        CreateIndexScript = BuildCreateIndexScript(full, eq, ineq, inc)
                    });
                }
            }
        }
        catch { /* malformed XML — skip silently */ }

        return results;
    }

    private static HashSet<string> ExtractTableNames(string sql)
    {
        var matches = Regex.Matches(sql,
            @"(?:FROM|JOIN)\s+(?:\[?(\w+)\]?\.)?\[?(\w+)\]?",
            RegexOptions.IgnoreCase);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in matches)
            names.Add(m.Groups[2].Value);
        return names;
    }

    private static string BuildCreateIndexScript(string tableName, string? eq, string? ineq, string? inc)
    {
        var cols = new List<string>();
        if (!string.IsNullOrWhiteSpace(eq))   cols.AddRange(eq.Split(',').Select(c => c.Trim()));
        if (!string.IsNullOrWhiteSpace(ineq)) cols.AddRange(ineq.Split(',').Select(c => c.Trim()));

        var colList     = string.Join(", ", cols);
        var includePart = string.IsNullOrWhiteSpace(inc) ? "" : $"\r\nINCLUDE ({inc})";
        var shortTable  = tableName.Split('.').Last().Trim('[', ']');

        return $"CREATE NONCLUSTERED INDEX [IX_{shortTable}_Missing]\r\nON {tableName} ({colList}){includePart};";
    }
}
