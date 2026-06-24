using db_tools_be.Models;

namespace db_tools_be.Interfaces;

public interface IReadSpService
{
    Task<ReadSpResult> ReadAsync(ReadSpRequest request);
}
