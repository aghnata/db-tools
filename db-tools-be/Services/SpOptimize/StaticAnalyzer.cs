using System.Text.RegularExpressions;
using db_tools_be.Interfaces;
using db_tools_be.Models;

namespace db_tools_be.Services.SpOptimize;

public sealed class StaticAnalyzer : IStaticAnalyzer
{
    public List<SpOptimizationIssue> Analyze(string definition)
    {
        var issues = new List<SpOptimizationIssue>();
        var text = definition;

        // ── SELECT * ──────────────────────────────────────────────────────
        var selectStarFull = Regex.Match(text, @"\bSELECT\s+\*\s+FROM\s+([\w\.\[\]]+)", RegexOptions.IgnoreCase);
        if (selectStarFull.Success || Regex.IsMatch(text, @"\bSELECT\s+\*", RegexOptions.IgnoreCase))
        {
            var tbl = selectStarFull.Success ? selectStarFull.Groups[1].Value : "dbo.TableName";
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Medium",
                Category = "Query Pattern",
                Issue = "SELECT * usage detected",
                Recommendation = "Specify only the columns you need. SELECT * causes unnecessary I/O, breaks column-level indexing, and breaks callers when columns are added or removed.",
                CodeSnippet = SnippetAround(text, @"\bSELECT\s+\*"),
                SuggestionCorrectCode = SuggestSelectStar(tbl)
            });
        }

        // ── NOLOCK / READ UNCOMMITTED ─────────────────────────────────────
        var nolockFull = Regex.Match(text, @"(?:FROM|JOIN)\s+([\w\.\[\]]+)(?:\s+\w+)?\s+WITH\s*\(\s*NOLOCK\s*\)", RegexOptions.IgnoreCase);
        if (nolockFull.Success)
        {
            // Escalate to High only when a financial/pricing column name appears on the
            // SAME logical statement line as the NOLOCK table — not just anywhere in the SP.
            // This avoids false positives when financial columns exist elsewhere but the
            // NOLOCK tables are purely reference/lookup tables.
            var financialKeywords = new[] { "price", "amount", "commission", "revenue", "payment", "balance", "fee", "cost" };
            var nolockLineMatches = Regex.Matches(text,
                @"(?:FROM|JOIN)\s+[\w\.\[\]]+(?:\s+\w+)?\s+WITH\s*\(\s*NOLOCK\s*\)[^\r\n]*",
                RegexOptions.IgnoreCase);
            bool hasFinancialOnNolockLine = nolockLineMatches.Cast<Match>()
                .Any(m => financialKeywords.Any(k =>
                    m.Value.Contains(k, StringComparison.OrdinalIgnoreCase)));

            issues.Add(new SpOptimizationIssue
            {
                Severity = hasFinancialOnNolockLine ? "High" : "Medium",
                Category = "Performance",
                Issue = hasFinancialOnNolockLine
                    ? "NOLOCK hint detected on table with financial/pricing columns — dirty read risk"
                    : "NOLOCK / READ UNCOMMITTED hint detected",
                Recommendation = hasFinancialOnNolockLine
                    ? "WITH(NOLOCK) can return uncommitted (dirty) reads. Financial columns such as Amount, Commission, and Price on this table may return incorrect totals. " +
                      "Use READ COMMITTED SNAPSHOT ISOLATION (RCSI) instead — non-blocking without dirty reads."
                    : "NOLOCK can return dirty, phantom, or duplicate rows. Use READ COMMITTED SNAPSHOT (RCSI) at the database level instead for non-blocking reads without dirty reads.",
                CodeSnippet = SnippetAround(text, @"\bNOLOCK\b"),
                SuggestionCorrectCode = SuggestNolock(nolockFull.Groups[1].Value)
            });
        }
        else if (Regex.IsMatch(text, @"\bNOLOCK\b|\bREAD\s+UNCOMMITTED\b", RegexOptions.IgnoreCase))
        {
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Medium",
                Category = "Performance",
                Issue = "NOLOCK / READ UNCOMMITTED hint detected",
                Recommendation = "NOLOCK can return dirty, phantom, or duplicate rows. Use READ COMMITTED SNAPSHOT (RCSI) at the database level instead for non-blocking reads without dirty reads.",
                CodeSnippet = SnippetAround(text, @"\bNOLOCK\b|\bREAD\s+UNCOMMITTED\b"),
                SuggestionCorrectCode = SuggestNolock(null)
            });
        }

        // ── Non-sargable functions ─────────────────────────────────────────
        // Require fn() to appear DIRECTLY after WHERE / AND / OR (with optional opening
        // parentheses for grouped predicates like WHERE (fn(...) = ...)). This prevents
        // false positives from CAST/CONVERT used in SELECT lists, SET statements, CATCH
        // blocks, or any other non-predicate position.
        //
        // We iterate ALL matches per function (not just the first) so that:
        //   - a catch-all OR occurrence (ISNULL(@param,'')='' OR ...) can be skipped, AND
        //   - a genuine column-wrapping occurrence later in the SP is still reported.
        foreach (var (fn, recommendation) in NonSargableFunctions)
        {
            var pattern = $@"(?:\bWHERE\b|\bAND\b|\bOR\b)\s*\(*\s*\b({fn})\s*\(";
            var fnMatches = Regex.Matches(text, pattern, RegexOptions.IgnoreCase);
            if (fnMatches.Count == 0) continue;

            bool reported = false;
            foreach (Match fnMatch in fnMatches)
            {
                if (reported) break;   // one issue per function is enough

                int fnStart = fnMatch.Groups[1].Index;
                int snipS = Math.Max(0, fnStart - 60);
                int snipE = Math.Min(text.Length, fnStart + fn.Length + 80);
                var snippet = Regex.Replace(text[snipS..snipE].Trim(), @"\s+", " ");

                // Extract the relevant argument to check whether it's a column or a @parameter.
                // CONVERT(type, col) — the column is the 2nd argument.
                // All others          — the column is the 1st argument.
                var argPattern = fn.Equals("CONVERT", StringComparison.OrdinalIgnoreCase)
                    ? $@"\bCONVERT\s*\([^,]+,\s*([\w\.\[\]]+)"
                    : $@"\b{fn}\s*\(\s*([\w\.\[\]]+)";
                var argMatch = Regex.Match(snippet, argPattern, RegexOptions.IgnoreCase);
                var predicateArg = argMatch.Success ? argMatch.Groups[1].Value : string.Empty;

                // Skip if the function wraps a @parameter — not a non-sargable index issue.
                if (predicateArg.StartsWith("@", StringComparison.Ordinal)) continue;

                // Skip ISNULL/COALESCE if THIS specific match is the catch-all OR pattern:
                //   ISNULL(@param, '') = '' OR col = @param
                // That is reported separately with the OPTION (RECOMPILE) recommendation.
                // Only skip when the wrapped argument is a @param (checked above handles most
                // cases; this guard catches edge cases where arg extraction misses the @).
                if (fn.Equals("ISNULL", StringComparison.OrdinalIgnoreCase) ||
                    fn.Equals("COALESCE", StringComparison.OrdinalIgnoreCase))
                {
                    int ctxStart = Math.Max(0, fnStart - 10);
                    int ctxEnd = Math.Min(text.Length, fnStart + 120);
                    var ctx = text[ctxStart..ctxEnd];
                    bool isCatchAll = Regex.IsMatch(ctx,
                        @"\(?\s*ISNULL\s*\(\s*@\w+\s*,\s*N?''\s*\)\s*=\s*N?''\s*OR",
                        RegexOptions.IgnoreCase);
                    if (isCatchAll) continue;   // skip this occurrence, try the next match
                }

                issues.Add(new SpOptimizationIssue
                {
                    Severity = "High",
                    Category = "Index",
                    Issue = $"Non-sargable predicate: {fn}() wrapping a column in WHERE clause",
                    Recommendation = recommendation,
                    CodeSnippet = snippet,
                    SuggestionCorrectCode = SuggestNonSargable(fn, snippet)
                });
                reported = true;
            }
        }

        // ── LIKE leading wildcard ──────────────────────────────────────────
        var likeMatch = Regex.Match(text, @"(\w+)\s+LIKE\s+'%", RegexOptions.IgnoreCase);
        if (likeMatch.Success)
        {
            issues.Add(new SpOptimizationIssue
            {
                Severity = "High",
                Category = "Index",
                Issue = "Leading wildcard LIKE '%...' detected",
                Recommendation = "LIKE '%value' cannot use a standard B-tree index and causes a full table scan. Consider a Full-Text index (CONTAINS/FREETEXT) or restructure the search so the wildcard is trailing: LIKE 'value%'.",
                CodeSnippet = SnippetAround(text, @"LIKE\s+'%"),
                SuggestionCorrectCode = SuggestLike(likeMatch.Groups[1].Value)
            });
        }

        // ── CURSOR ────────────────────────────────────────────────────────
        var cursorMatch = Regex.Match(text, @"DECLARE\s+(\w+)\s+CURSOR", RegexOptions.IgnoreCase);
        if (cursorMatch.Success)
        {
            var updateMatch = Regex.Match(text, @"UPDATE\s+([\w\.\[\]]+)", RegexOptions.IgnoreCase);
            var targetTable = updateMatch.Success ? updateMatch.Groups[1].Value : "dbo.TargetTable";
            issues.Add(new SpOptimizationIssue
            {
                Severity = "High",
                Category = "Performance",
                Issue = "CURSOR detected",
                Recommendation = "Cursors process rows one at a time and are extremely slow on large datasets. Replace with set-based operations: UPDATE/INSERT with a JOIN, or use a window function (ROW_NUMBER, LAG, LEAD) to process sequences.",
                CodeSnippet = SnippetAround(text, @"\bDECLARE\s+\w+\s+CURSOR\b"),
                SuggestionCorrectCode = SuggestCursor(cursorMatch.Groups[1].Value, targetTable)
            });
        }

        // ── NOT IN (SELECT) ───────────────────────────────────────────────
        var notInMatch = Regex.Match(text,
            @"(\w+)\s+NOT\s+IN\s*\(\s*SELECT\s+\S+\s+FROM\s+([\w\.\[\]]+)",
            RegexOptions.IgnoreCase);
        if (notInMatch.Success)
        {
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Medium",
                Category = "Query Pattern",
                Issue = "NOT IN (SELECT ...) detected",
                Recommendation = "NOT IN behaves unexpectedly when the subquery contains NULLs (returns no rows). Use NOT EXISTS instead — it is NULL-safe, often better optimized, and more clearly expresses intent.",
                CodeSnippet = SnippetAround(text, @"\bNOT\s+IN\s*\(\s*SELECT\b"),
                SuggestionCorrectCode = SuggestNotIn(notInMatch.Groups[1].Value, notInMatch.Groups[2].Value)
            });
        }

        // ── Correlated subquery ───────────────────────────────────────────
        if (Regex.IsMatch(text,
            @"\bSELECT\b[^;]*\(\s*SELECT\b[^)]+\bWHERE\b[^)]+\b\w+\.\w+\s*=\s*\w+\.\w+",
            RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var aggMatch = Regex.Match(text, @"\(\s*SELECT\s+(SUM|COUNT|MAX|MIN|AVG)\s*\(([^)]+)\)\s+FROM\s+([\w\.\[\]]+)", RegexOptions.IgnoreCase);
            var aggFn = aggMatch.Success ? aggMatch.Groups[1].Value : "SUM";
            var aggCol = aggMatch.Success ? aggMatch.Groups[2].Value.Trim() : "amount";
            var subTable = aggMatch.Success ? aggMatch.Groups[3].Value : "dbo.DetailTable";
            var outerMatch = Regex.Match(text, @"FROM\s+([\w\.\[\]]+)\s+\w+\s+WHERE", RegexOptions.IgnoreCase);
            var outerTable = outerMatch.Success ? outerMatch.Groups[1].Value : "dbo.MainTable";
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Medium",
                Category = "Query Pattern",
                Issue = "Possible correlated subquery in SELECT list (N+1 pattern)",
                Recommendation = "Correlated subqueries in the SELECT list execute once per outer row. Replace with a LEFT JOIN or a window function (e.g., SUM(...) OVER (PARTITION BY ...)).",
                CodeSnippet = null,
                SuggestionCorrectCode = SuggestCorrelatedSubquery(aggFn, aggCol, outerTable, subTable)
            });
        }

        // ── SELECT DISTINCT ───────────────────────────────────────────────
        if (Regex.IsMatch(text, @"\bSELECT\s+DISTINCT\b", RegexOptions.IgnoreCase))
        {
            var colsMatch = Regex.Match(text, @"\bSELECT\s+DISTINCT\s+([\w\s,\.]+?)\s+FROM\s+([\w\.\[\]]+)", RegexOptions.IgnoreCase);
            var cols = colsMatch.Success ? colsMatch.Groups[1].Value.Trim() : "col1, col2";
            var tbl = colsMatch.Success ? colsMatch.Groups[2].Value.Trim() : "dbo.TableName";
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Low",
                Category = "Query Pattern",
                Issue = "SELECT DISTINCT detected",
                Recommendation = "DISTINCT adds a sort/hash operation to remove duplicates. Investigate whether duplicates stem from a bad JOIN (e.g., missing a unique join key). If duplicates are expected, consider GROUP BY or EXISTS instead.",
                CodeSnippet = SnippetAround(text, @"\bSELECT\s+DISTINCT\b"),
                SuggestionCorrectCode = SuggestDistinct(cols, tbl)
            });
        }

        // ── Dynamic SQL concatenation ─────────────────────────────────────
        var dynSqlMatch = Regex.Match(text, @"(@\w+)\s*\+\s*'[^']*'|'[^']*'\s*\+\s*(@\w+)", RegexOptions.IgnoreCase);
        if (dynSqlMatch.Success)
        {
            var param = dynSqlMatch.Groups[1].Value.Length > 0
                ? dynSqlMatch.Groups[1].Value
                : dynSqlMatch.Groups[2].Value;
            issues.Add(new SpOptimizationIssue
            {
                Severity = "High",
                Category = "Security",
                Issue = "Dynamic SQL string concatenation detected",
                Recommendation = "Concatenating user input into SQL strings is a SQL injection risk. Use sp_executesql with strongly-typed parameters instead of string concatenation.",
                CodeSnippet = SnippetAround(text, @"@\w+\s*\+\s*'"),
                SuggestionCorrectCode = SuggestDynamicSql(param)
            });
        }

        // ── No schema prefix ──────────────────────────────────────────────
        var fromNoSchema = Regex.Matches(text,
            @"(?:FROM|JOIN)\s+(?!\[?(?:dbo|sys|INFORMATION_SCHEMA)\b)\[?(\w+)\]?\s+(?:WHERE|ON|SET|,|$|\s+\w+\s*$)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);
        if (fromNoSchema.Count > 0)
        {
            var tableName = fromNoSchema[0].Groups[1].Value;
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Low",
                Category = "Performance",
                Issue = "Table referenced without schema prefix",
                Recommendation = "Always prefix table names with their schema (e.g., dbo.TableName). Without a schema prefix, SQL Server must resolve the object for each user, preventing plan reuse and adding overhead.",
                CodeSnippet = null,
                SuggestionCorrectCode = SuggestSchemaPrefix(tableName)
            });
        }

        // ── ORDER BY without TOP / OFFSET ─────────────────────────────────
        var orderByMatch = Regex.Match(text,
            @"\bORDER\s+BY\s+([\w\.\[\], ]+?)(?:\s*;|\s*$|\s+(?:FOR|UNION|EXCEPT|INTERSECT))",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);
        if (orderByMatch.Success
            && !Regex.IsMatch(text, @"\bTOP\b|\bOFFSET\b|\bFETCH\b", RegexOptions.IgnoreCase))
        {
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Low",
                Category = "Performance",
                Issue = "ORDER BY without TOP / OFFSET FETCH",
                Recommendation = "Sorting without limiting rows forces the engine to sort the entire result set. If sorting is only needed for presentation, move it to the application layer. If a specific order is required, ensure the query has a matching index.",
                CodeSnippet = SnippetAround(text, @"\bORDER\s+BY\b"),
                SuggestionCorrectCode = SuggestOrderBy(orderByMatch.Groups[1].Value.Trim())
            });
        }

        // ── Catch-all OR parameter pattern ────────────────────────────────
        // ISNULL(@param, '') = '' OR col = @param  is the classic optional-filter
        // anti-pattern. SQL Server compiles one plan that is often suboptimal for
        // both the NULL and non-NULL cases.
        // The pattern allows for:
        //   - a leading ( before ISNULL  e.g. AND (ISNULL(@p,'')='' OR col=@p)
        //   - newlines between OR and the column (RegexOptions.Singleline)
        //   - both = '' and = N'' sentinel variants
        var catchAllMatches = Regex.Matches(text,
            @"\(?\s*ISNULL\s*\(\s*(@\w+)\s*,\s*N?''\s*\)\s*=\s*N?''\s*OR\s+[\w\.\[\]]+\s*=\s*@\w+",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (catchAllMatches.Count > 0)
        {
            var paramNames = catchAllMatches
                .Select(m => m.Groups[1].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            issues.Add(new SpOptimizationIssue
            {
                Severity = "High",
                Category = "Query Pattern",
                Issue = $"Catch-all OR parameter pattern detected ({string.Join(", ", paramNames)}) — add OPTION (RECOMPILE)",
                Recommendation = "ISNULL(@param, '') = '' OR col = @param is the optional-filter anti-pattern. SQL Server compiles a single plan that is often suboptimal for both the NULL and non-NULL cases. " +
                                       "Add OPTION (RECOMPILE) to force a fresh, parameter-aware plan per execution. For high-frequency SPs consider splitting into separate code paths instead.",
                CodeSnippet = Regex.Replace(catchAllMatches[0].Value.Trim(), @"\s+", " "),
                SuggestionCorrectCode = SuggestCatchAllOr(paramNames.First())
            });
        }

        // ── CASE expression inside WHERE predicate ─────────────────────────
        // col = CASE WHEN @param IS NULL THEN @default ELSE @param END confuses
        // the optimizer and prevents effective index use.
        var caseInWhereMatches = Regex.Matches(text,
            @"(?:\bWHERE\b|\bAND\b|\bOR\b)\s*\(?[\w\.\[\]]+\s*=\s*CASE\s+WHEN",
            RegexOptions.IgnoreCase);
        if (caseInWhereMatches.Count > 0)
        {
            var snippet = Regex.Replace(caseInWhereMatches[0].Value.Trim(), @"\s+", " ");
            issues.Add(new SpOptimizationIssue
            {
                Severity = "High",
                Category = "Index",
                Issue = "CASE expression inside WHERE predicate",
                Recommendation = "A CASE expression used as a comparison value in WHERE confuses the query optimizer and can prevent index seeks. " +
                                       "Replace with ISNULL(@param, @default) when the intent is to fall back to a default value.",
                CodeSnippet = snippet,
                SuggestionCorrectCode =
                    """
                    -- Before (optimizer-unfriendly):
                    WHERE col = CASE WHEN @Version IS NULL THEN @maxversion ELSE @Version END

                    -- After (clean and optimizer-friendly):
                    WHERE col = ISNULL(@Version, @maxversion)
                    """
            });
        }

        // ── Duplicate / near-identical table variable declarations ─────────
        // Detects two or more DECLARE @x TABLE blocks whose opening column lists
        // are structurally similar (>= 60 % shared column names).
        var tableVarDecls = Regex.Matches(text,
            @"DECLARE\s+(@\w+)\s+TABLE\s*\(([\s\S]+?)\)\s*(?=\r?\n\s*(?:DECLARE|INSERT|SELECT|IF|BEGIN|END|DELETE|--|\z))",
            RegexOptions.IgnoreCase);
        if (tableVarDecls.Count >= 2)
        {
            // Extract column names from each declaration block
            static List<string> ExtractColNames(string block) =>
                Regex.Matches(block, @"^\s*\[?(\w+)\]?\s+\w", RegexOptions.Multiline)
                     .Select(m => m.Groups[1].Value.ToUpperInvariant())
                     .ToList();

            var decls = tableVarDecls.Cast<Match>()
                .Select(m => (Name: m.Groups[1].Value, Cols: ExtractColNames(m.Groups[2].Value)))
                .ToList();

            bool duplicateFound = false;
            for (int i = 0; i < decls.Count - 1 && !duplicateFound; i++)
            {
                for (int j = i + 1; j < decls.Count && !duplicateFound; j++)
                {
                    var shared = decls[i].Cols.Intersect(decls[j].Cols).Count();
                    var total = Math.Max(decls[i].Cols.Count, decls[j].Cols.Count);
                    if (total > 4 && (double)shared / total >= 0.6)
                    {
                        duplicateFound = true;
                        issues.Add(new SpOptimizationIssue
                        {
                            Severity = "High",
                            Category = "Table Variables",
                            Issue = $"Near-duplicate table variable declarations: {decls[i].Name} and {decls[j].Name} share {shared}/{total} columns",
                            Recommendation = "Declaring two table variables with nearly identical schemas and copying data between them wastes memory and CPU. " +
                                                   "Consolidate into a single table variable that contains all required columns and populate it directly from the source query.",
                            CodeSnippet = $"DECLARE {decls[i].Name} TABLE (...) and DECLARE {decls[j].Name} TABLE (...) share {shared} of {total} columns",
                            SuggestionCorrectCode = SuggestConsolidateTableVars(decls[i].Name, decls[j].Name)
                        });
                    }
                }
            }
        }

        // ── Unnecessary DELETE on table variables ──────────────────────────
        // Table variables are automatically scoped and destroyed at end of batch.
        // Explicit DELETEs add overhead with no benefit.
        var tableVarNames = Regex.Matches(text, @"DECLARE\s+(@\w+)\s+TABLE", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value)
            .ToList();
        var unnecessaryDeletes = tableVarNames
            .Where(name => Regex.IsMatch(text, $@"\bDELETE\s+FROM\s+{Regex.Escape(name)}\b", RegexOptions.IgnoreCase))
            .ToList();
        if (unnecessaryDeletes.Count > 0)
        {
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Medium",
                Category = "Table Variables",
                Issue = $"Unnecessary DELETE on table variable(s): {string.Join(", ", unnecessaryDeletes)}",
                Recommendation = "Table variables are automatically destroyed when they go out of scope at the end of the batch or stored procedure. " +
                                       "Explicit DELETE statements add overhead — lock acquisition and log writes — with no benefit. Remove them.",
                CodeSnippet = string.Join("\n", unnecessaryDeletes.Select(n => $"DELETE FROM {n}")),
                SuggestionCorrectCode =
                    $"""
                    -- Remove these lines — table variables clean up automatically:
                    {string.Join("\n", unnecessaryDeletes.Select(n => $"-- DELETE FROM {n}  <-- remove"))}
                    """
            });
        }

        // ── ISNULL / COALESCE wrapping a column inside an aggregate ────────
        // MAX(ISNULL(col, 0)) prevents the engine from using an index on col.
        // Move the null-handling outside the aggregate instead.
        var aggWithIsnull = Regex.Match(text,
            @"\b(MAX|MIN)\s*\(\s*(ISNULL|COALESCE)\s*\(\s*([\w\.\[\]]+)\s*,",
            RegexOptions.IgnoreCase);
        if (aggWithIsnull.Success)
        {
            var aggFnName = aggWithIsnull.Groups[1].Value.ToUpperInvariant();
            var wrapFnName = aggWithIsnull.Groups[2].Value.ToUpperInvariant();
            var colName = aggWithIsnull.Groups[3].Value;
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Medium",
                Category = "Index",
                Issue = $"{wrapFnName}() wrapping a column inside {aggFnName}() prevents index use",
                Recommendation = $"{wrapFnName}(col, ...) inside {aggFnName}() prevents SQL Server from using an index on that column. " +
                                       "Move the NULL-handling outside the aggregate so the column stays bare inside the function.",
                CodeSnippet = Regex.Replace(aggWithIsnull.Value.Trim(), @"\s+", " ") + ", ...)",
                SuggestionCorrectCode = SuggestAggWithIsnull(aggFnName, wrapFnName, colName)
            });
        }

        // ── Near-identical INSERT…SELECT blocks (code duplication) ─────────
        // Two or more INSERT INTO @var SELECT … blocks that share > 60 % of their
        // column tokens are a maintenance risk and a sign the IF/ELSE branches
        // could be collapsed into one query with OPTION (RECOMPILE).
        var insertBlocks = Regex.Matches(text,
            @"INSERT\s+INTO\s+@\w+\s*\r?\n?\s*SELECT\s+([\s\S]+?)\s+FROM\s+[\w\.\[\]]+",
            RegexOptions.IgnoreCase);
        if (insertBlocks.Count >= 2)
        {
            static List<string> ColTokens(string selectList) =>
                Regex.Matches(selectList, @"\b([A-Za-z_]\w*)\b")
                     .Select(m => m.Groups[1].Value.ToUpperInvariant())
                     .Where(t => !new[] { "AS", "FROM", "SELECT", "WITH", "NOLOCK", "NULL", "CAST", "CONVERT" }.Contains(t))
                     .Distinct()
                     .ToList();

            var blocks = insertBlocks.Cast<Match>()
                .Select(m => ColTokens(m.Groups[1].Value))
                .ToList();

            bool dupFound = false;
            for (int i = 0; i < blocks.Count - 1 && !dupFound; i++)
            {
                for (int j = i + 1; j < blocks.Count && !dupFound; j++)
                {
                    var shared = blocks[i].Intersect(blocks[j]).Count();
                    var total = Math.Max(blocks[i].Count, blocks[j].Count);
                    if (total > 5 && (double)shared / total >= 0.6)
                    {
                        dupFound = true;
                        issues.Add(new SpOptimizationIssue
                        {
                            Severity = "Medium",
                            Category = "Code Duplication",
                            Issue = $"Near-identical INSERT…SELECT blocks detected ({shared}/{total} shared column tokens)",
                            Recommendation = "Two or more INSERT…SELECT statements share over 60 % of their column list, differing only in their WHERE clause. " +
                                                   "This inflates the procedure and creates a maintenance burden. Consolidate into a single INSERT…SELECT and add OPTION (RECOMPILE) to let the optimizer pick the right plan per execution.",
                            CodeSnippet = $"INSERT block {i + 1} and INSERT block {j + 1} share {shared} of {total} column tokens",
                            SuggestionCorrectCode =
                                """
                                -- Consolidate the two INSERT blocks into one:
                                INSERT INTO @tableVar
                                SELECT <shared column list>
                                FROM   SourceTable RR WITH(NOLOCK)
                                WHERE  AgencyId = @AgencyId
                                  AND  (@MGReservationNo IS NULL OR OriginalReservationNumber = @MGReservationNo)
                                  AND  RR.Version = ISNULL(@Version, @maxversion)
                                OPTION (RECOMPILE);   -- forces an optimal plan per execution
                                """
                        });
                    }
                }
            }
        }

        // ── Scalar lookups for static reference / master data ──────────────
        // SELECT @id = Id FROM MasterData.X WHERE [Name] = 'literal'
        // fetches values that almost never change and wastes a round-trip per call.
        var staticLookups = Regex.Matches(text,
            @"SELECT\s+@\w+\s*=\s*\w+\s+FROM\s+[\w\.\[\]]+\s+(?:WITH\s*\(NOLOCK\)\s+)?WHERE\s+\[?(?:Name|Code|Type)\]?\s*=\s*'[^']+'",
            RegexOptions.IgnoreCase);
        if (staticLookups.Count > 0)
        {
            var examples = staticLookups.Cast<Match>()
                .Take(2)
                .Select(m => Regex.Replace(m.Value.Trim(), @"\s+", " "))
                .ToList();
            issues.Add(new SpOptimizationIssue
            {
                Severity = "Low",
                Category = "Performance",
                Issue = $"{staticLookups.Count} scalar lookup(s) for static reference data detected",
                Recommendation = "Queries like SELECT @id = Id FROM MasterData.X WHERE [Name] = 'Y' retrieve values that almost never change. " +
                                       "Consider hardcoding the known IDs (with a comment referencing the lookup) or reading them from a dedicated config/cache table once at application startup.",
                CodeSnippet = string.Join("\n", examples),
                SuggestionCorrectCode =
                    """
                    -- Option 1: hardcode if the value is stable (add a comment for traceability)
                    DECLARE @DocumentTypeId INT = 3;  -- MasterData.DocumentType WHERE Name = 'Agency'
                    DECLARE @FileTypeId     INT = 7;  -- MasterData.FileType     WHERE Name = 'Voucher'

                    -- Option 2: read once at startup into an in-memory cache / config table
                    -- and JOIN to it rather than issuing scalar SELECTs per SP call.
                    """
            });
        }

        // ── SP001: Scalar assigned from table variable (non-deterministic) ──
        // SELECT @id = col FROM @tableVar silently picks an arbitrary row when
        // the table variable contains more than one row. All downstream queries
        // that use @id as a filter key will then operate on one row only —
        // wrong results with no error raised.
        var scalarFromTableVar = Regex.Matches(text,
            @"SELECT\s+@(\w+)\s*=\s*\w+\s+FROM\s+@(\w+)",
            RegexOptions.IgnoreCase);
        if (scalarFromTableVar.Count > 0)
        {
            var scalarVar = scalarFromTableVar[0].Groups[1].Value;
            var sourceVar = scalarFromTableVar[0].Groups[2].Value;
 
            // Count downstream uses of the scalar to show blast radius in the message.
            // Subtract 1 to exclude the assignment line itself.
            var downstreamUses = Regex.Matches(text,
                    $@"@{Regex.Escape(scalarVar)}\b",
                    RegexOptions.IgnoreCase).Count - 1;
 
            issues.Add(new SpOptimizationIssue
            {
                Severity  = "Critical",
                Category  = "Correctness",
                Issue     = $"Scalar @{scalarVar} assigned from table variable @{sourceVar} " +
                            $"— non-deterministic when multiple rows exist " +
                            $"({downstreamUses} downstream use(s) affected)",
                Recommendation =
                    $"SELECT @{scalarVar} = col FROM @{sourceVar} picks an arbitrary row " +
                    $"when @{sourceVar} contains more than one row. " +
                    $"All {downstreamUses} downstream queries filtering on @{scalarVar} " +
                    "silently operate on one row only — no error is raised. " +
                    "Use a set-based JOIN between the table variable and dependent tables " +
                    "instead of extracting a scalar ID.",
                CodeSnippet = Regex.Replace(scalarFromTableVar[0].Value.Trim(), @"\s+", " "),
                SuggestionCorrectCode =
                    $"""
                    -- Before (non-deterministic — picks last row when @{sourceVar} has multiple rows):
                    SELECT @{scalarVar} = Id FROM @{sourceVar}
 
                    -- After (set-based JOIN — operates on ALL rows correctly):
                    INSERT INTO @respricing
                    SELECT tv.Id, SUM(rpd.SellingB2BPrice) AS GrossPrice
                    FROM   @{sourceVar} tv
                    JOIN   Reservation.ReservationPricingDetails rpd
                               ON rpd.ReservationId = tv.Id
                    GROUP  BY tv.Id
 
                    -- Then join directly in the final SELECT instead of filtering by scalar:
                    FROM  @{sourceVar} tv
                    JOIN  @respricing  rp ON rp.ReservationId = tv.Id
                    """
            });
        }

        // ── Table variable used in FROM/JOIN — no statistics, optimizer assumes 1 row ──
        // SQL Server never collects statistics for table variables. The optimizer
        // always estimates exactly 1 row regardless of actual cardinality, which
        // leads to wrong join order, nested-loop plans, and severe slowdowns as
        // row counts grow.
        //
        // Fix vs original code:
        //   1. Alias made truly optional — (?:\s+(?:AS\s+)?\w+)?
        //      Original required a word token after the optional AS, so table vars
        //      at end-of-line or without an alias were silently missed.
        //   2. Distinct is case-insensitive — StringComparer.OrdinalIgnoreCase
        //      Original .Distinct() is case-sensitive; @Reservationv4 and
        //      @reservationv4 would both appear in the list.
        var tableVarInJoin = Regex.Matches(text,
            @"(?:FROM|JOIN)\s+(@\w+)(?:\s+(?:AS\s+)?\w+)?",
            RegexOptions.IgnoreCase);
        var declaredTableVars = Regex.Matches(text,
                @"DECLARE\s+(@\w+)\s+TABLE",
                RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tableVarsInJoins = tableVarInJoin
            .Select(m => m.Groups[1].Value)
            .Where(v => declaredTableVars.Contains(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)   // fix 2: case-insensitive dedup
            .ToList();
        if (tableVarsInJoins.Count > 0)
        {
            issues.Add(new SpOptimizationIssue
            {
                Severity  = "High",
                Category  = "Performance",
                Issue     = $"Table variable(s) {string.Join(", ", tableVarsInJoins)} used in FROM/JOIN " +
                            "— no statistics, optimizer always estimates 1 row",
                Recommendation =
                    "SQL Server never collects statistics for table variables and always estimates 1 row " +
                    "regardless of actual size. This causes the optimizer to choose nested-loop plans " +
                    "and wrong join orders, which degrade severely as row counts grow. " +
                    "Replace table variables that participate in JOINs with #temp tables — " +
                    "temp tables have statistics and support indexes on join keys.",
                CodeSnippet = string.Join(", ", tableVarsInJoins),
                SuggestionCorrectCode =
                    """
                    -- Before (no statistics — optimizer always guesses 1 row):
                    DECLARE @Reservationv4 TABLE (Id uniqueidentifier NOT NULL, ...)
 
                    -- After (temp table — statistics collected, index on join key):
                    CREATE TABLE #Reservationv4
                    (
                        Id    uniqueidentifier NOT NULL,
                        -- ... remaining columns ...
                    );
                    CREATE CLUSTERED INDEX CIX_#Reservationv4_Id ON #Reservationv4 (Id);
 
                    -- Populate exactly as before, then JOIN normally.
                    -- Clean up at the end of the SP:
                    DROP TABLE IF EXISTS #Reservationv4;
 
                    -- Note: #temp tables are session-scoped — no collision between
                    -- concurrent SP calls.
                    """
            });
        }

        return issues;
    }

    // ── Suggestion builders ────────────────────────────────────────────────

    private static string SuggestCatchAllOr(string param) =>
        $"""
        -- Before (catch-all OR — single suboptimal plan for all cases):
        WHERE AgencyId = @AgencyId
          AND (ISNULL({param}, '') = '' OR col = {param})

        -- After — Option 1: add OPTION (RECOMPILE) for a fresh plan each call:
        WHERE AgencyId = @AgencyId
          AND (ISNULL({param}, '') = '' OR col = {param})
        OPTION (RECOMPILE);

        -- After — Option 2: split into separate IF branches (best for high-frequency SPs):
        IF {param} IS NULL
            SELECT ... FROM ... WHERE AgencyId = @AgencyId;
        ELSE
            SELECT ... FROM ... WHERE AgencyId = @AgencyId AND col = {param};
        """;

    private static string SuggestConsolidateTableVars(string nameA, string nameB) =>
        $"""
        -- Before: two near-identical table variables with an intermediate copy:
        DECLARE {nameA} TABLE ( /* ~30 columns */ )
        DECLARE {nameB} TABLE ( /* same 30 columns + a few extra */ )

        INSERT INTO {nameA} SELECT ... FROM SourceTable
        INSERT INTO {nameB} SELECT t.*, extra1, extra2 FROM {nameA} t JOIN ...

        -- After: one table variable with all columns, populated directly:
        DECLARE {nameB} TABLE ( /* all columns from both declarations */ )

        INSERT INTO {nameB}
        SELECT t.*, extra1, extra2
        FROM   SourceTable t
        JOIN   ExtraTable  e ON e.Id = t.Id
        -- Eliminates the intermediate INSERT copy entirely.
        """;

    private static string SuggestAggWithIsnull(string aggFn, string wrapFn, string col) =>
        $"""
        -- Before ({wrapFn} inside {aggFn} prevents index use on {col}):
        DECLARE @result TINYINT = (SELECT {aggFn}({wrapFn}({col}, 0)) FROM ...)

        -- After (move the NULL-handling outside — {col} stays bare inside {aggFn}):
        DECLARE @result TINYINT = ISNULL((SELECT {aggFn}({col}) FROM ...), 0)
        """;

    private static string SuggestSelectStar(string table) =>
        $"""
        -- Replace SELECT * with an explicit column list for {table}:
        SELECT col1, col2, col3          -- list only the columns you actually need
        FROM   {table}
        WHERE  ...;
        """;

    private static string SuggestNolock(string? table)
    {
        var tbl = table ?? "dbo.YourTable";
        return
            $"""
            -- Enable RCSI on the database once (run as DBA, not per query):
            ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON;

            -- Then remove WITH (NOLOCK) — reads are non-blocking under RCSI:
            SELECT col1, col2
            FROM   {tbl}       -- no WITH (NOLOCK) needed
            WHERE  ...;
            """;
    }

    private static string SuggestNonSargable(string fn, string? snippet)
    {
        // Extract the actual column name from the matched snippet.
        // CONVERT(type, col) — column is the 2nd argument.
        // All other functions — column is the 1st argument.
        string col = "col";
        if (snippet is not null)
        {
            var argPattern = fn.Equals("CONVERT", StringComparison.OrdinalIgnoreCase)
                ? @"\bCONVERT\s*\([^,]+,\s*([\w\.\[\]]+)"
                : $@"\b{fn}\s*\(\s*([\w\.\[\]]+)";
            var m = Regex.Match(snippet, argPattern, RegexOptions.IgnoreCase);
            if (m.Success) col = m.Groups[1].Value;
        }

        return fn.ToUpperInvariant() switch
        {
            "YEAR" =>
                $"""
                -- Before (non-sargable):
                WHERE YEAR({col}) = @year

                -- After (sargable date range — index on {col} can be used):
                WHERE {col} >= DATEFROMPARTS(@year, 1, 1)
                  AND {col} <  DATEFROMPARTS(@year + 1, 1, 1)
                """,

            "MONTH" =>
                $"""
                -- Before (non-sargable):
                WHERE MONTH({col}) = @month

                -- After (sargable range — also supply @year to keep it tight):
                WHERE {col} >= DATEFROMPARTS(@year, @month, 1)
                  AND {col} <  DATEADD(MONTH, 1, DATEFROMPARTS(@year, @month, 1))
                """,

            "DAY" =>
                $"""
                -- Before (non-sargable):
                WHERE DAY({col}) = @day

                -- After (sargable range):
                WHERE {col} >= DATEFROMPARTS(@year, @month, @day)
                  AND {col} <  DATEADD(DAY, 1, DATEFROMPARTS(@year, @month, @day))
                """,

            "DATEPART" =>
                $"""
                -- Before (non-sargable):
                WHERE DATEPART(HOUR, {col}) = @hour

                -- After (sargable — shift the constant, leave {col} bare):
                WHERE {col} >= DATEADD(HOUR, @hour,     CAST(CAST({col} AS date) AS datetime2))
                  AND {col} <  DATEADD(HOUR, @hour + 1, CAST(CAST({col} AS date) AS datetime2))
                """,

            "CONVERT" =>
                $"""
                -- Before (non-sargable):
                WHERE CONVERT(DATE, {col}) = @date

                -- After (sargable — cast the constant, keep {col} bare):
                WHERE {col} >= @date
                  AND {col} <  DATEADD(DAY, 1, @date)
                """,

            "CAST" =>
                $"""
                -- Before (non-sargable):
                WHERE CAST({col} AS <target_type>) = @value

                -- After (cast the parameter instead of the column):
                WHERE {col} = CAST(@value AS <original_type_of_{col}>)
                """,

            "ISNULL" =>
                $"""
                -- Before (non-sargable):
                WHERE ISNULL({col}, 0) = @value

                -- After (sargable OR-rewrite):
                WHERE ({col} = @value OR ({col} IS NULL AND @value = 0))
                """,

            "COALESCE" =>
                $"""
                -- Before (non-sargable):
                WHERE COALESCE({col}, fallback_col) = @value

                -- After (sargable OR-rewrite):
                WHERE ({col} = @value OR ({col} IS NULL AND fallback_col = @value))
                """,

            "LTRIM" =>
                $"""
                -- Before (non-sargable):
                WHERE LTRIM({col}) = @value

                -- One-time data fix so the column stays clean:
                UPDATE dbo.YourTable SET {col} = LTRIM({col}) WHERE {col} <> LTRIM({col});
                ALTER  TABLE dbo.YourTable ADD CONSTRAINT CK_{col}_NoLeadingSpace
                    CHECK ({col} = LTRIM({col}));

                -- After the fix, compare the bare column:
                WHERE {col} = @value
                """,

            "RTRIM" =>
                $"""
                -- Before (non-sargable):
                WHERE RTRIM({col}) = @value

                -- One-time data fix so the column stays clean:
                UPDATE dbo.YourTable SET {col} = RTRIM({col}) WHERE {col} <> RTRIM({col});
                ALTER  TABLE dbo.YourTable ADD CONSTRAINT CK_{col}_NoTrailingSpace
                    CHECK ({col} = RTRIM({col}));

                -- After the fix, compare the bare column:
                WHERE {col} = @value
                """,

            "UPPER" =>
                $"""
                -- Before (non-sargable):
                WHERE UPPER({col}) = UPPER(@value)

                -- Option 1: change {col} to a case-insensitive collation (one-time DBA step):
                ALTER TABLE dbo.YourTable
                    ALTER COLUMN {col} NVARCHAR(256) COLLATE Latin1_General_CI_AS NOT NULL;
                -- Then:
                WHERE {col} = @value

                -- Option 2: normalise {col} to lower-case at insert/update time.
                """,

            "LOWER" =>
                $"""
                -- Before (non-sargable):
                WHERE LOWER({col}) = LOWER(@value)

                -- Option 1: change {col} to a case-insensitive collation (one-time DBA step):
                ALTER TABLE dbo.YourTable
                    ALTER COLUMN {col} NVARCHAR(256) COLLATE Latin1_General_CI_AS NOT NULL;
                -- Then:
                WHERE {col} = @value

                -- Option 2: normalise {col} to lower-case at insert/update time.
                """,

            _ =>
                $"""
                -- Remove the {fn}() wrapper so SQL Server can use the index on {col}:
                WHERE {col} = @value     -- bare column comparison
                """
        };
    }

    private static string SuggestLike(string col) =>
        $"""
        -- Before (non-sargable — full scan):
        WHERE {col} LIKE '%' + @search + '%'

        -- Option 1: trailing wildcard only (uses index seek on {col}):
        WHERE {col} LIKE @prefix + '%'

        -- Option 2: Full-Text search (arbitrary substring, requires FT index on {col}):
        WHERE CONTAINS({col}, @search)
        """;

    private static string SuggestCursor(string cursorName, string targetTable) =>
        $"""
        -- Remove cursor {cursorName} — replace with a set-based UPDATE:
        UPDATE t
        SET    t.col = src.new_value
        FROM   {targetTable}  t
        JOIN   dbo.SourceTable src ON t.id = src.id
        WHERE  ...;

        -- Or use a window function for ordered / sequential logic:
        SELECT id,
               col,
               LAG(col)  OVER (PARTITION BY group_col ORDER BY seq_col) AS prev_col,
               LEAD(col) OVER (PARTITION BY group_col ORDER BY seq_col) AS next_col
        FROM   {targetTable};
        """;

    private static string SuggestNotIn(string col, string subTable) =>
        $"""
        -- Before (NULL-unsafe):
        WHERE {col} NOT IN (SELECT fk FROM {subTable})

        -- After (NULL-safe NOT EXISTS):
        WHERE NOT EXISTS (
            SELECT 1
            FROM   {subTable} o
            WHERE  o.fk = t.{col}
        )
        """;

    private static string SuggestCorrelatedSubquery(string aggFn, string aggCol, string outerTable, string subTable) =>
        $"""
        -- Replace correlated subquery with a LEFT JOIN aggregate:
        SELECT t.id,
               t.col,
               agg.result
        FROM   {outerTable} t
        LEFT JOIN (
            SELECT fk_col,
                   {aggFn}({aggCol}) AS result
            FROM   {subTable}
            GROUP  BY fk_col
        ) agg ON agg.fk_col = t.id;

        -- Or use a window function if aggregating over the same rowset:
        SELECT id, col,
               {aggFn}({aggCol}) OVER (PARTITION BY group_col) AS result
        FROM   {subTable};
        """;

    private static string SuggestDistinct(string cols, string table) =>
        $"""
        -- Before: SELECT DISTINCT {cols} FROM {table}

        -- Option 1: fix the JOIN so duplicates don't arise
        SELECT {cols}
        FROM   {table} t
        JOIN   dbo.OtherTable o ON o.fk = t.pk AND o.is_active = 1;  -- tighten join key

        -- Option 2: use EXISTS (when you only need to check existence)
        SELECT {cols}
        FROM   {table} t
        WHERE  EXISTS (SELECT 1 FROM dbo.OtherTable o WHERE o.fk = t.pk);

        -- Option 3: GROUP BY (when duplicates are intentional)
        SELECT {cols}, COUNT(*) AS occurrences
        FROM   {table}
        GROUP  BY {cols};
        """;

    private static string SuggestDynamicSql(string param) =>
        $"""
        -- Before (SQL injection risk):
        SET @sql = N'SELECT ... WHERE col = ' + {param};
        EXEC (@sql);

        -- After (safe — pass {param} as a typed sp_executesql parameter):
        DECLARE @sql NVARCHAR(MAX) =
            N'SELECT col1, col2 FROM dbo.TableName WHERE col = @p';

        EXEC sp_executesql @sql,
                           N'@p NVARCHAR(256)',   -- match the actual data type of col
                           @p = {param};
        """;

    private static string SuggestSchemaPrefix(string table) =>
        $"""
        -- Before (no schema — SQL Server must resolve per user, plan cache misses):
        FROM {table}

        -- After (explicit schema prefix — stable plan reuse):
        FROM dbo.{table}

        -- Apply dbo. (or the correct schema) to every table reference in this SP.
        """;

    private static string SuggestOrderBy(string orderCols) =>
        $"""
        -- Before: ORDER BY {orderCols}  (sorts entire result set, no row limit)

        -- Option 1: limit rows with TOP:
        SELECT TOP (100) col1, col2
        FROM   dbo.TableName
        ORDER  BY {orderCols};

        -- Option 2: paginate with OFFSET / FETCH:
        SELECT col1, col2
        FROM   dbo.TableName
        ORDER  BY {orderCols}
        OFFSET  (@pageNumber - 1) * @pageSize ROWS
        FETCH NEXT @pageSize ROWS ONLY;

        -- Option 3: remove ORDER BY and let the application layer sort.
        """;

    // ── Non-sargable function table ────────────────────────────────────────

    private static readonly (string Function, string Recommendation)[] NonSargableFunctions =
    [
        ("YEAR",
            "YEAR(col) = @year prevents index seeks. Replace with a range: " +
            "WHERE col >= DATEFROMPARTS(@year, 1, 1) AND col < DATEFROMPARTS(@year + 1, 1, 1)."),
        ("MONTH",
            "MONTH(col) = @m prevents index seeks. Replace with a range: " +
            "WHERE col >= DATEFROMPARTS(@year, @m, 1) AND col < DATEADD(MONTH, 1, DATEFROMPARTS(@year, @m, 1))."),
        ("DAY",
            "DAY(col) = @d prevents index seeks. Filter on a full date range instead of extracting the day component."),
        ("DATEPART",
            "DATEPART(..., col) prevents index seeks. Replace with an explicit date range predicate that does not wrap the indexed column."),
        ("CONVERT",
            "CONVERT(type, col) in WHERE prevents index seeks. " +
            "Store the column in the target type, use a persisted computed column, or restructure the filter so the column is bare."),
        ("CAST",
            "CAST(col AS type) in WHERE prevents index seeks. " +
            "Store the column in the target type, use a persisted computed column, or cast the constant instead: WHERE col = CAST(@param AS original_type)."),
        ("ISNULL",
            "ISNULL(col, replacement) prevents index seeks. " +
            "Rewrite as: WHERE (col = @value OR (col IS NULL AND @value = replacement)) or store a sentinel value in the column to avoid NULLs."),
        ("COALESCE",
            "COALESCE(col, ...) prevents index seeks. " +
            "Rewrite as separate OR predicates or restructure to keep the indexed column bare on one side of the comparison."),
        ("LTRIM",
            "LTRIM(col) prevents index seeks. Fix leading spaces at data-entry time rather than at query time. " +
            "Alternatively, use a full-text index with CONTAINS/FREETEXT for pattern searches."),
        ("RTRIM",
            "RTRIM(col) prevents index seeks. Fix trailing spaces at data-entry time rather than at query time. " +
            "Consider using CHAR/VARCHAR with exact length or a CHECK constraint to keep data clean."),
        ("UPPER",
            "UPPER(col) prevents index seeks. Use a case-insensitive collation (e.g., Latin1_General_CI_AS) on the column " +
            "or store values in a normalised case so the column can be compared directly without wrapping."),
        ("LOWER",
            "LOWER(col) prevents index seeks. Use a case-insensitive collation (e.g., Latin1_General_CI_AS) on the column " +
            "or store values in a normalised case so the column can be compared directly without wrapping."),
    ];

    // ── Utilities ──────────────────────────────────────────────────────────

    private static string? SnippetAround(string text, string pattern)
    {
        var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        int start = Math.Max(0, m.Index - 60);
        int end = Math.Min(text.Length, m.Index + m.Length + 80);
        var raw = text[start..end].Trim();

        return Regex.Replace(raw, @"\s+", " ");
    }
}