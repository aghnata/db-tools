using db_tools_be.Controllers;
using db_tools_be.Interfaces;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NUnit.Framework;

namespace db_tools_be.Tests.Controllers;

[TestFixture]
public class DatabaseControllerTests
{
    private IDbConnectionFactory _factory = null!;
    private DatabaseController _controller = null!;

    [SetUp]
    public void SetUp()
    {
        _factory    = Substitute.For<IDbConnectionFactory>();
        _controller = new DatabaseController(_factory);
    }

    [Test]
    public void GetConnectionKeys_ReturnsOkResult()
    {
        _factory.GetConnectionKeys().Returns(new[] { "prod", "dev" });

        var result = _controller.GetConnectionKeys();

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
    }

    [Test]
    public void GetConnectionKeys_ReturnsExpectedKeys()
    {
        var keys = new[] { "prod", "dev" };
        _factory.GetConnectionKeys().Returns(keys);

        var ok = (OkObjectResult)_controller.GetConnectionKeys();

        Assert.That(ok.Value, Is.EqualTo(keys));
    }

    [Test]
    public void GetConnectionKeys_EmptyFactory_ReturnsEmptyCollection()
    {
        _factory.GetConnectionKeys().Returns(Array.Empty<string>());

        var ok = (OkObjectResult)_controller.GetConnectionKeys();

        Assert.That(ok.Value, Is.EqualTo(Array.Empty<string>()));
    }

    [Test]
    public void GetConnectionKeys_CallsFactoryOnce()
    {
        _factory.GetConnectionKeys().Returns(Array.Empty<string>());

        _controller.GetConnectionKeys();

        _factory.Received(1).GetConnectionKeys();
    }
}
