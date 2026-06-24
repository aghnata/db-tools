using db_tools_be.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace db_tools_be.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DatabaseController : ControllerBase
{
    private readonly IDbConnectionFactory _connectionFactory;

    public DatabaseController(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    [HttpGet("connection-keys")]
    public IActionResult GetConnectionKeys() =>
        Ok(_connectionFactory.GetConnectionKeys());
}
