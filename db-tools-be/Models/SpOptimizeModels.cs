namespace db_tools_be.Models;

public class SpOptimizeRequest
{
    public string ConnectionKey { get; set; } = string.Empty;
    public string SpName        { get; set; } = string.Empty;
    /// <summary>"DMV" (default) or "ExecutionPlan"</summary>
    public string Approach      { get; set; } = "DMV";
}

public class SpOptimizationIssue
{
    public string Severity             { get; set; } = string.Empty;   // "High" | "Medium" | "Low" | "Info"
    public string Category             { get; set; } = string.Empty;
    public string Issue                { get; set; } = string.Empty;
    public string Recommendation       { get; set; } = string.Empty;
    public string? CodeSnippet         { get; set; }
    public string? SuggestionCorrectCode { get; set; }
}

public class SpRuntimeStats
{
    public long     ExecutionCount  { get; set; }
    public decimal  AvgDurationMs   { get; set; }
    public decimal  AvgLogicalReads { get; set; }
    public decimal  AvgCpuMs        { get; set; }
    public DateTime? LastExecutionTime { get; set; }
}

public class MissingIndexRecommendation
{
    public string  TableName          { get; set; } = string.Empty;
    public string? EqualityColumns    { get; set; }
    public string? InequalityColumns  { get; set; }
    public string? IncludedColumns    { get; set; }
    public decimal AvgUserImpact      { get; set; }
    public long    UserSeeks          { get; set; }
    public long    UserScans          { get; set; }
    public string  CreateIndexScript  { get; set; } = string.Empty;
}

public class SpParamMeta
{
    public string Name       { get; set; } = string.Empty;
    public string DataType   { get; set; } = string.Empty;
    public bool   HasDefault { get; set; }
    public bool   IsOutput   { get; set; }
}

public class SpRunRequest
{
    public string ConnectionKey { get; set; } = string.Empty;
    public string SpName        { get; set; } = string.Empty;
    public Dictionary<string, string?> Parameters { get; set; } = new();
}

public class SpRunResult
{
    public bool    Success      { get; set; }
    public string? ErrorMessage { get; set; }
    public int     RowsAffected { get; set; }
    public string? Message      { get; set; }
}

public class SpOptimizeResult
{
    public string SpName      { get; set; } = string.Empty;
    public string SchemaName  { get; set; } = string.Empty;
    public string Definition  { get; set; } = string.Empty;
    public string  MissingIndexSource   { get; set; } = string.Empty;
    public string? MissingIndexMessage  { get; set; }
    public int    Score       { get; set; }
    public bool   IsOptimized { get; set; }
    public List<SpOptimizationIssue>        Issues         { get; set; } = new();
    public List<MissingIndexRecommendation> MissingIndexes { get; set; } = new();
    public SpRuntimeStats? RuntimeStats  { get; set; }
    public string?         ErrorMessage  { get; set; }
}
