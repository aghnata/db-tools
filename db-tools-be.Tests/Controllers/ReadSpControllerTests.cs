using db_tools_be.Controllers;
using db_tools_be.Exceptions;
using db_tools_be.Interfaces;
using db_tools_be.Models;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace db_tools_be.Tests.Controllers;

[TestFixture]
public class ReadSpControllerTests
{
    private IReadSpService _service = null!;
    private ReadSpController _controller = null!;

    [SetUp]
    public void SetUp()
    {
        _service    = Substitute.For<IReadSpService>();
        _controller = new ReadSpController(_service);
    }

    // ── Validation ────────────────────────────────────────────────────────────

    [Test]
    public async Task Analyze_EmptyConnectionKey_ReturnsBadRequest()
    {
        var request = new ReadSpRequest { ConnectionKey = "", SpName = "dbo.MySp" };

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Analyze_WhitespaceConnectionKey_ReturnsBadRequest()
    {
        var request = new ReadSpRequest { ConnectionKey = "   ", SpName = "dbo.MySp" };

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Analyze_EmptySpName_ReturnsBadRequest()
    {
        var request = new ReadSpRequest { ConnectionKey = "prod", SpName = "" };

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Analyze_WhitespaceSpName_ReturnsBadRequest()
    {
        var request = new ReadSpRequest { ConnectionKey = "prod", SpName = "  " };

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Analyze_ValidationFails_DoesNotCallService()
    {
        var request = new ReadSpRequest { ConnectionKey = "", SpName = "" };

        await _controller.Analyze(request);

        await _service.DidNotReceive().ReadAsync(Arg.Any<ReadSpRequest>());
    }

    // ── Happy path ────────────────────────────────────────────────────────────

    [Test]
    public async Task Analyze_ValidRequest_ReturnsOkResult()
    {
        var request = new ReadSpRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        _service.ReadAsync(request).Returns(new ReadSpResult());

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
    }

    [Test]
    public async Task Analyze_ValidRequest_ReturnsServiceResult()
    {
        var request  = new ReadSpRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        var expected = new ReadSpResult { SpName = "dbo.MySp", Definition = "CREATE PROC..." };
        _service.ReadAsync(request).Returns(expected);

        var ok = (OkObjectResult)await _controller.Analyze(request);

        Assert.That(ok.Value, Is.EqualTo(expected));
    }

    [Test]
    public async Task Analyze_ValidRequest_CallsServiceOnce()
    {
        var request = new ReadSpRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        _service.ReadAsync(request).Returns(new ReadSpResult());

        await _controller.Analyze(request);

        await _service.Received(1).ReadAsync(request);
    }

    // ── Exception propagation ─────────────────────────────────────────────────

    [Test]
    public void Analyze_ServiceThrowsNotFoundException_PropagatesException()
    {
        var request = new ReadSpRequest { ConnectionKey = "prod", SpName = "dbo.Missing" };
        _service.ReadAsync(request).ThrowsAsync(new NotFoundException("SP not found"));

        Assert.ThrowsAsync<NotFoundException>(() => _controller.Analyze(request));
    }
}
