namespace db_tools_be.Models;

public class ReadTableRequest
{
    public string ConnectionKey { get; set; } = string.Empty;
    public string TableName     { get; set; } = string.Empty;
}

public class TableColumnInfo
{
    public int     OrdinalPosition { get; set; }
    public string  Name            { get; set; } = string.Empty;
    public string  DataType        { get; set; } = string.Empty;
    public bool    IsNullable      { get; set; }
    public string? DefaultValue    { get; set; }
    public bool    IsIdentity      { get; set; }
    public bool    IsComputed      { get; set; }
    public bool    IsPrimaryKey    { get; set; }
    public string? FkRefSchema     { get; set; }
    public string? FkRefTable      { get; set; }
    public string? FkRefColumn     { get; set; }
}

public class TableIndexInfo
{
    public string       Name            { get; set; } = string.Empty;
    public string       IndexType       { get; set; } = string.Empty; // CLUSTERED | NONCLUSTERED
    public bool         IsUnique        { get; set; }
    public bool         IsPrimaryKey    { get; set; }
    public List<string> KeyColumns      { get; set; } = new();
    public List<string> IncludedColumns { get; set; } = new();
}

public class TableForeignKeyInfo
{
    public string Name       { get; set; } = string.Empty;
    public string Direction  { get; set; } = string.Empty; // OUTBOUND | INBOUND
    public string FromSchema { get; set; } = string.Empty;
    public string FromTable  { get; set; } = string.Empty;
    public string FromColumn { get; set; } = string.Empty;
    public string ToSchema   { get; set; } = string.Empty;
    public string ToTable    { get; set; } = string.Empty;
    public string ToColumn   { get; set; } = string.Empty;
}

public class TableConstraintInfo
{
    public string  Name       { get; set; } = string.Empty;
    public string  Type       { get; set; } = string.Empty; // CHECK
    public string? Definition { get; set; }
    public string? Column     { get; set; }
}

public class TableTriggerInfo
{
    public string  Name       { get; set; } = string.Empty;
    public string  Events     { get; set; } = string.Empty; // INSERT, UPDATE, DELETE
    public bool    IsEnabled  { get; set; }
    public string? Definition { get; set; }
}

public class TableStats
{
    public long    RowCount    { get; set; }
    public decimal DataSizeMB  { get; set; }
    public decimal IndexSizeMB { get; set; }
}

public class TableRelatedObject
{
    public string SchemaName { get; set; } = string.Empty;
    public string ObjectName { get; set; } = string.Empty;
    public string ObjectType { get; set; } = string.Empty; // SQL Server type_desc
    public string DatabaseName { get; set; } = string.Empty; // set only when found via another connection
    public string ConnectionKey { get; set; } = string.Empty;
}

public class ReadTableResult
{
    public string TableName        { get; set; } = string.Empty;
    public string SchemaName       { get; set; } = string.Empty;
    public string GeneratedSummary { get; set; } = string.Empty;

    public List<TableColumnInfo>     Columns        { get; set; } = new();
    public List<TableIndexInfo>      Indexes        { get; set; } = new();
    public List<TableForeignKeyInfo> ForeignKeys    { get; set; } = new();
    public List<TableConstraintInfo> Constraints    { get; set; } = new();
    public List<TableTriggerInfo>    Triggers       { get; set; } = new();
    public TableStats?               Stats          { get; set; }
    public List<TableRelatedObject>  RelatedObjects { get; set; } = new();
    public List<TableRelatedObject>  InsertProcedures { get; set; } = new();
    public List<TableRelatedObject>  UpdateProcedures { get; set; } = new();
    public List<string> ConnectionWarnings { get; set; } = new();

    public bool HasIdentityColumn   { get; set; }
    public bool HasComputedColumns  { get; set; }
    public bool HasTriggers         { get; set; }
    public bool HasCheckConstraints { get; set; }

    public string? ErrorMessage { get; set; }
}
