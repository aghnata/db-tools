using db_tools_be.Exceptions;
using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.Data.SqlClient;

namespace db_tools_be.Services;

public sealed class SpOptimizeService : ISpOptimizeService
{
    private readonly IDbConnectionFactory _connectionFactory;
    private readonly IStaticAnalyzer _staticAnalyzer;
    private readonly IMissingIndexDetector _missingIndexDetector;
    private readonly ISpExecutor _spExecutor;

    public SpOptimizeService(
        IDbConnectionFactory connectionFactory,
        IStaticAnalyzer staticAnalyzer,
        IMissingIndexDetector missingIndexDetector,
        ISpExecutor spExecutor)
    {
        _connectionFactory    = connectionFactory;
        _staticAnalyzer       = staticAnalyzer;
        _missingIndexDetector = missingIndexDetector;
        _spExecutor           = spExecutor;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Analyze
    // ─────────────────────────────────────────────────────────────────────────

    public async Task<SpOptimizeResult> AnalyzeAsync(SpOptimizeRequest request)
    {
        await using var conn = _connectionFactory.Create(request.ConnectionKey);
        await conn.OpenAsync();

        var (schema, definition) = await GetSpDefinitionAsync(conn, request.SpName);
        if (definition is null)
            throw new NotFoundException($"Stored procedure '{request.SpName}' was not found in the selected database.");

        var result = new SpOptimizeResult
        {
            SpName       = request.SpName,
            SchemaName   = schema,
            Definition   = definition,
            RuntimeStats = await GetRuntimeStatsAsync(conn, request.SpName)
        };

        var usePlan = request.Approach?.Equals("ExecutionPlan", StringComparison.OrdinalIgnoreCase) == true;
        if (usePlan)
        {
            try
            {
                result.MissingIndexes     = await _missingIndexDetector.GetFromExecutionPlanAsync(conn, request.SpName, schema);
                result.MissingIndexSource = "ExecutionPlan";
            }
            catch (InvalidOperationException infoEx)
            {
                result.MissingIndexSource  = "ExecutionPlan";
                result.MissingIndexMessage = infoEx.Message;
            }
        }
        else
        {
            result.MissingIndexes     = await _missingIndexDetector.GetFromDmvAsync(conn, definition);
            result.MissingIndexSource = "DMV";
        }

        result.Issues = _staticAnalyzer.Analyze(definition);

        int deduction = result.Issues.Sum(i => i.Severity switch
        {
            "High"   => 20,
            "Medium" => 10,
            "Low"    =>  5,
            _        =>  0
        });
        deduction += result.MissingIndexes.Count * 15;

        result.Score       = Math.Max(0, 100 - deduction);
        result.IsOptimized = result.Score >= 80 && !result.Issues.Any(i => i.Severity == "High");

        return result;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Delegating methods
    // ─────────────────────────────────────────────────────────────────────────

    public Task<List<SpParamMeta>> GetParamsAsync(string connectionKey, string spName) =>
        _spExecutor.GetParamsAsync(connectionKey, spName);

    public Task<SpRunResult> RunSpAsync(SpRunRequest request) =>
        _spExecutor.RunAsync(request);

    // ─────────────────────────────────────────────────────────────────────────
    // Private helpers (used only by AnalyzeAsync)
    // ─────────────────────────────────────────────────────────────────────────

    private static async Task<(string Schema, string? Definition)> GetSpDefinitionAsync(
        SqlConnection conn, string spName)
    {
        var parts  = spName.Split('.', 2);
        var schema = parts.Length == 2 ? parts[0].Trim('[', ']') : null;
        var name   = parts.Length == 2 ? parts[1].Trim('[', ']') : spName.Trim('[', ']');

        const string sql = """
            SELECT s.name AS SchemaName, sm.definition
            FROM sys.objects o
            JOIN sys.schemas s ON o.schema_id = s.schema_id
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

    private static async Task<SpRuntimeStats?> GetRuntimeStatsAsync(SqlConnection conn, string spName)
    {
        var name = spName.Split('.').Last().Trim('[', ']');

        const string sql = """
            SELECT TOP 1
                ps.execution_count,
                CAST(ps.total_elapsed_time AS decimal) / ps.execution_count / 1000.0 AS avg_duration_ms,
                CAST(ps.total_logical_reads AS decimal) / ps.execution_count           AS avg_logical_reads,
                CAST(ps.total_worker_time   AS decimal) / ps.execution_count / 1000.0 AS avg_cpu_ms,
                ps.last_execution_time
            FROM sys.dm_exec_procedure_stats ps
            JOIN sys.objects o ON ps.object_id = o.object_id
            WHERE o.name = @name
              AND o.type = 'P'
              AND ps.database_id = DB_ID()
            ORDER BY ps.last_execution_time DESC
            """;

        await using var cmd    = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@name", name);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;

        return new SpRuntimeStats
        {
            ExecutionCount    = reader.GetInt64(0),
            AvgDurationMs     = reader.GetDecimal(1),
            AvgLogicalReads   = reader.GetDecimal(2),
            AvgCpuMs          = reader.GetDecimal(3),
            LastExecutionTime = reader.IsDBNull(4) ? null : reader.GetDateTime(4)
        };
    }
}
