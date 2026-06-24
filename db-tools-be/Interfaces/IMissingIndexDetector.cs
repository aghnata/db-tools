using db_tools_be.Models;
using Microsoft.Data.SqlClient;

namespace db_tools_be.Interfaces;

public interface IMissingIndexDetector
{
    Task<List<MissingIndexRecommendation>> GetFromDmvAsync(SqlConnection conn, string definition);
    Task<List<MissingIndexRecommendation>> GetFromExecutionPlanAsync(SqlConnection conn, string spName, string schema);
}
