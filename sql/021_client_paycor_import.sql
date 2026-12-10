-- Run on each CLIENT database (or let Database Updater do it). Safe to run again (it ALTERs or CREATEs). Nothing existing is changed.
-- Adds the PayCor import file for the Angus Barn tip-law payroll, so the end user no longer pastes files into a spreadsheet:
--   dbo.tblPayrollExtraLines
--       Pay and deduction lines the system cannot work out and that were typed or pasted by hand each period (the Source 3 and Source 4 tabs of the
--       Paycom conversion workbook): DCL, EVNGWKPREM, TPO, SVCTP, COM (amount lines), V, S (hours lines), UNIFORMPUR, AD2, ATR (deduction lines).
--   dbo.fn_CustomReport_PayCorImport(@StoreIDList, @StartingDate, @EndingDate)
--       The whole import file, with the 30 PayCor columns in the order of the final file (only nine are ever filled):
--         AB HRS   regular hours, one line per row of fn_LaborPayrollExportByDate3 (what the ADP hours file EPI..SPR holds), department and rate on the line
--         OTT      overtime hours, summed by employee, department and rate, at the base rate (the same lines the hand-made file has)
--         CTP, CCT, SVC   from dbo.fn_TipsByEmployee (script 020), one line per employee and payroll department, rounded to the cent.
--                  The hand-made file takes the service charge out of CCT with a second, negative CCT line; fn_TipsByEmployee keeps the service charge
--                  out of CCT to begin with, so that offsetting line is not needed and the net per employee is the same.
--         extra lines from dbo.tblPayrollExtraLines whose PeriodEndDate is the ending date
-- Needs script 020 and the old payroll function fn_LaborPayrollExportByDate3, which Access also uses. Needs no features above compatibility level 110.
-- Every join between tables that have a StoreID includes the StoreID.
-- Untested against a live database when written: compare one pay period with the hand-made file (the 11/15/2026 period is the first test case).
set nocount on;
GO
IF OBJECT_ID(N'dbo.tblPayrollExtraLines', N'U') IS NULL
    CREATE TABLE dbo.tblPayrollExtraLines (
        PayrollExtraLineID int IDENTITY(1,1) NOT NULL,
        StoreID int NOT NULL,
        PeriodEndDate datetime NOT NULL,              -- the pay period's ending date (midnight)
        PayrollID bigint NOT NULL,                    -- the employee number on the import
        LineType char(1) NOT NULL,                    -- H = hours code line, A = amount code line, D = deduction line
        Code varchar(20) NOT NULL,                    -- DCL, EVNGWKPREM, TPO, SVCTP, COM, V, S, UNIFORMPUR, AD2, ATR ...
        Amount decimal(9, 4) NOT NULL,                -- hours for H, dollars for A and D
        DepartmentCode varchar(20) NULL,              -- the Exception Department column, when the line has one
        Rate money NULL,                              -- the Exception Rate column, when the line has one
        Note varchar(200) NULL,
        CONSTRAINT PK_tblPayrollExtraLines PRIMARY KEY (PayrollExtraLineID),
        CONSTRAINT CK_tblPayrollExtraLines_Type CHECK (LineType IN ('H', 'A', 'D')));
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_tblPayrollExtraLines_Period' AND object_id = OBJECT_ID(N'dbo.tblPayrollExtraLines'))
    CREATE INDEX IX_tblPayrollExtraLines_Period ON dbo.tblPayrollExtraLines (StoreID, PeriodEndDate);
GO
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
IF OBJECT_ID(N'dbo.fn_CustomReport_PayCorImport', N'TF') IS NULL
    EXEC (N'CREATE FUNCTION dbo.fn_CustomReport_PayCorImport(@StoreIDList varchar(max), @StartingDate datetime, @EndingDate datetime)
            RETURNS @table TABLE (ItemID int identity(1,1) primary key) AS BEGIN RETURN END');
GO
ALTER FUNCTION dbo.fn_CustomReport_PayCorImport (@StoreIDList varchar(max), @StartingDate datetime, @EndingDate datetime)
RETURNS @table TABLE (
    ItemID int identity(1,1) primary key,
    [Employee Number] int,
    [Regular Hours] decimal(9,4),
    [Overtime Hours] decimal(9,4),
    [Hours Code] varchar(20),
    [Coded Hours] decimal(9,4),
    [Amount Code] varchar(20),
    [Coded Amount] decimal(9,4),
    [Deduction Code] varchar(20),
    [Deduction Amount] decimal(9,4),
    [Deduction Exception Rate] varchar(20),
    [Exception Department] varchar(20),
    [Exception Rate] money,
    [Rate Sequence] varchar(20),
    [Shift Premium] varchar(20),
    [Pay Number] varchar(20),
    [Pay Week] varchar(20),
    [Tax Frequency] varchar(20),
    [Gross Receipts] varchar(20),
    [Labor Codes Category1] varchar(20), [Labor Codes Code1] varchar(20),
    [Labor Codes Category2] varchar(20), [Labor Codes Code2] varchar(20),
    [Labor Codes Category3] varchar(20), [Labor Codes Code3] varchar(20),
    [Labor Codes Category4] varchar(20), [Labor Codes Code4] varchar(20),
    [Labor Codes Category5] varchar(20), [Labor Codes Code5] varchar(20),
    [Labor Codes Category6] varchar(20), [Labor Codes Code6] varchar(20)
)
AS
BEGIN
    /* select * from dbo.fn_CustomReport_PayCorImport('13', '11/02/2026', '11/15/2026')
       Add it to the Exports list in dbo.fn_CustomReports_Index (a new database's index is its own):
           insert into @table (CustomReportName, CustomReportSQLFunctionName, CustomReportExcelFileName) values ('PayCor Import','fn_CustomReport_PayCorImport','PayCor Import.csv') */
    DECLARE @Stores TABLE (StoreID int NOT NULL PRIMARY KEY, GroupNo bigint NULL);
    DECLARE @WeekMemo bit;
    DECLARE @BigNumber bigint = 1000000000000000;
    DECLARE @IDLow bigint = (SELECT TOP 1 PayrollIDLowerLimit FROM dbo.tblGlobal);
    DECLARE @IDHigh bigint = (SELECT TOP 1 PayrollIDUpperLimit FROM dbo.tblGlobal);
    DECLARE @PeriodEnd datetime = DATEADD(day, DATEDIFF(day, 0, @EndingDate), 0);

    -- an empty list means every active store; anything that is not a number is ignored
    INSERT INTO @Stores (StoreID, GroupNo)
    SELECT sto.StoreID, sto.PayrollGroupNumber
    FROM dbo.tblStores sto
    WHERE (LEN(ISNULL(@StoreIDList, '')) = 0 AND sto.Active <> 0)
       OR sto.StoreID IN (
            SELECT TRY_CONVERT(int, x.i.value('.', 'varchar(20)'))
            FROM (SELECT CAST('<i>' + REPLACE(REPLACE(REPLACE(ISNULL(@StoreIDList, ''), ' ', ''), ';', ','), ',', '</i><i>') + '</i>' AS xml) AS doc) s
            CROSS APPLY s.doc.nodes('/i') x(i));

    -- the same week-memo switch the ADP export uses decides whether the hours function splits by week
    SELECT TOP 1 @WeekMemo = CASE WHEN LEN(LTRIM(RTRIM(ISNULL(PayrollExportADPWeekNumberMemoCode, '')))) > 0 THEN 1 ELSE 0 END FROM dbo.tblGlobal;

    -- hours: the old export function works by payroll group (a store whose group is not above 0 has nothing)
    DECLARE @Hours TABLE (StoreID int, PayrollID bigint, PayrollDepartment varchar(20), HourlyRate money, PayrollCode varchar(20),
                          RegularHours decimal(18, 4), OvertimeHours decimal(18, 4), Seq int identity(1, 1));
    INSERT INTO @Hours (StoreID, PayrollID, PayrollDepartment, HourlyRate, PayrollCode, RegularHours, OvertimeHours)
    SELECT lpe.StoreID, lpe.PayrollID, lpe.PayrollDepartment, lpe.HourlyRate, lpe.PayrollCode, ISNULL(lpe.RegularHours, 0), ISNULL(lpe.OvertimeHours, 0)
    FROM (SELECT DISTINCT GroupNo FROM @Stores WHERE GroupNo > 0) g
    CROSS APPLY dbo.fn_LaborPayrollExportByDate3(@StartingDate, @EndingDate, @WeekMemo, g.GroupNo) lpe
    INNER JOIN @Stores s ON s.StoreID = lpe.StoreID
    WHERE lpe.PayrollID <> 0
      AND (lpe.PayrollID % @BigNumber) BETWEEN @IDLow AND @IDHigh;

    -- 1. regular hours, one line per row (a coded row, for example a payroll code the client has set up, keeps its own code)
    INSERT INTO @table ([Employee Number], [Hours Code], [Coded Hours], [Exception Department], [Exception Rate])
    SELECT CAST(h.PayrollID % @BigNumber AS int), ISNULL(NULLIF(h.PayrollCode, ''), 'AB HRS'), h.RegularHours, h.PayrollDepartment, h.HourlyRate
    FROM @Hours h
    WHERE h.RegularHours <> 0
    ORDER BY h.Seq;

    -- 2. overtime hours, summed by employee, department and rate, at the base rate
    INSERT INTO @table ([Employee Number], [Hours Code], [Coded Hours], [Exception Department], [Exception Rate])
    SELECT CAST(h.PayrollID % @BigNumber AS int), 'OTT', SUM(h.OvertimeHours), h.PayrollDepartment, h.HourlyRate
    FROM @Hours h
    WHERE h.OvertimeHours <> 0
    GROUP BY h.PayrollID, h.PayrollDepartment, h.HourlyRate
    ORDER BY MIN(h.Seq);

    -- 3. tip lines (script 020): CTP, CCT, SVC per employee and payroll department, to the cent
    INSERT INTO @table ([Employee Number], [Amount Code], [Coded Amount], [Exception Department])
    SELECT CAST(q.PayrollID AS int), q.AmountCode, q.Amount, q.PayrollDepartment
    FROM (
        SELECT PayrollID, PayrollDepartment, 'CTP' AS AmountCode, 3 AS Sort, ROUND(SUM(CTP), 2) AS Amount FROM dbo.fn_TipsByEmployee(@StoreIDList, @StartingDate, @EndingDate) GROUP BY PayrollID, PayrollDepartment
        UNION ALL
        SELECT PayrollID, PayrollDepartment, 'CCT', 2, ROUND(SUM(CCT), 2) FROM dbo.fn_TipsByEmployee(@StoreIDList, @StartingDate, @EndingDate) GROUP BY PayrollID, PayrollDepartment
        UNION ALL
        SELECT PayrollID, PayrollDepartment, 'SVC', 1, ROUND(SUM(SVC), 2) FROM dbo.fn_TipsByEmployee(@StoreIDList, @StartingDate, @EndingDate) GROUP BY PayrollID, PayrollDepartment
    ) q
    WHERE q.Amount <> 0
    ORDER BY q.PayrollID, q.PayrollDepartment, q.Sort DESC;

    -- 4. hand-entered lines for this pay period: hours codes, amount codes, then deductions
    INSERT INTO @table ([Employee Number], [Hours Code], [Coded Hours], [Amount Code], [Coded Amount], [Deduction Code], [Deduction Amount], [Exception Department], [Exception Rate])
    SELECT CAST(x.PayrollID % @BigNumber AS int),
           CASE WHEN x.LineType = 'H' THEN x.Code END, CASE WHEN x.LineType = 'H' THEN x.Amount END,
           CASE WHEN x.LineType = 'A' THEN x.Code END, CASE WHEN x.LineType = 'A' THEN x.Amount END,
           CASE WHEN x.LineType = 'D' THEN x.Code END, CASE WHEN x.LineType = 'D' THEN x.Amount END,
           x.DepartmentCode, x.Rate
    FROM dbo.tblPayrollExtraLines x
    INNER JOIN @Stores s ON s.StoreID = x.StoreID
    WHERE x.PeriodEndDate = @PeriodEnd
    ORDER BY CASE x.LineType WHEN 'H' THEN 1 WHEN 'A' THEN 2 ELSE 3 END, x.Code, x.PayrollID, x.PayrollExtraLineID;

    RETURN;
END
GO
