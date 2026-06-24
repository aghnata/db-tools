using db_tools_be.Interfaces;
using db_tools_be.Models;
using db_tools_be.Services;
using NSubstitute;
using NUnit.Framework;

namespace db_tools_be.Tests.Services;

[TestFixture]
public class SpOptimizeServiceTests
{
    private IDbConnectionFactory _connectionFactory = null!;
    private IStaticAnalyzer _staticAnalyzer = null!;
    private IMissingIndexDetector _missingIndexDetector = null!;
    private ISpExecutor _spExecutor = null!;
    private SpOptimizeService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _connectionFactory    = Substitute.For<IDbConnectionFactory>();
        _staticAnalyzer       = Substitute.For<IStaticAnalyzer>();
        _missingIndexDetector = Substitute.For<IMissingIndexDetector>();
        _spExecutor           = Substitute.For<ISpExecutor>();

        _service = new SpOptimizeService(
            _connectionFactory,
            _staticAnalyzer,
            _missingIndexDetector,
            _spExecutor);
    }

    // ── GetParamsAsync ────────────────────────────────────────────────────────

    [Test]
    public async Task GetParamsAsync_DelegatesToSpExecutor()
    {
        var expected = new List<SpParamMeta> { new() { Name = "@Id", DataType = "int" } };
        _spExecutor.GetParamsAsync("prod", "dbo.MySp").Returns(expected);

        var result = await _service.GetParamsAsync("prod", "dbo.MySp");

        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public async Task GetParamsAsync_CallsExecutorExactlyOnce()
    {
        _spExecutor.GetParamsAsync(Arg.Any<string>(), Arg.Any<string>())
                   .Returns(new List<SpParamMeta>());

        await _service.GetParamsAsync("prod", "dbo.MySp");

        await _spExecutor.Received(1).GetParamsAsync("prod", "dbo.MySp");
    }

    [Test]
    public async Task GetParamsAsync_ForwardsConnectionKeyAndSpName()
    {
        _spExecutor.GetParamsAsync(Arg.Any<string>(), Arg.Any<string>())
                   .Returns(new List<SpParamMeta>());

        await _service.GetParamsAsync("staging", "dbo.AnotherSp");

        await _spExecutor.Received(1).GetParamsAsync("staging", "dbo.AnotherSp");
    }

    [Test]
    public async Task GetParamsAsync_ReturnsEmptyList_WhenExecutorReturnsEmpty()
    {
        _spExecutor.GetParamsAsync(Arg.Any<string>(), Arg.Any<string>())
                   .Returns(new List<SpParamMeta>());

        var result = await _service.GetParamsAsync("prod", "dbo.MySp");

        Assert.That(result, Is.Empty);
    }

    // ── RunSpAsync ────────────────────────────────────────────────────────────

    [Test]
    public async Task RunSpAsync_DelegatesToSpExecutor()
    {
        var request  = new SpRunRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        var expected = new SpRunResult { Success = true };
        _spExecutor.RunAsync(request).Returns(expected);

        var result = await _service.RunSpAsync(request);

        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public async Task RunSpAsync_CallsExecutorExactlyOnce()
    {
        var request = new SpRunRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        _spExecutor.RunAsync(request).Returns(new SpRunResult());

        await _service.RunSpAsync(request);

        await _spExecutor.Received(1).RunAsync(request);
    }

    [Test]
    public async Task RunSpAsync_ForwardsRequestObjectUnmodified()
    {
        var request = new SpRunRequest
        {
            ConnectionKey = "dev",
            SpName        = "dbo.TestSp",
            Parameters    = new Dictionary<string, string?> { { "@Id", "42" } }
        };
        _spExecutor.RunAsync(Arg.Any<SpRunRequest>()).Returns(new SpRunResult { Success = true });

        await _service.RunSpAsync(request);

        await _spExecutor.Received(1).RunAsync(request);
    }

    [Test]
    public async Task RunSpAsync_ReturnsFailed_WhenExecutorReturnsFailed()
    {
        var request  = new SpRunRequest { ConnectionKey = "prod", SpName = "dbo.MySp" };
        var expected = new SpRunResult { Success = false, ErrorMessage = "Execution failed" };
        _spExecutor.RunAsync(request).Returns(expected);

        var result = await _service.RunSpAsync(request);

        Assert.That(result.Success, Is.False);
        Assert.That(result.ErrorMessage, Is.EqualTo("Execution failed"));
    }
}
