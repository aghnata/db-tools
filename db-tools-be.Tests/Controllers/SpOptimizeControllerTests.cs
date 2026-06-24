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
public class SpOptimizeControllerTests
{
    private ISpOptimizeService _service = null!;
    private SpOptimizeController _controller = null!;

    [SetUp]
    public void SetUp()
    {
        _service    = Substitute.For<ISpOptimizeService>();
        _controller = new SpOptimizeController(_service);
    }

    // ── Analyze ───────────────────────────────────────────────────────────────

    [Test]
    public async Task Analyze_EmptyConnectionKey_ReturnsBadRequest()
    {
        var request = new SpOptimizeRequest { ConnectionKey = "", SpName = "dbo.MySp" };

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Analyze_WhitespaceConnectionKey_ReturnsBadRequest()
    {
        var request = new SpOptimizeRequest { ConnectionKey = "  ", SpName = "dbo.MySp" };

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Analyze_EmptySpName_ReturnsBadRequest()
    {
        var request = new SpOptimizeRequest { ConnectionKey = "prod", SpName = "" };

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Analyze_ValidationFails_DoesNotCallService()
    {
        var request = new SpOptimizeRequest { ConnectionKey = "", SpName = "" };

        await _controller.Analyze(request);

        await _service.DidNotReceive().AnalyzeAsync(Arg.Any<SpOptimizeRequest>());
    }

    [Test]
    public async Task Analyze_ValidRequest_ReturnsOkResult()
    {
        var request  = new SpOptimizeRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        _service.AnalyzeAsync(request).Returns(new SpOptimizeResult { Score = 100 });

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
    }

    [Test]
    public async Task Analyze_ValidRequest_ReturnsServiceResult()
    {
        var request  = new SpOptimizeRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        var expected = new SpOptimizeResult { SpName = "dbo.MySp", Score = 85, IsOptimized = true };
        _service.AnalyzeAsync(request).Returns(expected);

        var ok = (OkObjectResult)await _controller.Analyze(request);

        Assert.That(ok.Value, Is.EqualTo(expected));
    }

    [Test]
    public void Analyze_ServiceThrowsNotFoundException_PropagatesException()
    {
        var request = new SpOptimizeRequest { ConnectionKey = "prod", SpName = "dbo.Missing" };
        _service.AnalyzeAsync(request).ThrowsAsync(new NotFoundException("SP not found"));

        Assert.ThrowsAsync<NotFoundException>(() => _controller.Analyze(request));
    }

    // ── GetParams ─────────────────────────────────────────────────────────────

    [Test]
    public async Task GetParams_EmptyConnectionKey_ReturnsBadRequest()
    {
        var result = await _controller.GetParams("", "dbo.MySp");

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task GetParams_WhitespaceConnectionKey_ReturnsBadRequest()
    {
        var result = await _controller.GetParams("  ", "dbo.MySp");

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task GetParams_EmptySpName_ReturnsBadRequest()
    {
        var result = await _controller.GetParams("prod", "");

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task GetParams_ValidationFails_DoesNotCallService()
    {
        await _controller.GetParams("", "");

        await _service.DidNotReceive().GetParamsAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public async Task GetParams_ValidRequest_ReturnsOkResult()
    {
        _service.GetParamsAsync("prod", "dbo.MySp").Returns(new List<SpParamMeta>());

        var result = await _controller.GetParams("prod", "dbo.MySp");

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
    }

    [Test]
    public async Task GetParams_ValidRequest_ReturnsParamList()
    {
        var expected = new List<SpParamMeta>
        {
            new() { Name = "@Id",   DataType = "int" },
            new() { Name = "@Name", DataType = "nvarchar" }
        };
        _service.GetParamsAsync("prod", "dbo.MySp").Returns(expected);

        var ok = (OkObjectResult)await _controller.GetParams("prod", "dbo.MySp");

        Assert.That(ok.Value, Is.EqualTo(expected));
    }

    // ── Run ───────────────────────────────────────────────────────────────────

    [Test]
    public async Task Run_EmptyConnectionKey_ReturnsBadRequest()
    {
        var request = new SpRunRequest { ConnectionKey = "", SpName = "dbo.MySp" };

        var result = await _controller.Run(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Run_EmptySpName_ReturnsBadRequest()
    {
        var request = new SpRunRequest { ConnectionKey = "prod", SpName = "" };

        var result = await _controller.Run(request);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task Run_ValidationFails_DoesNotCallService()
    {
        var request = new SpRunRequest { ConnectionKey = "", SpName = "" };

        await _controller.Run(request);

        await _service.DidNotReceive().RunSpAsync(Arg.Any<SpRunRequest>());
    }

    [Test]
    public async Task Run_SuccessfulRun_ReturnsOkWithResult()
    {
        var request  = new SpRunRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        var expected = new SpRunResult { Success = true, RowsAffected = 5 };
        _service.RunSpAsync(request).Returns(expected);

        var ok = (OkObjectResult)await _controller.Run(request);

        Assert.That(ok.Value, Is.EqualTo(expected));
    }

    [Test]
    public async Task Run_FailedRun_ReturnsBadRequestWithResult()
    {
        var request  = new SpRunRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        var expected = new SpRunResult { Success = false, ErrorMessage = "SP execution failed" };
        _service.RunSpAsync(request).Returns(expected);

        var bad = (BadRequestObjectResult)await _controller.Run(request);

        Assert.That(bad.Value, Is.EqualTo(expected));
    }

    [Test]
    public async Task Run_ValidRequest_CallsServiceOnce()
    {
        var request = new SpRunRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        _service.RunSpAsync(request).Returns(new SpRunResult { Success = true });

        await _controller.Run(request);

        await _service.Received(1).RunSpAsync(request);
    }
}
