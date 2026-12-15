namespace db_tools_be.Models;

public class ConnectionKeyInfo
{
    public string Key    { get; set; } = string.Empty;
    public string DbType { get; set; } = string.Empty; // "SqlServer" | "MySQL"
}
