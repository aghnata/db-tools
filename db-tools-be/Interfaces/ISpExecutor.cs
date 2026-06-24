using db_tools_be.Models;

namespace db_tools_be.Interfaces;

public interface ISpExecutor
{
    Task<List<SpParamMeta>> GetParamsAsync(string connectionKey, string spName);
    Task<SpRunResult> RunAsync(SpRunRequest request);
}
