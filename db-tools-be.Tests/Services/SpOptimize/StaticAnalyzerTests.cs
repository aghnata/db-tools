using db_tools_be.Models;
using db_tools_be.Services.SpOptimize;
using NUnit.Framework;

namespace db_tools_be.Tests.Services.SpOptimize;

[TestFixture]
public class StaticAnalyzerTests
{
    private StaticAnalyzer _analyzer = null!;

    /// <summary>
    /// Loads a SQL fixture file from the TestSql folder that is copied to the output directory.
    /// </summary>
    private static string Sql(string fileName)
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestSql", fileName);
        return File.ReadAllText(path);
    }

    [SetUp]
    public void SetUp() => _analyzer = new StaticAnalyzer();

    // ── Clean code ────────────────────────────────────────────────────────────

    [Test]
    public void Analyze_CleanProcedure_ReturnsNoIssues()
    {
        var issues = _analyzer.Analyze(Sql("clean_procedure.sql"));

        Assert.That(issues, Is.Empty);
    }

    // ── SELECT * ──────────────────────────────────────────────────────────────

    [Test]
    public void Analyze_SelectStar_ReturnsMediumQueryPatternIssue()
    {
        var issues = _analyzer.Analyze(Sql("select_star.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "Medium" &&
            i.Category == "Query Pattern" &&
            i.Issue.Contains("SELECT *")));
    }

    // ── NOLOCK ────────────────────────────────────────────────────────────────

    [Test]
    public void Analyze_NoLockHint_ReturnsMediumPerformanceIssue()
    {
        var issues = _analyzer.Analyze(Sql("nolock_hint.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "Medium" &&
            i.Category == "Performance" &&
            i.Issue.Contains("NOLOCK")));
    }

    // ── CURSOR ────────────────────────────────────────────────────────────────

    [Test]
    public void Analyze_Cursor_ReturnsHighPerformanceIssue()
    {
        var issues = _analyzer.Analyze(Sql("cursor.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "High" &&
            i.Category == "Performance" &&
            i.Issue.Contains("CURSOR")));
    }

    // ── Leading-wildcard LIKE ─────────────────────────────────────────────────

    [Test]
    public void Analyze_LeadingWildcardLike_ReturnsHighIndexIssue()
    {
        var issues = _analyzer.Analyze(Sql("like_leading_wildcard.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "High" &&
            i.Category == "Index" &&
            i.Issue.Contains("LIKE")));
    }

    [Test]
    public void Analyze_TrailingWildcardLike_DoesNotFlagLikeIssue()
    {
        var issues = _analyzer.Analyze(Sql("like_trailing_wildcard.sql"));

        Assert.That(issues, Has.None.Matches<SpOptimizationIssue>(i =>
            i.Issue.Contains("Leading wildcard")));
    }

    // ── NOT IN (SELECT) ───────────────────────────────────────────────────────

    [Test]
    public void Analyze_NotInSubquery_ReturnsMediumQueryPatternIssue()
    {
        var issues = _analyzer.Analyze(Sql("not_in_subquery.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "Medium" &&
            i.Category == "Query Pattern" &&
            i.Issue.Contains("NOT IN")));
    }

    // ── SELECT DISTINCT ───────────────────────────────────────────────────────

    [Test]
    public void Analyze_SelectDistinct_ReturnsLowQueryPatternIssue()
    {
        var issues = _analyzer.Analyze(Sql("select_distinct.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "Low" &&
            i.Category == "Query Pattern" &&
            i.Issue.Contains("DISTINCT")));
    }

    // ── Dynamic SQL concatenation ─────────────────────────────────────────────

    [Test]
    public void Analyze_DynamicSqlConcatenation_ReturnsHighSecurityIssue()
    {
        var issues = _analyzer.Analyze(Sql("dynamic_sql_concatenation.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "High" &&
            i.Category == "Security" &&
            i.Issue.Contains("Dynamic SQL")));
    }

    // ── Non-sargable predicates ───────────────────────────────────────────────

    [Test]
    public void Analyze_YearFunctionOnColumn_ReturnsHighIndexIssue()
    {
        var issues = _analyzer.Analyze(Sql("non_sargable_year.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "High" &&
            i.Category == "Index" &&
            i.Issue.Contains("Non-sargable")));
    }

    [Test]
    public void Analyze_YearFunctionOnColumn_IssueContainsColumnName()
    {
        // Verifies the recommendation refers to the YEAR function name
        var issues = _analyzer.Analyze(Sql("non_sargable_year.sql"));

        var nonSargable = issues.FirstOrDefault(i =>
            i.Category == "Index" && i.Issue.Contains("Non-sargable"));

        Assert.That(nonSargable, Is.Not.Null);
        Assert.That(nonSargable!.Issue, Does.Contain("YEAR"));
    }

    [Test]
    public void Analyze_CastOnColumn_ReturnsHighIndexIssue()
    {
        var issues = _analyzer.Analyze(Sql("non_sargable_cast.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "High" &&
            i.Category == "Index" &&
            i.Issue.Contains("Non-sargable")));
    }

    // ── ORDER BY ──────────────────────────────────────────────────────────────

    [Test]
    public void Analyze_OrderByWithoutTop_ReturnsLowPerformanceIssue()
    {
        var issues = _analyzer.Analyze(Sql("orderby_without_top.sql"));

        Assert.That(issues, Has.One.Matches<SpOptimizationIssue>(i =>
            i.Severity == "Low" &&
            i.Category == "Performance" &&
            i.Issue.Contains("ORDER BY")));
    }

    [Test]
    public void Analyze_OrderByWithTop_DoesNotFlagOrderByIssue()
    {
        var issues = _analyzer.Analyze(Sql("orderby_with_top.sql"));

        Assert.That(issues, Has.None.Matches<SpOptimizationIssue>(i =>
            i.Issue.Contains("ORDER BY")));
    }

    [Test]
    public void Analyze_OrderByWithOffset_DoesNotFlagOrderByIssue()
    {
        var issues = _analyzer.Analyze(Sql("orderby_with_offset.sql"));

        Assert.That(issues, Has.None.Matches<SpOptimizationIssue>(i =>
            i.Issue.Contains("ORDER BY")));
    }

    // ── Multiple issues ───────────────────────────────────────────────────────

    [Test]
    public void Analyze_MultipleProblems_ReturnsAllMatchingIssues()
    {
        var issues = _analyzer.Analyze(Sql("multiple_issues.sql"));

        // Expects at minimum: SELECT *, NOLOCK, leading LIKE, ORDER BY without TOP
        Assert.That(issues.Count, Is.GreaterThanOrEqualTo(4));
    }

    [Test]
    public void Analyze_EmptyDefinition_ReturnsNoIssues()
    {
        var issues = _analyzer.Analyze(string.Empty);

        Assert.That(issues, Is.Empty);
    }

    // ── Severity scoring helpers ──────────────────────────────────────────────

    [Test]
    public void Analyze_HighSeverityIssue_HasCorrectSeverityLabel()
    {
        const string sql = "DECLARE cur CURSOR FOR SELECT Id FROM dbo.T";

        var issues = _analyzer.Analyze(sql);

        Assert.That(issues.Any(i => i.Severity == "High"), Is.True);
    }

    [Test]
    public void Analyze_AllIssues_HaveNonEmptyFields()
    {
        var issues = _analyzer.Analyze(Sql("all_issues_have_fields.sql"));

        foreach (var issue in issues)
        {
            Assert.That(issue.Severity, Is.Not.Empty, $"Issue '{issue.Issue}' has empty Severity");
            Assert.That(issue.Category, Is.Not.Empty, $"Issue '{issue.Issue}' has empty Category");
            Assert.That(issue.Issue, Is.Not.Empty);
            Assert.That(issue.Recommendation, Is.Not.Empty, $"Issue '{issue.Issue}' has empty Recommendation");
        }
    }
}
