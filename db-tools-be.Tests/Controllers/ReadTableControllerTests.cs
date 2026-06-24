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
public class ReadTableControllerTests
{
    private IReadTableService _service = null!;
    private ReadTableController _controller = null!;

    [SetUp]
    public void SetUp()
    {
        _service    = Substitute.For<IReadTableService>();
        _controller = new ReadTableController(_service);
    }

    // ── Analyze ───────────────────────────────────────────────────────────────

    [Test]
    public async Task Analyze_ValidRequest_ReturnsOkResult()
    {
        var request  = new ReadTableRequest { ConnectionKey = "prod", TableName = "dbo.Orders" };
        _service.ReadAsync(request).Returns(new ReadTableResult());

        var result = await _controller.Analyze(request);

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
    }

    [Test]
    public async Task Analyze_ValidRequest_ReturnsServiceResult()
    {
        var request  = new ReadTableRequest { ConnectionKey = "prod", TableName = "dbo.Orders" };
        var expected = new ReadTableResult { TableName = "Orders", SchemaName = "dbo" };
        _service.ReadAsync(request).Returns(expected);

        var ok = (OkObjectResult)await _controller.Analyze(request);

        Assert.That(ok.Value, Is.EqualTo(expected));
    }

    [Test]
    public async Task Analyze_ValidRequest_CallsServiceOnce()
    {
        var request = new ReadTableRequest { ConnectionKey = "prod", TableName = "dbo.Orders" };
        _service.ReadAsync(request).Returns(new ReadTableResult());

        await _controller.Analyze(request);

        await _service.Received(1).ReadAsync(request);
    }

    [Test]
    public void Analyze_ServiceThrowsNotFoundException_PropagatesException()
    {
        var request = new ReadTableRequest { ConnectionKey = "prod", TableName = "dbo.Missing" };
        _service.ReadAsync(request).ThrowsAsync(new NotFoundException("Table not found"));

        Assert.ThrowsAsync<NotFoundException>(() => _controller.Analyze(request));
    }

    // ── Suggestions ───────────────────────────────────────────────────────────

    [Test]
    public async Task Suggestions_SearchShorterThanThreeChars_ReturnsEmptyArrayWithoutCallingService()
    {
        var result = await _controller.Suggestions("prod", "ab");

        var ok = result as OkObjectResult;
        Assert.That(ok, Is.Not.Null);
        Assert.That(ok!.Value, Is.EqualTo(Array.Empty<string>()));
        await _service.DidNotReceive().GetSuggestionsAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public async Task Suggestions_EmptySearch_ReturnsEmptyArrayWithoutCallingService()
    {
        var result = await _controller.Suggestions("prod", "");

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
        await _service.DidNotReceive().GetSuggestionsAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public async Task Suggestions_WhitespaceSearch_ReturnsEmptyArrayWithoutCallingService()
    {
        var result = await _controller.Suggestions("prod", "  ");

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
        await _service.DidNotReceive().GetSuggestionsAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public async Task Suggestions_ExactlyThreeChars_CallsService()
    {
        _service.GetSuggestionsAsync("prod", "ord").Returns(new List<string>());

        await _controller.Suggestions("prod", "ord");

        await _service.Received(1).GetSuggestionsAsync("prod", "ord");
    }

    [Test]
    public async Task Suggestions_ValidSearch_ReturnsOkWithServiceResults()
    {
        var expected = new List<string> { "dbo.Orders", "dbo.OrderItems" };
        _service.GetSuggestionsAsync("prod", "ord").Returns(expected);

        var ok = (OkObjectResult)await _controller.Suggestions("prod", "ord");

        Assert.That(ok.Value, Is.EqualTo(expected));
    }

    [Test]
    public async Task Suggestions_ServiceReturnsEmpty_ReturnsOkWithEmptyList()
    {
        _service.GetSuggestionsAsync(Arg.Any<string>(), Arg.Any<string>())
                .Returns(new List<string>());

        var ok = (OkObjectResult)await _controller.Suggestions("prod", "xyz");

        Assert.That(ok.Value, Is.InstanceOf<List<string>>());
    }
}
