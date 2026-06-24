using System.Text;
using System.Text.RegularExpressions;
using db_tools_be.Exceptions;
using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.Data.SqlClient;

namespace db_tools_be.Services;

public sealed class ReadSpService : IReadSpService
{
    private readonly IDbConnectionFactory _connectionFactory;

    public ReadSpService(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Public entry point
    // ─────────────────────────────────────────────────────────────────────────

    public async Task<ReadSpResult> ReadAsync(ReadSpRequest request)
    {
        var result = new ReadSpResult { SpName = request.SpName };

        await using var conn = _connectionFactory.Create(request.ConnectionKey);
        await conn.OpenAsync();

        var (schema, definition) = await GetSpDefinitionAsync(conn, request.SpName);
        if (definition is null)
            throw new NotFoundException($"Stored procedure '{request.SpName}' was not found in the selected database.");

        result.SchemaName = schema;
        result.Definition = definition;

        result.HeaderComment  = ExtractHeaderComment(definition);
        result.Parameters     = ExtractParameters(definition);
        result.Tables         = ExtractTables(definition);
        result.Relationships  = ExtractRelationships(definition, result.Tables);
        result.Operations     = ExtractOperations(definition);
        result.OperationSnippets = ExtractOperationSnippets(definition);
        result.Ctes           = ExtractCtes(definition);
        result.TempTables     = ExtractTempTables(definition);

        result.HasTransactions  = Regex.IsMatch(definition, @"\bBEGIN\s+(TRAN|TRANSACTION)\b", RegexOptions.IgnoreCase);
        result.HasErrorHandling = Regex.IsMatch(definition, @"\bBEGIN\s+TRY\b",                RegexOptions.IgnoreCase);
        result.HasDynamicSql    = Regex.IsMatch(definition, @"\bsp_executesql\b|EXEC\s*\(",     RegexOptions.IgnoreCase);
        result.HasCursors       = Regex.IsMatch(definition, @"\bDECLARE\s+\w+\s+CURSOR\b",     RegexOptions.IgnoreCase);
        result.HasOutputParams  = result.Parameters.Any(p => p.IsOutput);
        result.HasReturnValue   = Regex.IsMatch(definition, @"\bRETURN\s+[^;]",                RegexOptions.IgnoreCase);
        result.HasResultSet     = HasResultSet(definition);

        result.RelatedObjects   = await GetRelatedObjectsAsync(conn, schema, request.SpName);

        result.GeneratedSummary = BuildSummary(result);

        return result;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Related objects
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<List<SpRelatedObject>> GetRelatedObjectsAsync(
        SqlConnection conn, string schema, string spName)
    {
        var parts    = spName.Split('.', 2);
        var name     = parts.Length == 2 ? parts[1].Trim('[', ']') : spName.Trim('[', ']');
        var fullName = $"{schema}.{name}";

        const string sql = """
            SELECT
                COALESCE(d.referenced_schema_name, s2.name, '')   AS schema_name,
                COALESCE(d.referenced_entity_name, '')             AS object_name,
                COALESCE(o2.type_desc, 'UNRESOLVED')               AS object_type,
                'REFERENCES'                                       AS direction,
                CASE WHEN d.referenced_id IS NOT NULL THEN 1 ELSE 0 END AS is_resolved
            FROM sys.sql_expression_dependencies d
            LEFT JOIN sys.objects o2 ON d.referenced_id  = o2.object_id
            LEFT JOIN sys.schemas s2 ON o2.schema_id     = s2.schema_id
            WHERE d.referencing_id = OBJECT_ID(@spName)

            UNION ALL

            SELECT
                s.name,
                o.name,
                o.type_desc,
                'REFERENCED_BY',
                1
            FROM sys.sql_expression_dependencies d
            JOIN sys.objects o ON d.referencing_id = o.object_id
            JOIN sys.schemas s ON o.schema_id      = s.schema_id
            WHERE d.referenced_id = OBJECT_ID(@spName)

            ORDER BY direction, schema_name, object_name
            """;

        var results = new List<SpRelatedObject>();
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@spName", fullName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(new SpRelatedObject
            {
                SchemaName = reader.GetString(0),
                ObjectName = reader.GetString(1),
                ObjectType = reader.GetString(2),
                Direction  = reader.GetString(3),
                IsResolved = Convert.ToInt32(reader.GetValue(4)) == 1
            });
        }

        return results;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Fetch SP text
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<(string Schema, string? Definition)> GetSpDefinitionAsync(
        SqlConnection conn, string spName)
    {
        var parts  = spName.Split('.', 2);
        var schema = parts.Length == 2 ? parts[0].Trim('[', ']') : null;
        var name   = parts.Length == 2 ? parts[1].Trim('[', ']') : spName.Trim('[', ']');

        const string sql = """
            SELECT s.name, sm.definition
            FROM sys.objects   o
            JOIN sys.schemas   s  ON o.schema_id  = s.schema_id
            JOIN sys.sql_modules sm ON o.object_id = sm.object_id
            WHERE o.type = 'P'
              AND o.name = @name
              AND (@schema IS NULL OR s.name = @schema)
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@name",   name);
        cmd.Parameters.AddWithValue("@schema", (object?)schema ?? DBNull.Value);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
            return (reader.GetString(0), reader.GetString(1));

        return (string.Empty, null);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Header comment
    // ─────────────────────────────────────────────────────────────────────────

    private static string? ExtractHeaderComment(string definition)
    {
        var block = Regex.Match(definition, @"/\*(.*?)\*/", RegexOptions.Singleline);
        if (block.Success)
            return CleanComment(block.Groups[1].Value);

        var lines = definition.Split('\n');
        var commentLines = new List<string>();
        bool inHeader = false;
        foreach (var line in lines.Take(40))
        {
            var t = line.Trim();
            if (Regex.IsMatch(t, @"^CREATE\s+(OR\s+ALTER\s+)?PROC(EDURE)?", RegexOptions.IgnoreCase))
            { inHeader = true; continue; }
            if (inHeader && t.StartsWith("--"))
                commentLines.Add(t.TrimStart('-').Trim());
            else if (inHeader && commentLines.Count > 0)
                break;
        }

        return commentLines.Count > 0 ? string.Join(" ", commentLines) : null;
    }

    private static string CleanComment(string raw) =>
        Regex.Replace(raw.Trim(), @"[ \t]*[\r\n]+[ \t\-*]*", " ").Trim('*', '-', ' ');

    // ─────────────────────────────────────────────────────────────────────────
    // Parameters
    // ─────────────────────────────────────────────────────────────────────────

    private static List<SpParameterInfo> ExtractParameters(string definition)
    {
        var parameters = new List<SpParameterInfo>();

        var bodyMatch = Regex.Match(definition,
            @"CREATE\s+(?:OR\s+ALTER\s+)?PROC(?:EDURE)?\s+[^\(]+?([\s\S]*?)\bAS\b",
            RegexOptions.IgnoreCase);
        if (!bodyMatch.Success) return parameters;

        var paramBlock = bodyMatch.Groups[1].Value;

        var paramRegex = new Regex(
            @"@(\w+)\s+([\w]+(?:\s*\([^)]*\))?)\s*(?:=\s*([^,\n]+?))?\s*(OUTPUT|OUT|READONLY)?\s*(?:,|$)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);

        foreach (Match m in paramRegex.Matches(paramBlock))
        {
            var defVal   = m.Groups[3].Value.Trim().Trim(',').Trim();
            var modifier = m.Groups[4].Value.Trim().ToUpperInvariant();
            parameters.Add(new SpParameterInfo
            {
                Name         = "@" + m.Groups[1].Value,
                DataType     = m.Groups[2].Value.Trim(),
                DefaultValue = string.IsNullOrEmpty(defVal) ? null : defVal,
                IsOutput     = modifier == "OUTPUT" || modifier == "OUT"
            });
        }

        return parameters;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Tables
    // ─────────────────────────────────────────────────────────────────────────

    private static List<SpTableInfo> ExtractTables(string definition)
    {
        var seen   = new Dictionary<string, SpTableInfo>(StringComparer.OrdinalIgnoreCase);
        var body   = StripComments(definition);

        var tableRegex = new Regex(
            @"\b(FROM|(?:(?:INNER|LEFT|RIGHT|FULL|CROSS)\s+(?:OUTER\s+)?)?JOIN)\s+" +
            @"((?:#?\[?\w+\]?\.)*(?:#?\[?\w+\]?))" +
            @"(?:\s+(?:AS\s+)?(?!WITH\b|ON\b|SET\b|WHERE\b|INNER\b|LEFT\b|RIGHT\b|FULL\b|CROSS\b|JOIN\b)([a-zA-Z_]\w*))?(?:\s+WITH\s*\([^)]*\))?",
            RegexOptions.IgnoreCase);

        var rawMatches = new List<(string JoinType, string TableName, string SchemaName, string? Alias)>();
        foreach (Match m in tableRegex.Matches(body))
        {
            var joinType  = NormalizeJoinType(m.Groups[1].Value);
            var rawFull   = m.Groups[2].Value.Replace("[", "").Replace("]", "").TrimStart('#');
            var parts     = rawFull.Split('.');
            var tableName = parts[^1];
            var schema    = parts.Length >= 2 ? parts[^2] : string.Empty;
            var alias     = m.Groups[3].Success ? m.Groups[3].Value : null;

            if (IsKeyword(tableName)) continue;
            if (tableName.StartsWith('#')) continue;

            rawMatches.Add((joinType, tableName, schema, alias));
        }

        foreach (var grp in rawMatches.GroupBy(x => x.TableName, StringComparer.OrdinalIgnoreCase))
        {
            var distinctAliases = grp
                .Where(x => x.Alias != null)
                .Select(x => x.Alias!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(a => a)
                .ToList();

            var fromEntry    = grp.FirstOrDefault(x => x.JoinType == "FROM");
            var bestJoinType = fromEntry.JoinType ?? grp.First().JoinType;

            var bestSchema = grp.Select(x => x.SchemaName)
                               .FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? string.Empty;

            seen[grp.Key] = new SpTableInfo
            {
                Name       = grp.Key,
                SchemaName = bestSchema,
                Aliases    = distinctAliases,
                JoinType   = bestJoinType
            };
        }

        AnnotateTableOperations(body, seen);

        return seen.Values.OrderBy(t => t.Name).ToList();
    }

    private static void AnnotateTableOperations(string body, Dictionary<string, SpTableInfo> tables)
    {
        foreach (var kvp in tables)
        {
            var name  = Regex.Escape(kvp.Key);
            var info  = kvp.Value;
            var aliasAlts = info.Aliases.Count > 0
                ? "|" + string.Join("|", info.Aliases.Select(Regex.Escape))
                : "";
            var tPat  = $@"\b({name}{aliasAlts})\b";

            if (Regex.IsMatch(body, $@"\bSELECT\b[\s\S]*?\bFROM\b[\s\S]*?{tPat}", RegexOptions.IgnoreCase))
                info.Operations.Add("SELECT");
            if (Regex.IsMatch(body, $@"\bINSERT\s+INTO\s+{tPat}", RegexOptions.IgnoreCase))
                info.Operations.Add("INSERT");
            if (Regex.IsMatch(body, $@"\bUPDATE\s+{tPat}", RegexOptions.IgnoreCase))
                info.Operations.Add("UPDATE");
            if (Regex.IsMatch(body, $@"\bDELETE\s+FROM\s+{tPat}|\bDELETE\s+{tPat}", RegexOptions.IgnoreCase))
                info.Operations.Add("DELETE");
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Relationships (JOIN conditions)
    // ─────────────────────────────────────────────────────────────────────────

    private static List<SpJoinRelationship> ExtractRelationships(
        string definition, List<SpTableInfo> tables)
    {
        var relationships = new List<SpJoinRelationship>();
        var body = StripComments(definition);

        var aliasMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables)
        {
            aliasMap[t.Name] = t.Name;
            foreach (var a in t.Aliases) aliasMap[a] = t.Name;
        }

        var fromTable = tables.FirstOrDefault(t =>
            t.JoinType.Equals("FROM", StringComparison.OrdinalIgnoreCase))?.Name;

        var joinRegex = new Regex(
            @"\b((?:(?:INNER|LEFT|RIGHT|FULL|CROSS)\s+(?:OUTER\s+)?)?JOIN)\s+" +
            @"(?:\[?\w+\]?\.)*\[?(\w+)\]?(?:\s+(?:AS\s+)?(\w+))?(?:\s+WITH\s*\([^)]*\))?\s+ON\s+(.+?)(?=\b(?:INNER|LEFT|RIGHT|FULL|CROSS|JOIN|WHERE|ORDER|GROUP|HAVING|SELECT|INSERT|UPDATE|DELETE|;)\b|$)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        foreach (Match m in joinRegex.Matches(body))
        {
            var joinType    = NormalizeJoinType(m.Groups[1].Value);
            var rightTable  = m.Groups[2].Value;
            var condition   = m.Groups[4].Value.Trim();

            var leftTable = InferLeftTable(condition, aliasMap, rightTable);
            if (leftTable == "?" && fromTable is not null)
                leftTable = fromTable;

            relationships.Add(new SpJoinRelationship
            {
                LeftTable  = leftTable,
                RightTable = aliasMap.TryGetValue(rightTable, out var rt) ? rt : rightTable,
                JoinType   = joinType,
                Condition  = Regex.Replace(condition, @"\s+", " ").Trim()
            });
        }

        return relationships;
    }

    private static string InferLeftTable(
        string condition, Dictionary<string, string> aliasMap, string rightTable)
    {
        var tokens = Regex.Matches(condition, @"\b([a-zA-Z_]\w*)\.[a-zA-Z_]\w*");
        foreach (Match t in tokens)
        {
            var prefix = t.Groups[1].Value;
            if (!prefix.Equals(rightTable, StringComparison.OrdinalIgnoreCase)
                && aliasMap.TryGetValue(prefix, out var tableName)
                && !tableName.Equals(rightTable, StringComparison.OrdinalIgnoreCase))
                return tableName;
        }
        return "?";
    }

    // ─────────────────────────────────────────────────────────────────────────
    // DML operations
    // ─────────────────────────────────────────────────────────────────────────

    private static List<string> ExtractOperations(string definition)
    {
        var ops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var body = StripComments(definition);

        if (Regex.IsMatch(body, @"\bSELECT\b", RegexOptions.IgnoreCase)) ops.Add("SELECT");
        if (Regex.IsMatch(body, @"\bINSERT\b", RegexOptions.IgnoreCase)) ops.Add("INSERT");
        if (Regex.IsMatch(body, @"\bUPDATE\b", RegexOptions.IgnoreCase)) ops.Add("UPDATE");
        if (Regex.IsMatch(body, @"\bDELETE\b", RegexOptions.IgnoreCase)) ops.Add("DELETE");
        if (Regex.IsMatch(body, @"\bMERGE\b",  RegexOptions.IgnoreCase)) ops.Add("MERGE");

        var ordered = new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE" };
        return ordered.Where(ops.Contains).ToList();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Operation snippets
    // ─────────────────────────────────────────────────────────────────────────

    private static List<SpOperationSnippet> ExtractOperationSnippets(string definition)
    {
        var body  = StripComments(definition);
        var lines = body.Split('\n');

        var dmlOps = new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE" };
        var grouped = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        var dmlLineRegex = new Regex(
            @"^\s*(SELECT|INSERT(?:\s+INTO)?|UPDATE|DELETE(?:\s+FROM)?|MERGE)\b",
            RegexOptions.IgnoreCase);

        var boundaryRegex = new Regex(
            @"^\s*(?:BEGIN\b|END\b|IF\b|ELSE\b|WHILE\b|RETURN\b|EXEC(?:UTE)?\b|DECLARE\b" +
            @"|COMMIT\b|ROLLBACK\b|RAISERROR\b|THROW\b|PRINT\b|SET\s+@\w)",
            RegexOptions.IgnoreCase);

        for (int i = 0; i < lines.Length; i++)
        {
            var m = dmlLineRegex.Match(lines[i]);
            if (!m.Success) continue;

            var opWord = m.Groups[1].Value.Trim()
                          .Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]
                          .ToUpperInvariant();

            if (!dmlOps.Contains(opWord)) continue;

            var snippetLines = new List<string> { lines[i] };
            for (int j = i + 1; j < lines.Length && snippetLines.Count < 25; j++)
            {
                var next = lines[j];
                if (dmlLineRegex.IsMatch(next) || boundaryRegex.IsMatch(next))
                    break;
                snippetLines.Add(next);
            }

            if (snippetLines.Count == 25 && i + 25 < lines.Length)
                snippetLines.Add("...");

            var snippet = string.Join('\n', snippetLines).TrimEnd();
            if (!grouped.ContainsKey(opWord)) grouped[opWord] = new();
            grouped[opWord].Add(snippet);
        }

        var ordered = new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE" };
        return ordered
            .Where(grouped.ContainsKey)
            .Select(op => new SpOperationSnippet { Operation = op, Snippets = grouped[op] })
            .ToList();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // CTEs
    // ─────────────────────────────────────────────────────────────────────────

    private static List<SpCteInfo> ExtractCtes(string definition)
    {
        var ctes = new List<SpCteInfo>();
        var body = StripComments(definition);

        var cteRegex = new Regex(
            @"\bWITH\s+(\w+)\s*(?:\([^)]*\))?\s*AS\s*\(([\s\S]*?)\)(?=\s*(?:,\s*\w+\s*(?:\([^)]*\))?\s*AS|SELECT|INSERT|UPDATE|DELETE|MERGE))",
            RegexOptions.IgnoreCase);

        foreach (Match m in cteRegex.Matches(body))
        {
            ctes.Add(new SpCteInfo
            {
                Name       = m.Groups[1].Value,
                Definition = Regex.Replace(m.Groups[2].Value.Trim(), @"\s+", " ")
            });
        }

        return ctes;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Temp tables
    // ─────────────────────────────────────────────────────────────────────────

    private static List<string> ExtractTempTables(string definition)
    {
        var temps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var body  = StripComments(definition);

        foreach (Match m in Regex.Matches(body, @"\b(#\w+)\b", RegexOptions.IgnoreCase))
            temps.Add(m.Groups[1].Value);

        return temps.OrderBy(t => t).ToList();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Result set detection
    // ─────────────────────────────────────────────────────────────────────────

    private static bool HasResultSet(string definition)
    {
        var body = StripComments(definition);
        return Regex.IsMatch(body, @"\bSELECT\b(?![\s\S]*?\bINTO\b[\s\S]*?FROM)", RegexOptions.IgnoreCase)
            || Regex.IsMatch(body, @"\bSELECT\b[^;]+\bFROM\b", RegexOptions.IgnoreCase);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Summary builder
    // ─────────────────────────────────────────────────────────────────────────

    private static string BuildSummary(ReadSpResult r)
    {
        var sb = new StringBuilder();

        sb.Append($"[{r.SchemaName}].[{r.SpName}] is a stored procedure");

        var inputCount  = r.Parameters.Count(p => !p.IsOutput);
        var outputCount = r.Parameters.Count(p => p.IsOutput);
        if (r.Parameters.Count == 0)
            sb.Append(" that takes no parameters");
        else
        {
            sb.Append(" that accepts ");
            if (inputCount > 0)  sb.Append($"{inputCount} input parameter{(inputCount > 1 ? "s" : "")}");
            if (outputCount > 0)
            {
                if (inputCount > 0) sb.Append(" and ");
                sb.Append($"{outputCount} output parameter{(outputCount > 1 ? "s" : "")}");
            }
        }
        sb.Append('.');

        if (r.Operations.Count > 0 && r.Tables.Count > 0)
        {
            var ops    = string.Join(", ", r.Operations);
            var tables = string.Join(", ", r.Tables.Select(t => t.Name));
            sb.Append($" It performs {ops} operations involving the following table(s): {tables}.");
        }

        if (r.Relationships.Count > 0)
        {
            var joinDesc = r.Relationships
                .GroupBy(j => j.JoinType)
                .Select(g => $"{g.Count()} {g.Key.ToLower()}{(g.Count() > 1 ? "s" : "")}")
                .ToList();
            sb.Append($" Tables are linked using {string.Join(" and ", joinDesc)}.");
        }

        if (r.Ctes.Count > 0)
            sb.Append($" It uses {r.Ctes.Count} Common Table Expression{(r.Ctes.Count > 1 ? "s" : "")} ({string.Join(", ", r.Ctes.Select(c => c.Name))}).");
        if (r.TempTables.Count > 0)
            sb.Append($" It uses {r.TempTables.Count} temporary table{(r.TempTables.Count > 1 ? "s" : "")} ({string.Join(", ", r.TempTables)}).");

        var features = new List<string>();
        if (r.HasErrorHandling) features.Add("error handling (TRY/CATCH)");
        if (r.HasTransactions)  features.Add("explicit transactions");
        if (r.HasDynamicSql)    features.Add("dynamic SQL");
        if (r.HasCursors)       features.Add("a cursor");
        if (features.Count > 0)
            sb.Append($" The procedure uses {string.Join(", ", features)}.");

        var outputs = new List<string>();
        if (r.HasResultSet)    outputs.Add("a result set");
        if (r.HasOutputParams) outputs.Add("output parameters");
        if (r.HasReturnValue)  outputs.Add("a return value");
        if (outputs.Count > 0)
            sb.Append($" It returns {string.Join(" and ", outputs)}.");

        return sb.ToString();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static string NormalizeJoinType(string raw)
    {
        var upper = Regex.Replace(raw.Trim(), @"\s+", " ").ToUpperInvariant();
        return upper switch
        {
            "FROM"       => "FROM",
            "JOIN"       => "INNER JOIN",
            "INNER JOIN" => "INNER JOIN",
            "LEFT JOIN" or "LEFT OUTER JOIN"  => "LEFT JOIN",
            "RIGHT JOIN" or "RIGHT OUTER JOIN" => "RIGHT JOIN",
            "FULL JOIN"  or "FULL OUTER JOIN"  => "FULL OUTER JOIN",
            "CROSS JOIN" => "CROSS JOIN",
            _ => upper.Contains("LEFT") ? "LEFT JOIN"
               : upper.Contains("RIGHT") ? "RIGHT JOIN"
               : "INNER JOIN"
        };
    }

    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "WHERE", "ON", "SET",
        "WITH", "AS", "HAVING", "GROUP", "ORDER", "UNION", "ALL", "INTO",
        "VALUES", "EXEC", "EXECUTE", "BEGIN", "END", "IF", "ELSE", "WHILE",
        "RETURN", "DECLARE", "PRINT", "RAISERROR", "THROW", "GO", "NULL"
    };

    private static bool IsKeyword(string word) => SqlKeywords.Contains(word);

    private static string StripComments(string sql)
    {
        var noBlock = Regex.Replace(sql, @"/\*[\s\S]*?\*/", " ");
        return Regex.Replace(noBlock, @"--[^\r\n]*", " ");
    }
}
