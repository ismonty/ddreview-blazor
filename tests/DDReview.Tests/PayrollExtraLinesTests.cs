using DDReview.Payroll.Tips;
using Xunit;

namespace DDReview.Tests;

public class PayrollExtraLinesTests
{
    [Theory]
    [InlineData("V", 'H')] [InlineData("s", 'H')] [InlineData("AD2", 'D')] [InlineData("atr", 'D')] [InlineData("UNIFORMPUR", 'D')]
    [InlineData("DCL", 'A')] [InlineData("TPO", 'A')] [InlineData("EVNGWKPREM", 'A')] [InlineData("NEWCODE", 'A')]
    public void Type_comes_from_the_code(string code, char type) => Assert.Equal(type, PayrollExtraLinesService.InferType(code));

    [Fact]
    public void Parse_reads_tab_and_comma_rows_skips_a_header_and_keeps_the_department()
    {
        var p = PayrollExtraLinesService.Parse("File #\tCode\tAmount\r\n99373\tTPO\t1583.11\t100\r\n14680,V,40\r\n\r\n99197\tATR\t-12.5\r\n");
        Assert.Empty(p.Errors);
        Assert.Equal(3, p.Lines.Count);
        Assert.Equal(new ExtraLine(99373, 'A', "TPO", 1583.11m, "100", null), p.Lines[0]);
        Assert.Equal('H', p.Lines[1].Type);
        Assert.Equal(40m, p.Lines[1].Amount);
        Assert.Equal(('D', -12.5m), (p.Lines[2].Type, p.Lines[2].Amount));
    }

    [Fact]
    public void Parse_reports_each_bad_row_with_its_row_number_and_keeps_the_good_ones()
    {
        var p = PayrollExtraLinesService.Parse("99373,DCL,1.03\nabc,DCL,2\n99374,DCL\n99375,DCL,x\n99376,DCL,0\n99377,bad!code,5");
        Assert.Single(p.Lines);
        Assert.Equal(5, p.Errors.Count);
        Assert.StartsWith("Row 2:", p.Errors[0]);
        Assert.StartsWith("Row 6:", p.Errors[4]);
    }

    [Fact]
    public void Clean_uppercases_the_code_rounds_the_amount_and_rejects_bad_lines()
    {
        var (ok, err) = PayrollExtraLinesService.Clean(new ExtraLine(5, 'A', " dcl ", 1.234567m, " 200 ", " "));
        Assert.Null(err);
        Assert.Equal(new ExtraLine(5, 'A', "DCL", 1.2346m, "200", null), ok);
        Assert.NotNull(PayrollExtraLinesService.Clean(new ExtraLine(0, 'A', "DCL", 1m, null, null)).Error);
        Assert.NotNull(PayrollExtraLinesService.Clean(new ExtraLine(1, 'X', "DCL", 1m, null, null)).Error);
        Assert.NotNull(PayrollExtraLinesService.Clean(new ExtraLine(1, 'A', "", 1m, null, null)).Error);
        Assert.NotNull(PayrollExtraLinesService.Clean(new ExtraLine(1, 'A', "DCL", 0m, null, null)).Error);
        Assert.NotNull(PayrollExtraLinesService.Clean(new ExtraLine(1, 'A', "DCL", 100000m, null, null)).Error);
        Assert.NotNull(PayrollExtraLinesService.Clean(new ExtraLine(1, 'A', "DCL", 1m, new string('9', 21), null)).Error);
    }

    [Fact]
    public async Task Another_stores_lines_cannot_be_read_or_saved()
    {
        var svc = new PayrollExtraLinesService();
        var none = new HashSet<int>();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.LoadAsync("x", none, 1, new DateOnly(2026, 11, 15)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.SaveAsync("x", none, 1, new DateOnly(2026, 11, 15), []));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.PreviousAsync("x", none, 1, new DateOnly(2026, 11, 15)));
    }

    [Fact]
    public async Task One_bad_line_stops_the_save_before_the_database_is_touched()
    {
        var svc = new PayrollExtraLinesService();
        await Assert.ThrowsAsync<ArgumentException>(() => svc.SaveAsync("not a connection string", new HashSet<int> { 1 }, 1, new DateOnly(2026, 11, 15),
            [new ExtraLine(5, 'A', "DCL", 1m, null, null), new ExtraLine(5, 'A', "DCL", 0m, null, null)]));
    }
}
