using Microsoft.Data.SqlClient;

namespace db_tools_be.Interfaces;

public interface IDbConnectionFactory
{
    /// <summary>Creates and returns an open SqlConnection for the given connection key.</summary>
    /// <exception cref="ArgumentException">Thrown when the key is not configured.</exception>
    SqlConnection Create(string connectionKey);

    IEnumerable<string> GetConnectionKeys();
}
