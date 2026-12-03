using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace DDReview.Payroll.Tips;

/// <summary>One hand-entered line of the PayCor import (dbo.tblPayrollExtraLines, script 021). Type is H (hours code), A (amount code) or D (deduction).</summary>
public sealed record ExtraLine(long PayrollId, char Type, string Code, decimal Amount, string? Department, string? Note, string? EmployeeName = null);

public sealed record ParsedExtraLines(IReadOnlyList<ExtraLine> Lines, IReadOnlyList<string> Errors);

/// <summary>
/// The lines the old Paycom conversion workbook took from its Source 3 and Source 4 tabs, kept per store and pay period end date so the PayCor import
/// function can include them. Saving replaces the whole period's lines.
/// </summary>
public sealed class PayrollExtraLinesService
{
    static readonly Regex CodeShape = new(@"^[A-Z0-9][A-Z0-9 _-]{0,19}$", RegexOptions.Compiled);
    /// <summary>Codes of the 11/15/2026 file: V and S are hours, these three are deductions, everything else is an amount.</summary>
    static readonly HashSet<string> HoursCodes = ["V", "S"];
    static readonly HashSet<string> DeductionCodes = ["UNIFORMPUR", "AD2", "ATR"];
    public const decimal MaxAmount = 99999.9999m;

    public static char InferType(string code) =>
        HoursCodes.Contains(code.Trim().ToUpperInvariant()) ? 'H' : DeductionCodes.Contains(code.Trim().ToUpperInvariant()) ? 'D' : 'A';

    /// <summary>Checks one line and returns it cleaned (code upper case, amount to four decimals), or the reason it is not acceptable.</summary>
    public static (ExtraLine? Line, string? Error) Clean(ExtraLine l)
    {
        if (l.PayrollId <= 0) return (null, "The employee number must be a positive number.");
        if (l.Type is not ('H' or 'A' or 'D')) return (null, "The line type must be hours, amount or deduction.");
        var code = (l.Code ?? "").Trim().ToUpperInvariant();
        if (!CodeShape.IsMatch(code)) return (null, $"The code '{l.Code}' is not valid (letters, digits, space, underscore or dash; up to 20 characters).");
        var amount = Math.Round(l.Amount, 4);
        if (amount == 0) return (null, $"The amount for {code} is zero.");
        if (Math.Abs(amount) > MaxAmount) return (null, $"The amount for {code} is too large.");
        var dept = string.IsNullOrWhiteSpace(l.Department) ? null : l.Department.Trim();
        if (dept is { Length: > 20 }) return (null, "The department is longer than 20 characters.");
        var note = string.IsNullOrWhiteSpace(l.Note) ? null : l.Note.Trim();
        if (note is { Length: > 200 }) return (null, "The note is longer than 200 characters.");
        return (l with { Code = code, Amount = amount, Department = dept, Note = note }, null);
    }

    /// <summary>
    /// Reads pasted rows (tab or comma separated): employee number, code, amount, and optionally the department. A first row that does not start with a number is
    /// treated as a header. The type comes from the code (see <see cref="InferType"/>) and can be changed afterwards.
    /// </summary>
    public static ParsedExtraLines Parse(string? text)
    {
        var lines = new List<ExtraLine>(); var errors = new List<string>();
        var n = 0;
        foreach (var raw in (text ?? "").Split('\n'))
        {
            n++;
            var row = raw.Trim('\r', ' ', '\t');
            if (row.Length == 0) continue;
            var f = row.Split(row.Contains('\t') ? '\t' : ',').Select(x => x.Trim().Trim('"')).ToArray();
            if (!long.TryParse(f[0], NumberStyles.None, CultureInfo.InvariantCulture, out var emp))
            {
                if (lines.Count == 0 && errors.Count == 0) continue; // header
                errors.Add($"Row {n}: '{f[0]}' is not an employee number."); continue;
            }
            if (f.Length < 3) { errors.Add($"Row {n}: needs an employee number, a code and an amount."); continue; }
            if (!decimal.TryParse(f[2], NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amt))
            { errors.Add($"Row {n}: '{f[2]}' is not an amount."); continue; }
            var (line, err) = Clean(new ExtraLine(emp, InferType(f[1]), f[1], amt, f.Length > 3 ? f[3] : null, null));
            if (line is null) errors.Add($"Row {n}: {err}"); else lines.Add(line);
        }
        return new ParsedExtraLines(lines, errors);
    }

    public static DateTime PeriodKey(DateOnly d) => d.ToDateTime(TimeOnly.MinValue);

    public async Task<IReadOnlyList<ExtraLine>> LoadAsync(string connectionString, IReadOnlySet<int> authorizedStoreIds, int storeId, DateOnly periodEnd, CancellationToken ct = default)
    {
        Require(authorizedStoreIds, storeId);
        await using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);
        return await ReadAsync(cn, storeId, "x.PeriodEndDate = @p", c => c.Parameters.Add("@p", SqlDbType.DateTime).Value = PeriodKey(periodEnd), ct);
    }

    /// <summary>The lines of the latest earlier pay period of the store, to use as a starting point (the date is returned too). Nothing is saved.</summary>
    public async Task<(DateOnly? Date, IReadOnlyList<ExtraLine> Lines)> PreviousAsync(string connectionString, IReadOnlySet<int> authorizedStoreIds, int storeId, DateOnly periodEnd, CancellationToken ct = default)
    {
        Require(authorizedStoreIds, storeId);
        await using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);
        DateTime? prev;
        await using (var c = new SqlCommand("select max(PeriodEndDate) from dbo.tblPayrollExtraLines where StoreID = @s and PeriodEndDate < @p", cn))
        {
            c.Parameters.Add("@s", SqlDbType.Int).Value = storeId;
            c.Parameters.Add("@p", SqlDbType.DateTime).Value = PeriodKey(periodEnd);
            var o = await c.ExecuteScalarAsync(ct);
            prev = o is DateTime d ? d : null;
        }
        if (prev is null) return (null, []);
        var lines = await ReadAsync(cn, storeId, "x.PeriodEndDate = @p", c => c.Parameters.Add("@p", SqlDbType.DateTime).Value = prev.Value, ct);
        return (DateOnly.FromDateTime(prev.Value), lines);
    }

    /// <summary>Replaces the store's lines for the period. Every line is checked first; one bad line saves nothing.</summary>
    public async Task SaveAsync(string connectionString, IReadOnlySet<int> authorizedStoreIds, int storeId, DateOnly periodEnd, IEnumerable<ExtraLine> lines, CancellationToken ct = default)
    {
        Require(authorizedStoreIds, storeId);
        var clean = new List<ExtraLine>();
        foreach (var l in lines)
        {
            var (ok, err) = Clean(l);
            if (ok is null) throw new ArgumentException(err);
            clean.Add(ok);
        }
        await using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        await using (var del = new SqlCommand("delete from dbo.tblPayrollExtraLines where StoreID = @s and PeriodEndDate = @p", cn, tx))
        {
            del.Parameters.Add("@s", SqlDbType.Int).Value = storeId;
            del.Parameters.Add("@p", SqlDbType.DateTime).Value = PeriodKey(periodEnd);
            await del.ExecuteNonQueryAsync(ct);
        }
        foreach (var l in clean)
        {
            await using var ins = new SqlCommand(@"insert dbo.tblPayrollExtraLines (StoreID, PeriodEndDate, PayrollID, LineType, Code, Amount, DepartmentCode, Note)
values (@s, @p, @e, @t, @c, @a, @d, @n)", cn, tx);
            ins.Parameters.Add("@s", SqlDbType.Int).Value = storeId;
            ins.Parameters.Add("@p", SqlDbType.DateTime).Value = PeriodKey(periodEnd);
            ins.Parameters.Add("@e", SqlDbType.BigInt).Value = l.PayrollId;
            ins.Parameters.Add("@t", SqlDbType.Char, 1).Value = l.Type.ToString();
            ins.Parameters.Add("@c", SqlDbType.VarChar, 20).Value = l.Code;
            var a = ins.Parameters.Add("@a", SqlDbType.Decimal); a.Precision = 9; a.Scale = 4; a.Value = l.Amount;
            ins.Parameters.Add("@d", SqlDbType.VarChar, 20).Value = (object?)l.Department ?? DBNull.Value;
            ins.Parameters.Add("@n", SqlDbType.VarChar, 200).Value = (object?)l.Note ?? DBNull.Value;
            await ins.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>Employee numbers that are not an employee of the store (the hand-made file had a wrong number on one line and a missing digit on another).</summary>
    public async Task<IReadOnlySet<long>> UnknownEmployeesAsync(string connectionString, IReadOnlySet<int> authorizedStoreIds, int storeId, IEnumerable<long> payrollIds, CancellationToken ct = default)
    {
        Require(authorizedStoreIds, storeId);
        var wanted = payrollIds.Distinct().ToList();
        var unknown = new HashSet<long>(wanted);
        if (wanted.Count == 0) return unknown;
        await using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);
        await using var c = new SqlCommand("select distinct PayrollID % 1000000000000000 from dbo.tblStaff where StoreID = @s and PayrollID <> 0", cn);
        c.Parameters.Add("@s", SqlDbType.Int).Value = storeId;
        await using var r = await c.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) unknown.Remove(Convert.ToInt64(r[0]));
        return unknown;
    }

    static async Task<IReadOnlyList<ExtraLine>> ReadAsync(SqlConnection cn, int storeId, string where, Action<SqlCommand> bind, CancellationToken ct)
    {
        var list = new List<ExtraLine>();
        await using var c = new SqlCommand($@"
select x.PayrollID, x.LineType, x.Code, x.Amount, x.DepartmentCode, x.Note,
       (select top 1 ltrim(rtrim(isnull(st.LastName, ''))) + ', ' + ltrim(rtrim(isnull(st.FirstName, '')))
        from dbo.tblStaff st where st.StoreID = x.StoreID and st.PayrollID % 1000000000000000 = x.PayrollID) as EmployeeName
from dbo.tblPayrollExtraLines x
where x.StoreID = @s and {where}
order by case x.LineType when 'H' then 1 when 'A' then 2 else 3 end, x.Code, x.PayrollID, x.PayrollExtraLineID", cn) { CommandTimeout = 60 };
        c.Parameters.Add("@s", SqlDbType.Int).Value = storeId;
        bind(c);
        await using var r = await c.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new ExtraLine(Convert.ToInt64(r[0]), Convert.ToString(r[1])![0], Convert.ToString(r[2])!, Convert.ToDecimal(r[3]),
                r.IsDBNull(4) ? null : Convert.ToString(r[4]), r.IsDBNull(5) ? null : Convert.ToString(r[5]), r.IsDBNull(6) ? null : Convert.ToString(r[6])));
        return list;
    }

    static void Require(IReadOnlySet<int> authorized, int storeId)
    {
        if (!authorized.Contains(storeId)) throw new UnauthorizedAccessException("You are not authorized for that store.");
    }
}
