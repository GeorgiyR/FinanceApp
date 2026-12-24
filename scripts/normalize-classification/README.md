# Canonical Classification Normalization Runbook

Guarded data-only normalization of `Sectors`, `Industries`, `Stocks.SectorId`/`IndustryId`
and `StockMetadataIndustryMappings.IndustryId` to the single canonical taxonomy.

> Do not execute SQL automatically.
> Stop `financeapp.service` and keep it stopped for the full normalization window.
> No production database changes, deployment or merge are performed by this branch.

## Canonical taxonomy

Exactly 11 canonical sectors are allowed:

- Communication Services
- Consumer Discretionary
- Consumer Staples
- Energy
- Financials
- Health Care
- Industrials
- Information Technology
- Materials
- Real Estate
- Utilities

The canonical sector/industry dictionary is `FinancialTaxonomy` in
`FinanceApp.Core/Classification/FinancialTaxonomy.cs` (11 sectors, 36 industries).
Imports and enrichment resolve source labels to `Canonical Sector + Canonical Industry`
and never persist provider Supersector or arbitrary labels; unresolved labels remain null
or require review.

The SQL scripts embed the same 11 sectors and 36-industry canonical list so the guarded
migration can be run independently of deployed application code. Contract tests check
that the scripts stay synchronized with `FinancialTaxonomy`.

### Intentionally unmapped legacy labels and per-stock exceptions

- `Med` is intentionally **not** mapped globally to a sector/industry.
- `Onkologie, Genomforschung und Diagnostik` and `Internet & Digital Platforms` are
  intentionally **not** mapped globally because they are ambiguous across canonical
  industries. An unreferenced legacy industry row is archived as unresolved; if any
  stock/mapping still references it, preview reports a review blocker and apply is
  blocked until the company is classified explicitly.
- Operator-reviewed per-stock exceptions are validated by
  `(Ticker, Exchange, expected ISIN)` in `02-apply-normalization.sql`:
  - `FCX | NYSE | US35671D8570` -> Materials / Mining and Metals
  - `FPMB | Frankfurt | US35671D8570` -> Materials / Mining and Metals
- Any other stock whose stored legacy industry resolves to an unresolved non-canonical
  label (for example another `Med` stock) is reported under `ReviewRequiredCount` by
  `01-audit-preview.sql`; apply is blocked while unresolved review items exist. Resolve
  each such company explicitly and re-run preview before applying.
- Legacy labels `Gold`, `Wolfram`, `Silber`, `Uran` (materials mining legacy), `Oil`
  (energy), `Bank`/`Banken` (banks) and `Versicherung` (insurance) map to canonical
  sector/industry targets as defined in the shared label map.
- Legacy technology labels `Informationssicherheit`, `Software Development`,
  `IT Services & Consulting`, `Cloud Computing`, `Data Management & Analytics`,
  `Artificial Intelligence & Machine Learning`, `Enterprise Software / ERP` and
  `IT Outsourcing` map to Information Technology / Software and Computer Services;
  `data-center networking` and `Hardware & Computer Systems` map to Information
  Technology / Technology Hardware and Equipment.
- Legacy top-level sector rows that are named like canonical industries (for example
  `Aerospace and Defense`, `Banks`, `Beverages`, `Closed End Investments`, `Media`,
  `Software and Computer Services`) are treated as sector aliases: stocks attached
  directly to such a sector row are reassigned to the matching canonical
  sector + canonical industry, and the legacy sector row is archived after all stocks
  move. Legacy industry names stored under a canonical sector are treated the same way.
  Stocks on an already canonical sector row with no industry keep `IndustryId = NULL`
  (no industry is invented, including `Real Estate`).

## Scope and non-scope

The normalization only changes classification columns/rows:

- `Sectors`: canonicalize existing survivor rows, create missing canonical sectors only
  if required by the preview plan, archive legacy/unresolved unreferenced sectors after
  reassignment.
- `Industries`: create missing canonical industries required by the plan, canonicalize
  survivor names/normalization, archive legacy/unresolved industries after all stocks
  and metadata mappings moved.
- `Stocks`: only `SectorId` and `IndustryId` change. Stock `Id`, `Ticker`, `Exchange`,
  `Isin`, `Wkn`, `ProviderSymbol`, `TrackingStatus`, catalog/tracked status, prices,
  fundamental data, quote/transaction history, portfolios, orders, index memberships and
  user tracking are never modified.
- `StockMetadataIndustryMappings`: only `IndustryId` and `UpdatedAtUtc` change for
  mappings in the reviewed plan; row identity and provider/source keys are preserved.
- Existing non-null canonical classifications are preserved; no empty or lower-quality
  classification overwrites a canonical value.

There is **no EF schema migration** for this change: `Sectors`, `Industries`,
`Stocks.SectorId`/`IndustryId`, `StockMetadataIndustryMappings` and their keys/indexes
already exist. The audit schema below is created by `02-apply-normalization.sql` in a
separate `financeapp_classification_audit` database and is not an EF migration.

## Production procedure (requires explicit owner approval before apply)

The repository does not run these scripts automatically on production. The owner must
review the completed preview output and approve the migration window before apply.

1. Create and verify a full production backup (for example `mysqldump` with a recorded
   SHA-256 checksum). Keep the backup path and checksum with the change ticket.
2. Stop the service: `systemctl stop financeapp.service`.
3. Run read-only preview against the target database:
   - script: `scripts/normalize-classification/01-audit-preview.sql`
   - confirm the target database in `USE FinanceApp;` (do not point at
     `FinanceApp_dev` or any non-production database when preparing production).
   - capture the full output, including:
     - `CandidateCount`, `CandidateChecksum`, `ReviewRequiredCount`
     - `StockReassignCount`, `MappingReassignCount`, `SectorActionCount`,
       `IndustryActionCount`
     - `SectorRowCount`, `IndustryRowCount`, `StockRowCount`, `MappingRowCount`
     - review blockers, exception audit, current taxonomy findings and full action plan.
   - require `ReviewRequiredCount = 0` and human review of every planned action. If
     blockers exist, resolve them (or add an operator-reviewed, identity-validated
     per-stock exception with a new preview) before proceeding.
4. Record the exact preview values and choose a unique explicit run id (for example a
   timestamped id or UUID). The run id must not already exist in
   `financeapp_classification_audit.classification_normalization_runs`.
5. Prepare `02-apply-normalization.sql` variables explicitly in a transaction-safe
   client session:
   - `@confirm = 1`
   - `@ack_service_stopped = 1` (only while `financeapp.service` is stopped)
   - `@normalization_run_id = '<unique-run-id>'`
   - `@applied_by = '<operator>'`
   - `@expected_candidate_count = <preview CandidateCount>`
   - `@expected_candidate_checksum = '<preview 64-char checksum>'`
   - `@expected_stock_count = <preview StockRowCount>`
   - `@expected_sector_count = <preview SectorRowCount>`
   - `@expected_industry_count = <preview IndustryRowCount>`
   - `@expected_mapping_count = <preview MappingRowCount>`
6. Run `02-apply-normalization.sql`. The procedure:
   - verifies guards, target tables, preview count/checksum and source row counts;
   - recomputes the full candidate snapshot from current data and refuses to continue
     if it differs from preview;
   - executes all classification changes, audit inserts and invariant checks in one
     transaction, rolling back on any `SIGNAL SQLSTATE '45000'` or SQL error.
   - creates `financeapp_classification_audit` tables:
     `classification_normalization_runs`, `classification_sector_log`,
     `classification_industry_log`, `classification_stock_log`,
     `classification_mapping_log`.
7. Run `03-post-normalize-verify.sql` with the same `@normalization_run_id`. Every check
   row must show `Status = PASS` (exit without `VERIFY FAILED`), and the run summary must
   match the applied run. The verify script is read-only for target data.
8. If verification fails or rollback is required, run `04-rollback-normalization.sql`
   with:
   - `@confirm = 1`
   - `@ack_service_stopped = 1`
   - `@normalization_run_id = '<same run id>'`
   - `@rolled_back_by = '<operator>'`
   - `@expected_rows_to_restore = <run ExpectedCandidateCount from apply output>`
   The rollback script is scoped to the exact run id, validates the current applied
   state and exact log row counts, restores mappings/stocks/industries/sectors in
   transaction order, marks the run rolled back and keeps immutable audit logs. Run
   `01-audit-preview.sql` again after rollback to confirm the original preview counts and
   checksum.
9. Restart service only after verification passes: `systemctl start financeapp.service`.
   Verify UI filters and stock classification on desktop and tablet viewports.

Do not weaken the preview/apply guards or edit data between preview and apply. If any
data changes after preview, rerun `01-audit-preview.sql`, review the new output and repeat
the preview checksum/count handoff.

## Why the production menu still shows legacy names

The "Секторы и отрасли" screen reads active `Sectors`/`Industries` rows from the API
(default `GET /api/Sectors` hides `IsArchived = 1` rows). The code changes on this
branch and the SQL migration are separate from production data: a code deployment does
not rewrite existing rows, and `01`/`02` have not been executed against production.
Until both the application update is deployed and the guarded migration is reviewed,
approved and applied on production, production will keep showing the legacy list
(including industry names stored as top-level sectors and old industry labels). After
normalization, the 45 observed legacy sector rows become 11 active canonical sectors
plus archived legacy rows that are hidden by default.

## Local dry-run evidence (not production)

Validated on a local clone database (`FinanceApp_classification_test` cloned from local
`FinanceApp_dev` classification tables; production was not touched):

- Preview: `CandidateCount = 31`,
  `CandidateChecksum = 58aad36ff83c7b15fafd659aee4ac177bdcefda44880b6a4f8c2f53d448921a3`,
  `StockReassignCount = 22`, `MappingReassignCount = 0`,
  `SectorActionCount = 0`, `IndustryActionCount = 9`, `ReviewRequiredCount = 0`,
  `SectorRowCount = 11`, `IndustryRowCount = 12`, `StockRowCount = 667`,
  `MappingRowCount = 0`.
- Apply completed inside its transaction with audit logs: 2 created canonical industries
  (`Energy/Oil & Gas`, `Financials/Banks`), 7 archived legacy industries
  (`Gold`, `Wolfram`, `Silber`, `Med`, `Uran`, `Oil`, `Banken`), 22 stock reassignments
  including the reviewed FCX/FPMB exception rows; 0 mapping reassignments.
- Post-normalize verify: all 18 checks `PASS`.
- Rollback restored the original rows/classification and rerunning preview reproduced
  the original `CandidateCount = 31` and checksum above.

### Synthetic production-list simulation

A temporary synthetic MySQL database was built from the observed production menu list
(45 legacy sector rows with direct stocks, 21 legacy industries including the German and
IT labels, 683 stocks, plus 3 metadata mappings to legacy labels to exercise mapping
reassignment). It is not production data and was dropped after validation.

- Exact observed-list preview: `CandidateCount = 232`,
  `CandidateChecksum = 3be4fa8f8a76a863da822e192baf68f6a15be11f78f4b5f6f971cd2cd5091428`,
  `StockReassignCount = 142`, `MappingReassignCount = 3`, `SectorActionCount = 34`,
  `IndustryActionCount = 53`, `ReviewRequiredCount = 3`, `SectorRowCount = 45`,
  `IndustryRowCount = 21`, `StockRowCount = 683`, `MappingRowCount = 3`.
  The 3 blockers are the three stocks under
  `Onkologie, Genomforschung und Diagnostik` (intentionally unmapped). All 34 top-level
  industry-name sectors and 142 stock classifications (101 stocks on legacy top-level
  sectors + 41 stocks on legacy industry rows, including FCX/FPMB) were planned for
  canonical reassignment; no stock was planned to move to `SectorId = NULL`.
- Running `02-apply-normalization.sql` with that preview was refused:
  `BLOCKED: unresolved review items exist. Resolve them and rerun preview before apply.`
- After pre-resolving the three synthetic oncology stocks to canonical Health Care
  (sector-only) in a copy, preview was `CandidateCount = 233`,
  `CandidateChecksum = 2761533f744fbe613bee5d4472a2526958724f9545465728ce1a572331cad975`,
  `StockReassignCount = 142`, `MappingReassignCount = 3`, `SectorActionCount = 34`,
  `IndustryActionCount = 54`, `ReviewRequiredCount = 0`, `SectorRowCount = 45`,
  `IndustryRowCount = 21`, `StockRowCount = 683`, `MappingRowCount = 3`.
- Apply succeeded inside one transaction (`ObservedCandidateCount = 233`): 33 canonical
  industries created, 21 legacy industries archived, 34 legacy sectors archived,
  142 stocks and 3 mappings reassigned. Post-apply: 11 active sectors, 33 active
  canonical industries, 34 archived sectors, 21 archived industries; `03` verify showed
  all 18 checks `PASS`; preview returned `CandidateCount = 0` and empty SHA-256
  `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855`.
- Rollback with expected rows 233 restored 3 mappings, 142 stocks, deleted 33 created
  industries and restored 21 archived industries / 34 archived sectors; preview after
  rollback reproduced `CandidateCount = 233` and the original checksum above.

Production preview counts/checksum are unknown until the owner runs
`01-audit-preview.sql` on the production database. Do not assume the local clone or
synthetic counts apply to production. The production preview is expected to report
review blockers if the observed `Onkologie, Genomforschung und Diagnostik` stocks (or
any other unresolved legacy label) still reference non-canonical industries; resolve
those companies explicitly before apply.

## Files

| File | Purpose |
|---|---|
| `01-audit-preview.sql` | Read-only preview: canonical plan, blockers, exception audit, counts/checksum and full action list. |
| `02-apply-normalization.sql` | Guarded transactional apply: preview lock, taxonomy normalization, reassignment, archive, audit logs and invariant checks. |
| `03-post-normalize-verify.sql` | Read-only post-apply verification: canonical invariants, log/state consistency and run checks. |
| `04-rollback-normalization.sql` | Guarded rollback for one exact `RunId` with expected log/restore row count and state validation. |

## Tests

Contract and taxonomy tests:

```powershell
dotnet test FinanceApp.Core.Tests --filter "FullyQualifiedName~ClassificationNormalizationScriptContractTests|FullyQualifiedName~MarketIndicesControllerTests|FullyQualifiedName~StockMetadataEnrichmentServiceTests"
```

No test or build step executes these SQL scripts against production.
