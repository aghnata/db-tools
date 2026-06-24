using db_tools_be.Models;

namespace db_tools_be.Interfaces;

public interface ISpOptimizeService
{
    Task<SpOptimizeResult> AnalyzeAsync(SpOptimizeRequest request);
    Task<List<SpParamMeta>> GetParamsAsync(string connectionKey, string spName);
    Task<SpRunResult> RunSpAsync(SpRunRequest request);
}
