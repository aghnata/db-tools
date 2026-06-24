using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.AspNetCore.Mvc;

namespace db_tools_be.Controllers;

[ApiController]
[Route("api/read-sp")]
public class ReadSpController : ControllerBase
{
    private readonly IReadSpService _service;

    public ReadSpController(IReadSpService service)
    {
        _service = service;
    }

    [HttpPost("analyze")]
    public async Task<IActionResult> Analyze([FromBody] ReadSpRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ConnectionKey))
            return BadRequest(new { error = "ConnectionKey is required." });
        if (string.IsNullOrWhiteSpace(request.SpName))
            return BadRequest(new { error = "SpName is required." });

        var result = await _service.ReadAsync(request);
        return Ok(result);
    }
}
