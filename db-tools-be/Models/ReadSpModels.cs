namespace db_tools_be.Models;

public class ReadSpRequest
{
    public string ConnectionKey { get; set; } = string.Empty;
    public string SpName        { get; set; } = string.Empty;
}

public class SpParameterInfo
{
    public string Name         { get; set; } = string.Empty;
    public string DataType     { get; set; } = string.Empty;
    public string? DefaultValue { get; set; }
    public bool   IsOutput     { get; set; }
}

public class SpTableInfo
{
    public string       Name       { get; set; } = string.Empty;
    public string       SchemaName { get; set; } = string.Empty;
    public List<string> Aliases    { get; set; } = new();
    public string       JoinType   { get; set; } = "FROM";
    public List<string> Operations { get; set; } = new();
}

public class SpJoinRelationship
{
    public string LeftTable  { get; set; } = string.Empty;
    public string RightTable { get; set; } = string.Empty;
    public string JoinType   { get; set; } = string.Empty;
    public string Condition  { get; set; } = string.Empty;
}

public class SpCteInfo
{
    public string Name       { get; set; } = string.Empty;
    public string Definition { get; set; } = string.Empty;
}

public class SpOperationSnippet
{
    public string       Operation { get; set; } = string.Empty;
    public List<string> Snippets  { get; set; } = new();
}

public class SpRelatedObject
{
    public string SchemaName { get; set; } = string.Empty;
    public string ObjectName { get; set; } = string.Empty;
    public string ObjectType { get; set; } = string.Empty;
    public string Direction  { get; set; } = string.Empty;
    public bool   IsResolved { get; set; }
}

public class ReadSpResult
{
    public string SpName      { get; set; } = string.Empty;
    public string SchemaName  { get; set; } = string.Empty;
    public string Definition  { get; set; } = string.Empty;

    public string? HeaderComment    { get; set; }
    public string GeneratedSummary  { get; set; } = string.Empty;

    public List<SpParameterInfo>    Parameters        { get; set; } = new();
    public List<SpTableInfo>        Tables            { get; set; } = new();
    public List<SpJoinRelationship> Relationships     { get; set; } = new();
    public List<string>             Operations        { get; set; } = new();
    public List<SpOperationSnippet> OperationSnippets { get; set; } = new();
    public List<SpCteInfo>          Ctes              { get; set; } = new();
    public List<string>             TempTables        { get; set; } = new();
    public List<SpRelatedObject>    RelatedObjects    { get; set; } = new();

    public bool HasTransactions  { get; set; }
    public bool HasErrorHandling { get; set; }
    public bool HasDynamicSql    { get; set; }
    public bool HasCursors       { get; set; }
    public bool HasOutputParams  { get; set; }
    public bool HasReturnValue   { get; set; }
    public bool HasResultSet     { get; set; }

    public string? ErrorMessage  { get; set; }
}
