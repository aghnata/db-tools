using db_tools_be.Models;

namespace db_tools_be.Interfaces;

public interface IStaticAnalyzer
{
    List<SpOptimizationIssue> Analyze(string definition);
}
