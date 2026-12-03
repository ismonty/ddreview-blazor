using System.Text.RegularExpressions;
using DDReview.Core.Updater;
using Xunit;

namespace DDReview.Tests;

public class PayCorImportScriptTests
{
    static string Sql() => ClientScripts.All.Single(x => x.Id == "021").ReadSql();

    static readonly string[] PayCorColumns =
    [
        "Employee Number", "Regular Hours", "Overtime Hours", "Hours Code", "Coded Hours", "Amount Code", "Coded Amount", "Deduction Code", "Deduction Amount",
        "Deduction Exception Rate", "Exception Department", "Exception Rate", "Rate Sequence", "Shift Premium", "Pay Number", "Pay Week", "Tax Frequency", "Gross Receipts",
        "Labor Codes Category1", "Labor Codes Code1", "Labor Codes Category2", "Labor Codes Code2", "Labor Codes Category3", "Labor Codes Code3",
        "Labor Codes Category4", "Labor Codes Code4", "Labor Codes Category5", "Labor Codes Code5", "Labor Codes Category6", "Labor Codes Code6",
    ];

    [Fact]
    public void Script_is_registered_last_and_embedded()
    {
        Assert.Equal("021", ClientScripts.All[^1].Id);
        Assert.Contains("fn_CustomReport_PayCorImport", Sql());
    }

    [Fact]
    public void Script_only_creates_its_own_function_and_table_and_changes_nothing_existing()
    {
        var sql = Sql();
        Assert.DoesNotContain("drop ", sql, StringComparison.OrdinalIgnoreCase);
        var targets = Regex.Matches(sql, @"ALTER\s+FUNCTION\s+dbo\.(\w+)", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["fn_CustomReport_PayCorImport"], targets);
        Assert.DoesNotMatch(new Regex(@"\b(update|delete)\s+dbo\.tbl", RegexOptions.IgnoreCase), sql);
        // the only table written to is the function's own table variable
        Assert.DoesNotMatch(new Regex(@"insert\s+(into\s+)?dbo\.", RegexOptions.IgnoreCase), sql);
    }

    [Fact]
    public void Function_returns_the_thirty_PayCor_columns_in_the_order_of_the_final_file()
    {
        var sql = Sql();
        var decl = sql[sql.IndexOf("RETURNS @table TABLE (\n    ItemID", StringComparison.Ordinal)..];
        decl = decl[..decl.IndexOf("\nAS\n", StringComparison.Ordinal)];
        var cols = Regex.Matches(decl, @"\[([^\]]+)\]").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(PayCorColumns, cols);
    }

    [Fact]
    public void Function_uses_the_expected_codes_and_sources()
    {
        var sql = Sql();
        foreach (var code in new[] { "'AB HRS'", "'OTT'", "'CTP'", "'CCT'", "'SVC'" }) Assert.Contains(code, sql);
        Assert.Contains("dbo.fn_TipsByEmployee(", sql);
        Assert.Contains("dbo.fn_LaborPayrollExportByDate3(", sql);
        Assert.Contains("dbo.tblPayrollExtraLines", sql);
        // service charge never goes through a second, negative CCT line here
        Assert.DoesNotContain("-SUM(SVC)", sql.Replace(" ", ""));
    }

    [Fact]
    public void Joins_between_tables_with_a_store_id_include_it_and_nothing_is_fixed_to_one_store()
    {
        var sql = Sql();
        foreach (Match m in Regex.Matches(sql, @"JOIN\s+(dbo\.tbl\w+|@\w+)\s+(\w+)\s+ON\s+([^\r\n]+)", RegexOptions.IgnoreCase))
            Assert.Contains("StoreID", m.Groups[3].Value);
        Assert.DoesNotContain("(13,", sql);
        Assert.DoesNotContain("TempTable", sql);
        Assert.DoesNotContain("STRING_SPLIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE OR ALTER", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Grant_procedure_lists_the_new_objects()
    {
        var grants = File.ReadAllText(Path.Combine(FindRepoRoot(), "sql", "004_client_grant_procedure.sql"));
        Assert.Contains("fn_CustomReport_PayCorImport", grants);
        Assert.Contains("tblPayrollExtraLines", grants);
    }

    static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "DDReview.slnx"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
