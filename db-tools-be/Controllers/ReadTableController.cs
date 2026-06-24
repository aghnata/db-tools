using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.AspNetCore.Mvc;

namespace db_tools_be.Controllers;

[ApiController]
[Route("api/read-table")]
public class ReadTableController : ControllerBase
{
    private readonly IReadTableService _service;

    public ReadTableController(IReadTableService service) => _service = service;

    [HttpPost("analyze")]
    public async Task<IActionResult> Analyze([FromBody] ReadTableRequest request)
    {
        var result = await _service.ReadAsync(request);
        return Ok(result);
    }

    [HttpGet("suggestions")]
    public async Task<IActionResult> Suggestions([FromQuery] string connectionKey, [FromQuery] string search)
    {
        if (string.IsNullOrWhiteSpace(search) || search.Length < 3)
            return Ok(Array.Empty<string>());

        var results = await _service.GetSuggestionsAsync(connectionKey, search);
        return Ok(results);
    }
}
