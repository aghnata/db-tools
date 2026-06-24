using db_tools_be.Interfaces;
using Microsoft.Data.SqlClient;

namespace db_tools_be.Infrastructure;

public sealed class DbConnectionFactory : IDbConnectionFactory
{
    private readonly IConfiguration _configuration;

    public DbConnectionFactory(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public SqlConnection Create(string connectionKey)
    {
        var connStr = _configuration.GetConnectionString(connectionKey);
        if (string.IsNullOrWhiteSpace(connStr))
            throw new ArgumentException($"Connection string '{connectionKey}' is not configured.", nameof(connectionKey));

        var builder = new SqlConnectionStringBuilder(connStr)
        {
            ApplicationIntent = ApplicationIntent.ReadWrite
        };

        return new SqlConnection(builder.ConnectionString);
    }

    public IEnumerable<string> GetConnectionKeys() =>
        _configuration.GetSection("ConnectionStrings").GetChildren().Select(c => c.Key);
}
