using db_tools_be.Models;

namespace db_tools_be.Interfaces;

public interface IReadTableService
{
    Task<ReadTableResult> ReadAsync(ReadTableRequest request);
    Task<List<string>> GetSuggestionsAsync(string connectionKey, string search);
}
