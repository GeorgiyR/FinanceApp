using System.Text.RegularExpressions;
using FinanceApp.Core.Classification;
using Xunit;

namespace FinanceApp.Core.Tests;

public class ClassificationNormalizationScriptContractTests
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../"));

    [Fact]
    public void PreviewAndApply_ShareExactNormalizationPlanBlock()
    {
        var preview = Read("scripts/normalize-classification/01-audit-preview.sql");
        var apply = Read("scripts/normalize-classification/02-apply-normalization.sql");

        var previewBlock = Normalize(ExtractPlanBlock(preview));
        var applyBlock = Normalize(ExtractPlanBlock(apply));

        Assert.Equal(previewBlock, applyBlock);
        Assert.DoesNotContain("START TRANSACTION", preview, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("START TRANSACTION", apply, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CanonicalTaxonomy_IsPresentInPreviewAndVerifyScripts()
    {
        var preview = Read("scripts/normalize-classification/01-audit-preview.sql");
        var verify = Read("scripts/normalize-classification/03-post-normalize-verify.sql");

        Assert.Equal(11, FinancialTaxonomy.CanonicalSectors.Count);
        var industries = FinancialTaxonomy.CanonicalSectors
            .SelectMany(FinancialTaxonomy.GetCanonicalIndustries)
            .ToList();
        Assert.Equal(36, industries.Count);

        foreach (var sector in FinancialTaxonomy.CanonicalSectors)
        {
            Assert.Contains($"'{sector}'", preview);
            Assert.Contains($"'{sector}'", verify);
        }

        foreach (var industry in industries)
        {
            Assert.Contains($"'{industry}'", preview);
            Assert.Contains($"'{industry}'", verify);
        }
    }

    [Fact]
    public void Preview_IsReadOnly_AndMedIsNotMappedGlobally()
    {
        var preview = Read("scripts/normalize-classification/01-audit-preview.sql");

        Assert.Contains("READ-ONLY preview", preview);
        Assert.Contains("Med is intentionally NOT mapped globally", preview);
        Assert.DoesNotMatch(new Regex(@"\('MED'\s*,", RegexOptions.IgnoreCase), preview);
        Assert.Contains("'FCX', 'NYSE', 'US35671D8570', 'Materials', 'Mining and Metals'", preview);
        Assert.Contains("'FPMB', 'FRANKFURT', 'US35671D8570', 'Materials', 'Mining and Metals'", preview);
        Assert.DoesNotMatch(TargetMutationPattern, preview);
    }

    [Fact]
    public void Preview_MapsLegacyTopLevelSectorRowsAndProductionIndustryLabels()
    {
        var preview = Read("scripts/normalize-classification/01-audit-preview.sql");

        foreach (var mapping in new[]
        {
            "('BANK', 'Financials', 'Banks')",
            "('VERSICHERUNG', 'Financials', 'Insurance')",
            "('INFORMATIONSSICHERHEIT', 'Information Technology', 'Software and Computer Services')",
            "('DATA-CENTER NETWORKING', 'Information Technology', 'Technology Hardware and Equipment')",
            "('SOFTWARE DEVELOPMENT', 'Information Technology', 'Software and Computer Services')",
            "('IT SERVICES & CONSULTING', 'Information Technology', 'Software and Computer Services')",
            "('CLOUD COMPUTING', 'Information Technology', 'Software and Computer Services')",
            "('DATA MANAGEMENT & ANALYTICS', 'Information Technology', 'Software and Computer Services')",
            "('ARTIFICIAL INTELLIGENCE & MACHINE LEARNING', 'Information Technology', 'Software and Computer Services')",
            "('ENTERPRISE SOFTWARE / ERP', 'Information Technology', 'Software and Computer Services')",
            "('IT OUTSOURCING', 'Information Technology', 'Software and Computer Services')",
            "('HARDWARE & COMPUTER SYSTEMS', 'Information Technology', 'Technology Hardware and Equipment')",
        })
        {
            Assert.Contains(mapping, preview);
        }

        // Ambiguous production labels must stay unresolved for block-review instead of guessing.
        Assert.DoesNotContain("'ONKOLOGIE, GENOMFORSCHUNG UND DIAGNOSTIK'", preview);
        Assert.DoesNotContain("'INTERNET & DIGITAL PLATFORMS'", preview);

        // Legacy top-level sector rows (industry-name sectors) with direct stocks must resolve
        // to canonical sector and industry, while canonical sector-only stocks stay sector-only.
        Assert.Contains("MatchedCanonicalIndustry VARCHAR(200) NULL", preview);
        Assert.Contains("WHEN src.OldIndustryId IS NOT NULL THEN src.OldIndustryTargetSector", preview);
        Assert.Contains("WHEN src.OldSectorId IS NOT NULL AND src.OldSectorRole = 'ALIAS' THEN src.OldSectorIndustryTarget", preview);
        Assert.Contains("LEFT JOIN tmp_sector_survivor ss\n  ON ss.CanonicalSector = sp.TargetSector", preview.Replace("\r\n", "\n"));
        Assert.Contains("WHEN sp.TargetIndustry IS NULL THEN CASE WHEN sp.OldIndustryId IS NOT NULL THEN 1 ELSE 0 END", preview);
    }

    [Fact]
    public void ApplyAndRollback_UseSignalAbort_AndNoDivideByZeroGuards()
    {
        var apply = Read("scripts/normalize-classification/02-apply-normalization.sql");
        var rollback = Read("scripts/normalize-classification/04-rollback-normalization.sql");

        Assert.Contains("SIGNAL SQLSTATE '45000'", apply);
        Assert.Contains("SIGNAL SQLSTATE '45000'", rollback);
        Assert.DoesNotContain("1/0", apply);
        Assert.DoesNotContain("1/0", rollback);
    }

    [Fact]
    public void Apply_RequiresPreviewLockRunIdAndUniqueness_AndUsesTransaction()
    {
        var apply = Read("scripts/normalize-classification/02-apply-normalization.sql");

        Assert.Contains("SET @confirm = 0;", apply);
        Assert.Contains("SET @ack_service_stopped = 0;", apply);
        Assert.Contains("SET @normalization_run_id = 'REPLACE_WITH_RUN_ID';", apply);
        Assert.Contains("SET @applied_by = 'REPLACE_WITH_OPERATOR';", apply);
        Assert.Contains("@expected_candidate_count", apply);
        Assert.Contains("@expected_candidate_checksum", apply);
        Assert.Contains("@expected_stock_count", apply);
        Assert.Contains("@expected_sector_count", apply);
        Assert.Contains("@expected_industry_count", apply);
        Assert.Contains("@expected_mapping_count", apply);
        Assert.Contains("UNIQUE KEY ux_cls_sector_log_run_sector (RunId, SectorId)", apply);
        Assert.Contains("UNIQUE KEY ux_cls_industry_log_run_industry (RunId, IndustryId)", apply);
        Assert.Contains("UNIQUE KEY ux_cls_stock_log_run_stock (RunId, StockId)", apply);
        Assert.Contains("UNIQUE KEY ux_cls_mapping_log_run_mapping (RunId, MappingId)", apply);
        Assert.Contains("IF v_review_count > 0 THEN", apply);
        Assert.Contains("IF BINARY v_observed_checksum <> BINARY LOWER(TRIM(@expected_candidate_checksum)) THEN", apply);
        Assert.Contains("START TRANSACTION;", apply);
        Assert.Contains("DECLARE EXIT HANDLER FOR SQLEXCEPTION", apply);
        Assert.Contains("COMMIT;", apply);
        Assert.Contains("ROLLBACK;", apply);
        Assert.Contains("financeapp_classification_audit", apply);
    }

    [Fact]
    public void Apply_PreservesIdentityAndTrackingScope()
    {
        var apply = Read("scripts/normalize-classification/02-apply-normalization.sql");

        Assert.Contains("SET s.SectorId = rt.NewSectorId", apply);
        Assert.Contains("s.IndustryId = rt.NewIndustryId", apply);
        Assert.Contains("WHERE s.SectorId <=> rt.OldSectorId", apply);
        Assert.Contains("AND s.IndustryId <=> rt.OldIndustryId", apply);
        Assert.Contains("WHERE m.IndustryId = rt.OldIndustryId", apply);
        Assert.DoesNotContain("SET s.TrackingStatus", apply);
        Assert.DoesNotContain("TrackingStatus =", apply);
        Assert.DoesNotContain("DELETE FROM Stocks", apply, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE FROM StockMarketIndices", apply, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UPDATE Stocks SET Ticker", apply, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SET s.Ticker", apply, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SET s.Isin", apply, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SET s.Wkn", apply, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VerifyScript_IsReadOnly_AndChecksCanonicalInvariantsAndRunState()
    {
        var verify = Read("scripts/normalize-classification/03-post-normalize-verify.sql");

        Assert.Contains("SET @normalization_run_id = 'REPLACE_WITH_RUN_ID';", verify);
        Assert.Contains("RolledBackAtUtc", verify);
        Assert.Contains("'ACTIVE_SECTOR_COUNT'", verify);
        Assert.Contains("'NONCANONICAL_ACTIVE_SECTORS'", verify);
        Assert.Contains("'NONCANONICAL_ACTIVE_INDUSTRIES'", verify);
        Assert.Contains("'STOCK_INVALID_CLASSIFICATION_FKS'", verify);
        Assert.Contains("'MAPPING_INVALID_CLASSIFICATION_FKS'", verify);
        Assert.Contains("'TOTAL_LOG_COUNT'", verify);
        Assert.Contains("'STOCK_LOG_STATE_MISMATCH'", verify);
        Assert.Contains("'VERIFY FAILED:", verify);
        Assert.Contains("SIGNAL SQLSTATE '45000'", verify);
        Assert.DoesNotMatch(TargetMutationPattern, verify);
    }

    [Fact]
    public void RollbackScript_IsScopedByRunIdAndExpectedRows_AndValidatesState()
    {
        var rollback = Read("scripts/normalize-classification/04-rollback-normalization.sql");

        Assert.Contains("SET @confirm = 0;", rollback);
        Assert.Contains("SET @ack_service_stopped = 0;", rollback);
        Assert.Contains("SET @normalization_run_id = 'REPLACE_WITH_RUN_ID';", rollback);
        Assert.Contains("SET @rolled_back_by = 'REPLACE_WITH_OPERATOR';", rollback);
        Assert.Contains("SET @expected_rows_to_restore = -1;", rollback);
        Assert.Contains("IF v_total_log_rows <> @expected_rows_to_restore THEN", rollback);
        Assert.Contains("IF v_already_rolled_back <> 0 THEN", rollback);
        Assert.Contains("WHERE RunId = TRIM(@normalization_run_id)", rollback);
        Assert.Contains("AND RolledBackAtUtc IS NULL", rollback);
        Assert.Contains("RolledBackAtUtc = v_now", rollback);
        Assert.Contains("BINARY", rollback);
        Assert.Contains("START TRANSACTION;", rollback);
        Assert.Contains("DECLARE EXIT HANDLER FOR SQLEXCEPTION", rollback);
        Assert.Contains("COMMIT;", rollback);
        Assert.DoesNotContain("DELETE FROM Stocks", rollback, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE FROM StockMetadataIndustryMappings", rollback, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SET s.TrackingStatus", rollback, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Runbook_KeepsProductionGuarded_AndRequiresBackupPreviewVerifyRollback()
    {
        var readme = Read("scripts/normalize-classification/README.md");

        Assert.Contains("Do not execute SQL automatically.", readme);
        Assert.Contains("Stop `financeapp.service` and keep it stopped", readme);
        Assert.Contains("No production database changes, deployment or merge are performed by this branch.", readme);
        Assert.Contains("There is **no EF schema migration**", readme);
        Assert.Contains("full production backup", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("01-audit-preview.sql", readme);
        Assert.Contains("02-apply-normalization.sql", readme);
        Assert.Contains("03-post-normalize-verify.sql", readme);
        Assert.Contains("04-rollback-normalization.sql", readme);
        Assert.Contains("@expected_candidate_checksum", readme);
        Assert.Contains("@expected_rows_to_restore", readme);
        Assert.Contains("requires explicit owner approval before apply", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Production preview counts/checksum are unknown", readme);
        Assert.Contains("systemctl start financeapp.service", readme);
    }

    private static readonly Regex TargetMutationPattern = new(
        @"(?im)^\s*(?:UPDATE\s+(?:Sectors|Industries|Stocks|StockMetadataIndustryMappings)\b|DELETE\s+FROM\s+(?:Sectors|Industries|Stocks|StockMetadataIndustryMappings)\b|INSERT\s+INTO\s+(?:Sectors|Industries|Stocks|StockMetadataIndustryMappings)\b)",
        RegexOptions.Compiled);

    private static string Read(string relativePath)
    {
        var fullPath = Path.Combine(RepoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Expected file not found: {fullPath}");
        return File.ReadAllText(fullPath);
    }

    private static string ExtractPlanBlock(string sql)
    {
        var startMarker = "-- BEGIN NORMALIZATION_PLAN";
        var endMarker = "-- END NORMALIZATION_PLAN";

        var start = sql.IndexOf(startMarker, StringComparison.Ordinal);
        var end = sql.IndexOf(endMarker, StringComparison.Ordinal);

        Assert.True(start >= 0, "Missing normalization plan start marker");
        Assert.True(end > start, "Missing normalization plan end marker");

        return sql[start..end];
    }

    private static string Normalize(string value)
        => Regex.Replace(value, "\\s+", " ").Trim();
}
