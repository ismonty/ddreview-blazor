# Handoff: Angus Barn payroll (2025 "no tax on tips") – state as of 2026-12-02

For a fresh session picking this up. Read this first, then `docs/PAYROLL-PORT-NOTES.md` (what was built and why) and `docs/MIRRORING-NOTES.md` (a future mod, not built).

## The job

Make the Blazor app (`ismonty/ddreview-blazor`) produce payroll for one very large client, Angus Barn (consolidated payroll, one store in practice, store 13), in a way that complies with the 2025 law that stopped tax on tips, with as little end-user fuss as possible. The owner (Monty / MontySoft; in the emails he signs as Robert "Bob" Montgomery) wrote the old system (Access `DDAdminCS` project over SQL Server, plus the legacy DDReview web). The client's payroll person, **Vicky St Clair**, is the authority on the rules and the figures. Where the old Access objects disagree with her, follow her and write the difference down.

**Next task (not started):** the end user has sent a complete file set for one recent pay period, including the final PayCor import file. Review it and say how the solution can export that file with as little end-user work as possible: map every line and column of the final file to a source (system output / fee rules / typed by hand) and propose what to automate. Ask the owner for: the final PayCor file, Vicky's input spreadsheets and any hours/time export she used, the system's outputs for the same period, the period dates and store, and anything she changed by hand after the system's numbers.

## Standing instructions from the owner

- **Never modify existing database objects** (Access keeps using them). Add new numbered, idempotent scripts in `/sql`, register each in `src/DDReview.Core/Updater/ClientScripts.cs` and `DDReview.Core.csproj` (embedded), add grants to `sql/004_client_grant_procedure.sql`, and a test. Numbering is shared with central scripts (005, 006, 008, 009 exist); the last client script is **021**.
- Stay with the older functions for the ADP export for now ("it's a mess; it's my mess"). The consolidated features are for this one client only. PayCor comes through the custom report functions.
- **Join rule:** a join between tables that both have `StoreID` must include `StoreID` (receipt types are per store and a past store switch left duplicate IDs; a join on ReceiptTypeID alone doubles rows).
- **SQL Server 2012 for now** (compat 110: no `STRING_SPLIT`, no `CREATE OR ALTER`). A restored copy will run on a newer server; schema scripts are passed to it by DDReviewService. Both servers are Express. SQL that writes user-entered data needs a mirroring plan (see MIRRORING-NOTES).
- Attribution to Claude is allowed in commits (trailers below); the public face (app, help text, README, PR text) stays the owner's own. Prefer native browser controls (e.g. date inputs).
- Anything unverified must be said to be unverified: there is no SQL Server in the working environment, so none of the new SQL has run.

## What is built and merged (main)

| Piece | Where |
| --- | --- |
| Payroll Review, totals, ADP export, optional features (`Payroll`, `ConsolidatedPayroll` via `tblWebUserFeatures`, script 019) | PR #87 and earlier |
| Consolidated tip-out screen, day report, compliance letters, ADP tip export | `src/DDReview.Payroll/Consolidated`, pages `/consolidated/*` (uses the OLD objects: `cs_spConsolidatedTipOut3Crunch2`, `fn_ConsolidatedTipOut32`, etc.) |
| Exports page `/reports/custom`: lists `fn_CustomReports_Index()`, runs the chosen report for authorized stores and dates, previews, downloads .xlsx/.csv | PR #88, `CustomReportService` |
| Script 020: `fn_TipsByEmployee`, `fn_CustomReport_TipsExportNew` (PayCor lines CTP/CCT/SVC), settings tables `tblTipPayrollSettings`, `tblTipPayrollExcludedDepartments`, `tblTipPayrollReceiptTypeFee` | PR #89 |
| Two-part tip report `/payroll/tips`, letters `/payroll/tips/letters`, settings `/payroll/tips/settings` | PR #89 |

The new functions read receipts directly (no crunch work table, honors the store list). The old consolidated objects use shared work tables (`tblConsolidatedTipOutTempTable*`), one crunch at a time (`CrunchGate`).

## The rules as derived (confirm against Vicky's figures)

- Check classification (same as Crunch2): a check (BatchID, CheckNumber, PersonNumber) is a **service charge check** if its receipts carry a charge (`AmountCharge <> 0`), otherwise a **credit card check** if it carries a tip, otherwise cash. Cash tips are the `ReceiptDetails = 'Cash Tips Earned'` rows.
- **Card fee 1.75%**, per receipt, rounded half up to the cent (`floor(1.75*x+0.5)/100`), on: credit card / EMV tips, the compulsory service charge paid by credit card/EMV (receipt class 2), and the extra tip over a service charge. **No fee** on gift card, comp, cash, check, house charge, inventory. A check part paid by gift card carries no fee on that part (checked against April 2026 checks: the charge is split across receipts; effective rates of 0.7% / 1.5% are therefore expected). The 1.75% is arbitrary on the employer's part; it is a per-store setting.
- **Tip out 3.2% of sales** (not of the charge), per department group, from `tblStaffDepartmentGroups` (second rate and its effective date exist), rounded per employee per day.
- **Pay lines (PayCor "Amount Code")**: `CTP` cash tips; `CCT` credit card tips = card tips less tip out on cash/card sales, plus the voluntary tip left on top of a service charge (net of fee); `SVC` compulsory service charge = charge − card fee − tip out on service-charge sales. Other codes seen in her import and **not yet sourced**: `AB HRS` (hours, temp department), `OTT` (overtime), `DCL`, `AD2` (deduction).
- Worked example (4/20/2026, store 13, batch 8905): service charge 226.80, fee 3.97, net 222.83, tip out 36.29 (3.2% of 1,134), SVC 186.54; extra tip 100 → 98.25; credit card tips 185.72 → fee 3.26; 229.00 → fee 4.02.

## Open questions

1. **Vicky's column-K fees**: some rows have a red fee that the owner's net did not subtract (Hester, Hopkins, Kennedy, King, Koerselman, McPeek, Olvera-Martinez, Wright, the Banq rooms, Wine Cellar and others). Probably hers is right. Unresolved.
2. Her 8/20/2025 sample page has no card fee in "SC less tip out"; her later spreadsheets do.
3. Where do `AB HRS`, `DCL`, `AD2` come from (probably typed by hand)? The new file set should answer this.
4. Year to date for 2025/early 2026 is moot if the "new company" database is used; Vicky intends to adjust YTD herself.
5. `fn_CustomReport_TipsExport` (old) has store 13 hard-coded and joins `tblStaffDepartments` on StoreID only (can multiply cash tip sums); `fn_CustomReport_TipsExportNew` fixes both.
6. Labor reports on the legacy web lost their alphabetical order after the compat level change: the callers have no `ORDER BY`. The owner is building a new DDAdminCS Access project that sorts explicitly; nothing to do here.

## Never-run SQL: the first checks

Apply script 020 and then 004 on the restored copy. Compare `fn_TipsByEmployee` for one day with Vicky's sheet (4/20/2026 example above), then a split-paid check day and a day with manual moves (rows in `tblCashAndSalesTimeEntriesConsolidatedTipOutAdjustments`). A query to see which scripts a database has: it is in the chat history; the updater itself (Admin > Database updater) shows the same thing by probing for each script's objects (there is no history table).

## Where Vicky's material is (mailbox `VickyStClair.pst`, 2025-08 to 2026-08)

Not in the repo; ask the owner to re-upload if needed (read with pypff / libpff; scanned PDFs are images, rasterize with `pdftoppm`). Dates are as stored in the mailbox, probably UTC.

| Date | Subject | What it has |
| --- | --- | --- |
| 2025-08-19 | Rework tip report and compliance letters because of big beautiful bill | the request; a scanned sample |
| 2025-09-02 (fwd 2025-10-09) | Tip reporting and import information | 8/20/2025 sample report and letters (scans); a PayCor import CSV (attachment 7 of 8) |
| 2026-04-16/21 | Source Data information | source data and calcs |
| 2026-04-27 | ab -servers raw receipts | raw receipts |
| 2026-05-05 | Here I have 08/22 last year, and 04/19 and 05/03 in one spreadsheet | three comparison days |
| 2026-05-29 to 06-02 | Example repeating your numbers | several rounds of examples |
| 2026-06-11 | PayrollExampleSix (with my numbers) | day comparison for 4/26/2026 |
| 2026-06-15/16 | Payroll Example Seven / Eight | examples |
| 2026-07-07/08/11 | Implemented that change to NetExtraTips… / PayrollExampleTen | "example eleven" = 4/20/2026 (82 rows, store 13) |
| 2026-08-04 | screen shot with service charged sales separated | screen shot |
| 2026-08-10 | Payroll Screen | screens |

Replies from "rmontgomery@montysoft.com" are the owner's own.

## Working notes for the next session

- Repo is a shallow clone: `git fetch --depth=50 origin main`; `gh` GraphQL is blocked, so open PRs and merge with `gh api repos/ismonty/ddreview-blazor/pulls` (REST), push with `git -c push.negotiate=true push`; the repo must be attached with the `add_repo` tool first (push access).
- .NET: `PATH=/home/claude/dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet test DDReview.slnx` (about 706 tests pass).
- Commit trailers: `Co-Authored-By: Claude <noreply@anthropic.com>` and the session's `Claude-Session:` line as the system reminder gives them; PR text carries only the plain description plus the standard generated-with line.
