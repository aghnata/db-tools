using System.Text.RegularExpressions;
using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.Data.SqlClient;

namespace db_tools_be.Services.SpOptimize;

public sealed class SpExecutor : ISpExecutor
{
    private readonly IDbConnectionFactory _connectionFactory;

    public SpExecutor(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Get SP parameter metadata
    // ─────────────────────────────────────────────────────────────────────────

    public async Task<List<SpParamMeta>> GetParamsAsync(string connectionKey, string spName)
    {
        await using var conn = _connectionFactory.Create(connectionKey);
        await conn.OpenAsync();

        var parts  = spName.Split('.', 2);
        var schema = parts.Length == 2 ? parts[0].Trim('[', ']') : null;
        var name   = parts.Length == 2 ? parts[1].Trim('[', ']') : spName.Trim('[', ']');

        const string sql = """
            SELECT
                p.name      AS ParamName,
                tp.name     AS TypeName,
                p.is_output AS IsOutput,
                sm.definition
            FROM sys.parameters p
            JOIN sys.objects o  ON p.object_id    = o.object_id
            JOIN sys.schemas s  ON o.schema_id    = s.schema_id
            JOIN sys.types   tp ON p.user_type_id = tp.user_type_id
            JOIN sys.sql_modules sm ON o.object_id = sm.object_id
            WHERE o.type = 'P'
              AND o.name   = @name
              AND (@schema IS NULL OR s.name = @schema)
              AND p.parameter_id > 0
            ORDER BY p.parameter_id
            """;

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@name",   name);
        cmd.Parameters.AddWithValue("@schema", (object?)schema ?? DBNull.Value);

        var rawRows    = new List<(string Name, string Type, bool IsOutput)>();
        var definition = string.Empty;

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rawRows.Add((reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)));
            if (definition.Length == 0 && !reader.IsDBNull(3))
                definition = reader.GetString(3);
        }

        var headerSection = ExtractSpHeader(definition);

        return rawRows
            .Select(r => new SpParamMeta
            {
                Name       = r.Name,
                DataType   = r.Type.ToUpperInvariant(),
                HasDefault = HasDefaultInHeader(headerSection, r.Name),
                IsOutput   = r.IsOutput
            })
            .ToList();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Execute SP with provided parameter values
    // ─────────────────────────────────────────────────────────────────────────

    public async Task<SpRunResult> RunAsync(SpRunRequest request)
    {
        try
        {
            await using var conn = _connectionFactory.Create(request.ConnectionKey);
            await conn.OpenAsync();

            var paramMeta = await GetParamsAsync(request.ConnectionKey, request.SpName);

            var spFullName = request.SpName.Contains('.')
                ? request.SpName
                : $"dbo.{request.SpName}";

            await using var cmd = new SqlCommand(spFullName, conn)
            {
                CommandType    = System.Data.CommandType.StoredProcedure,
                CommandTimeout = 120
            };

            foreach (var meta in paramMeta)
            {
                request.Parameters.TryGetValue(meta.Name, out var strVal);
                cmd.Parameters.Add(BuildSqlParameter(meta, strVal));
            }

            var rows = await cmd.ExecuteNonQueryAsync();

            return new SpRunResult
            {
                Success      = true,
                RowsAffected = rows,
                Message      = $"SP executed successfully. Rows affected: {rows}."
            };
        }
        catch (SqlException ex)
        {
            return new SpRunResult { ErrorMessage = $"SQL Error {ex.Number}: {ex.Message}" };
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Private helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static SqlParameter BuildSqlParameter(SpParamMeta meta, string? strVal)
    {
        var p = new SqlParameter { ParameterName = meta.Name };

        if (strVal is null || strVal.Trim().ToUpperInvariant() == "NULL")
        {
            p.Value = DBNull.Value;
            return p;
        }

        switch (meta.DataType)
        {
            case "INT":
            case "SMALLINT":
            case "TINYINT":
                p.Value = int.TryParse(strVal, out var i) ? i : DBNull.Value;
                break;
            case "BIGINT":
                p.Value = long.TryParse(strVal, out var l) ? l : DBNull.Value;
                break;
            case "BIT":
                p.Value = strVal is "1" or "true" or "True" or "TRUE" ? true
                        : strVal is "0" or "false" or "False" or "FALSE" ? false
                        : (object)DBNull.Value;
                break;
            case "DECIMAL":
            case "NUMERIC":
            case "MONEY":
            case "SMALLMONEY":
            case "FLOAT":
            case "REAL":
                p.Value = decimal.TryParse(strVal, out var d) ? d : DBNull.Value;
                break;
            case "DATE":
            case "DATETIME":
            case "DATETIME2":
            case "SMALLDATETIME":
                p.Value = DateTime.TryParse(strVal, out var dt) ? dt : DBNull.Value;
                break;
            case "UNIQUEIDENTIFIER":
                p.Value = Guid.TryParse(strVal, out var g) ? g : DBNull.Value;
                break;
            default:
                p.Value = strVal;
                break;
        }

        return p;
    }

    private static string ExtractSpHeader(string definition)
    {
        if (string.IsNullOrEmpty(definition)) return string.Empty;
        var asMatch = Regex.Match(definition, @"\bAS\s*[\r\n]", RegexOptions.IgnoreCase);
        return asMatch.Success ? definition[..asMatch.Index] : definition[..Math.Min(definition.Length, 4000)];
    }

    private static bool HasDefaultInHeader(string header, string paramName)
    {
        if (string.IsNullOrEmpty(header)) return false;
        var idx = header.IndexOf(paramName, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;

        var segment = header.AsSpan(idx, Math.Min(200, header.Length - idx));
        foreach (var ch in segment)
        {
            if (ch == '=') return true;
            if (ch == '\n' || ch == ',') return false;
        }
        return false;
    }
}
