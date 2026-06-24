using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.AspNetCore.Mvc;

namespace db_tools_be.Controllers;

[ApiController]
[Route("api/sp-optimize")]
public class SpOptimizeController : ControllerBase
{
    private readonly ISpOptimizeService _service;

    public SpOptimizeController(ISpOptimizeService service)
    {
        _service = service;
    }

    [HttpPost("analyze")]
    public async Task<IActionResult> Analyze([FromBody] SpOptimizeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ConnectionKey))
            return BadRequest(new { error = "ConnectionKey is required." });
        if (string.IsNullOrWhiteSpace(request.SpName))
            return BadRequest(new { error = "SpName is required." });

        var result = await _service.AnalyzeAsync(request);
        return Ok(result);
    }

    [HttpGet("params")]
    public async Task<IActionResult> GetParams(
        [FromQuery] string connectionKey, [FromQuery] string spName)
    {
        if (string.IsNullOrWhiteSpace(connectionKey))
            return BadRequest(new { error = "connectionKey is required." });
        if (string.IsNullOrWhiteSpace(spName))
            return BadRequest(new { error = "spName is required." });

        var paramList = await _service.GetParamsAsync(connectionKey, spName);
        return Ok(paramList);
    }

    [HttpPost("run")]
    public async Task<IActionResult> Run([FromBody] SpRunRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ConnectionKey))
            return BadRequest(new { error = "ConnectionKey is required." });
        if (string.IsNullOrWhiteSpace(request.SpName))
            return BadRequest(new { error = "SpName is required." });

        var result = await _service.RunSpAsync(request);
        return result.Success ? Ok(result) : BadRequest(result);
    }
}
