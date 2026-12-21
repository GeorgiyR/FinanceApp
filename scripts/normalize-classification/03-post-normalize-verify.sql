-- ============================================================
-- 03-post-normalize-verify.sql - post-normalization verification
-- ============================================================
-- Read-only verification of the target classification data and audit log.
-- Creates only SESSION TEMPORARY tables and a temporary stored procedure.
-- Requires @normalization_run_id from 02-apply-normalization.sql output.
-- Any failing check ends with SQLSTATE 45000 after printing details.
-- ============================================================

USE FinanceApp;

SET @normalization_run_id = 'REPLACE_WITH_RUN_ID'; -- REQUIRED: exact RunId from apply output

DROP PROCEDURE IF EXISTS financeapp_verify_classification_normalization;
DELIMITER $$
CREATE PROCEDURE financeapp_verify_classification_normalization()
BEGIN
    DECLARE v_run_exists INT DEFAULT 0;
    DECLARE v_rolled_back INT DEFAULT 0;
    DECLARE v_run_expected_candidates INT DEFAULT 0;
    DECLARE v_run_observed_candidates INT DEFAULT 0;
    DECLARE v_run_review_count INT DEFAULT 0;
    DECLARE v_run_stock_count_before INT DEFAULT 0;
    DECLARE v_run_mapping_count_before INT DEFAULT 0;
    DECLARE v_run_stock_reassigns INT DEFAULT 0;
    DECLARE v_run_mapping_reassigns INT DEFAULT 0;
    DECLARE v_run_sector_actions INT DEFAULT 0;
    DECLARE v_run_industry_actions INT DEFAULT 0;
    DECLARE v_fail_count INT DEFAULT 0;

    IF @normalization_run_id IS NULL
       OR TRIM(@normalization_run_id) = ''
       OR UPPER(TRIM(@normalization_run_id)) = 'REPLACE_WITH_RUN_ID' THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @normalization_run_id before verification.';
    END IF;

    SELECT COUNT(*) INTO v_run_exists
    FROM financeapp_classification_audit.classification_normalization_runs
    WHERE RunId = TRIM(@normalization_run_id);

    IF v_run_exists = 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: unknown normalization RunId.';
    END IF;

    SELECT
        COALESCE(SUM(RolledBackAtUtc IS NOT NULL), 0),
        MAX(ExpectedCandidateCount),
        MAX(ObservedCandidateCount),
        MAX(ReviewRequiredCount),
        MAX(StockCountBefore),
        MAX(MappingCountBefore),
        MAX(StockReassignCount),
        MAX(MappingReassignCount),
        MAX(SectorActionsCount),
        MAX(IndustryActionsCount)
    INTO
        v_rolled_back,
        v_run_expected_candidates,
        v_run_observed_candidates,
        v_run_review_count,
        v_run_stock_count_before,
        v_run_mapping_count_before,
        v_run_stock_reassigns,
        v_run_mapping_reassigns,
        v_run_sector_actions,
        v_run_industry_actions
    FROM financeapp_classification_audit.classification_normalization_runs
    WHERE RunId = TRIM(@normalization_run_id);

    IF v_rolled_back <> 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: this normalization run was rolled back and cannot be verified as applied.';
    END IF;

    -- Canonical taxonomy expected after normalization (11 sectors, 36 industries).
    DROP TEMPORARY TABLE IF EXISTS tmp_verify_canonical_sectors;
    CREATE TEMPORARY TABLE tmp_verify_canonical_sectors (
        CanonicalSector VARCHAR(100) NOT NULL PRIMARY KEY
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
    INSERT INTO tmp_verify_canonical_sectors (CanonicalSector) VALUES
    ('Communication Services'),
    ('Consumer Discretionary'),
    ('Consumer Staples'),
    ('Energy'),
    ('Financials'),
    ('Health Care'),
    ('Industrials'),
    ('Information Technology'),
    ('Materials'),
    ('Real Estate'),
    ('Utilities');

    DROP TEMPORARY TABLE IF EXISTS tmp_verify_canonical_industries;
    CREATE TEMPORARY TABLE tmp_verify_canonical_industries (
        CanonicalSector VARCHAR(100) NOT NULL,
        CanonicalIndustry VARCHAR(200) NOT NULL,
        PRIMARY KEY (CanonicalSector, CanonicalIndustry)
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
    INSERT INTO tmp_verify_canonical_industries (CanonicalSector, CanonicalIndustry) VALUES
    ('Communication Services', 'Media'),
    ('Communication Services', 'Telecommunications'),
    ('Consumer Discretionary', 'Automobiles and Parts'),
    ('Consumer Discretionary', 'Consumer Services'),
    ('Consumer Discretionary', 'Household Goods and Home Construction'),
    ('Consumer Discretionary', 'Leisure Goods'),
    ('Consumer Discretionary', 'Personal Goods'),
    ('Consumer Discretionary', 'Retail'),
    ('Consumer Discretionary', 'Travel and Leisure'),
    ('Consumer Staples', 'Beverages'),
    ('Consumer Staples', 'Food Producers'),
    ('Consumer Staples', 'Personal Care, Drug and Grocery Stores'),
    ('Consumer Staples', 'Tobacco'),
    ('Energy', 'Oil & Gas'),
    ('Financials', 'Banks'),
    ('Financials', 'Closed End Investments'),
    ('Financials', 'Financial Services'),
    ('Financials', 'Insurance'),
    ('Financials', 'Investment Banking and Brokerage Services'),
    ('Health Care', 'Medical Equipment and Services'),
    ('Health Care', 'Pharmaceuticals'),
    ('Industrials', 'Aerospace and Defense'),
    ('Industrials', 'Construction and Materials'),
    ('Industrials', 'Electronic and Electrical Equipment'),
    ('Industrials', 'General Industrials'),
    ('Industrials', 'Industrial Engineering'),
    ('Industrials', 'Industrial Support Services'),
    ('Information Technology', 'Semiconductors'),
    ('Information Technology', 'Software and Computer Services'),
    ('Information Technology', 'Technology Hardware and Equipment'),
    ('Materials', 'Chemicals'),
    ('Materials', 'Mining and Metals'),
    ('Real Estate', 'Real Estate'),
    ('Real Estate', 'Real Estate Investment Trusts'),
    ('Utilities', 'Electricity'),
    ('Utilities', 'Gas, Water and Multi-utilities');

    -- Run-level summary.
    SELECT
        r.RunId,
        r.ExpectedCandidateCount,
        r.ObservedCandidateCount,
        r.ExpectedCandidateChecksum,
        r.ObservedCandidateChecksum,
        r.ReviewRequiredCount,
        r.StockCountBefore,
        r.StockReassignCount,
        r.MappingCountBefore,
        r.MappingReassignCount,
        r.SectorActionsCount,
        r.IndustryActionsCount,
        r.AppliedBy,
        r.AppliedAtUtc,
        r.RolledBackAtUtc
    FROM financeapp_classification_audit.classification_normalization_runs r
    WHERE r.RunId = TRIM(@normalization_run_id);

    -- Aggregate invariant checks. Every row must show Status = 'PASS'.
    DROP TEMPORARY TABLE IF EXISTS tmp_verify_checks;
    CREATE TEMPORARY TABLE tmp_verify_checks (
        CheckName VARCHAR(80) NOT NULL PRIMARY KEY,
        Observed BIGINT NOT NULL,
        Expected BIGINT NOT NULL,
        Status VARCHAR(8) NOT NULL
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_general_ci;

    INSERT INTO tmp_verify_checks
    SELECT 'RUN_CHECKS_MATCH',
           SUM(
               ExpectedCandidateCount = ObservedCandidateCount
               AND BINARY ExpectedCandidateChecksum = BINARY ObservedCandidateChecksum
               AND ReviewRequiredCount = 0
               AND RolledBackAtUtc IS NULL
               AND ExpectedCandidateCount = StockReassignCount + MappingReassignCount
                   + SectorActionsCount + IndustryActionsCount
           ),
           1,
           CASE WHEN SUM(
               ExpectedCandidateCount = ObservedCandidateCount
               AND BINARY ExpectedCandidateChecksum = BINARY ObservedCandidateChecksum
               AND ReviewRequiredCount = 0
               AND RolledBackAtUtc IS NULL
               AND ExpectedCandidateCount = StockReassignCount + MappingReassignCount
                   + SectorActionsCount + IndustryActionsCount
           ) = 1 THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_normalization_runs
    WHERE RunId = TRIM(@normalization_run_id);

    INSERT INTO tmp_verify_checks
    SELECT 'ACTIVE_SECTOR_COUNT',
           COUNT(*), 11,
           CASE WHEN COUNT(*) = 11 THEN 'PASS' ELSE 'FAIL' END
    FROM Sectors
    WHERE IsArchived = 0;

    INSERT INTO tmp_verify_checks
    SELECT 'CANONICAL_SECTORS_ACTIVE_CANONICAL',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM tmp_verify_canonical_sectors cs
    LEFT JOIN Sectors s
      ON BINARY s.Name = BINARY cs.CanonicalSector
    WHERE s.Id IS NULL
       OR s.IsArchived <> 0
       OR BINARY s.NormalizedName <> BINARY UPPER(TRIM(cs.CanonicalSector));

    INSERT INTO tmp_verify_checks
    SELECT 'NONCANONICAL_ACTIVE_SECTORS',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM Sectors s
    LEFT JOIN tmp_verify_canonical_sectors cs
      ON BINARY s.Name = BINARY cs.CanonicalSector
    WHERE s.IsArchived = 0
      AND cs.CanonicalSector IS NULL;

    INSERT INTO tmp_verify_checks
    SELECT 'NONCANONICAL_ACTIVE_INDUSTRIES',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM Industries i
    JOIN Sectors s ON s.Id = i.SectorId
    LEFT JOIN tmp_verify_canonical_industries ci
      ON BINARY ci.CanonicalSector = BINARY s.Name
     AND BINARY ci.CanonicalIndustry = BINARY i.Name
    WHERE i.IsArchived = 0
      AND (
          s.IsArchived <> 0
          OR ci.CanonicalIndustry IS NULL
          OR BINARY i.NormalizedName <> BINARY UPPER(TRIM(ci.CanonicalIndustry))
      );

    INSERT INTO tmp_verify_checks
    SELECT 'STOCK_INVALID_CLASSIFICATION_FKS',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM Stocks st
    LEFT JOIN Sectors s ON s.Id = st.SectorId
    LEFT JOIN Industries i ON i.Id = st.IndustryId
    WHERE (st.SectorId IS NOT NULL AND (s.Id IS NULL OR s.IsArchived <> 0))
       OR (st.IndustryId IS NOT NULL AND (i.Id IS NULL OR i.IsArchived <> 0))
       OR (st.IndustryId IS NOT NULL AND st.SectorId IS NULL)
       OR (st.IndustryId IS NOT NULL AND st.SectorId IS NOT NULL AND i.SectorId <> st.SectorId);

    INSERT INTO tmp_verify_checks
    SELECT 'MAPPING_INVALID_CLASSIFICATION_FKS',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM StockMetadataIndustryMappings m
    LEFT JOIN Industries i ON i.Id = m.IndustryId
    LEFT JOIN Sectors s ON s.Id = i.SectorId
    WHERE i.Id IS NULL OR i.IsArchived <> 0 OR s.Id IS NULL OR s.IsArchived <> 0;

    INSERT INTO tmp_verify_checks
    SELECT 'STOCK_COUNT_UNCHANGED',
           COUNT(*), v_run_stock_count_before,
           CASE WHEN COUNT(*) = v_run_stock_count_before THEN 'PASS' ELSE 'FAIL' END
    FROM Stocks;

    INSERT INTO tmp_verify_checks
    SELECT 'MAPPING_COUNT_UNCHANGED',
           COUNT(*), v_run_mapping_count_before,
           CASE WHEN COUNT(*) = v_run_mapping_count_before THEN 'PASS' ELSE 'FAIL' END
    FROM StockMetadataIndustryMappings;

    INSERT INTO tmp_verify_checks
    SELECT 'STOCK_LOG_COUNT',
           COUNT(*), v_run_stock_reassigns,
           CASE WHEN COUNT(*) = v_run_stock_reassigns THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_stock_log
    WHERE RunId = TRIM(@normalization_run_id);

    INSERT INTO tmp_verify_checks
    SELECT 'MAPPING_LOG_COUNT',
           COUNT(*), v_run_mapping_reassigns,
           CASE WHEN COUNT(*) = v_run_mapping_reassigns THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_mapping_log
    WHERE RunId = TRIM(@normalization_run_id);

    INSERT INTO tmp_verify_checks
    SELECT 'SECTOR_LOG_COUNT',
           COUNT(*), v_run_sector_actions,
           CASE WHEN COUNT(*) = v_run_sector_actions THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_sector_log
    WHERE RunId = TRIM(@normalization_run_id);

    INSERT INTO tmp_verify_checks
    SELECT 'INDUSTRY_LOG_COUNT',
           COUNT(*), v_run_industry_actions,
           CASE WHEN COUNT(*) = v_run_industry_actions THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_industry_log
    WHERE RunId = TRIM(@normalization_run_id);

    INSERT INTO tmp_verify_checks
    SELECT 'TOTAL_LOG_COUNT',
           COUNT(*), v_run_expected_candidates,
           CASE WHEN COUNT(*) = v_run_expected_candidates THEN 'PASS' ELSE 'FAIL' END
    FROM (
        SELECT RunId FROM financeapp_classification_audit.classification_sector_log
        WHERE RunId = TRIM(@normalization_run_id)
        UNION ALL
        SELECT RunId FROM financeapp_classification_audit.classification_industry_log
        WHERE RunId = TRIM(@normalization_run_id)
        UNION ALL
        SELECT RunId FROM financeapp_classification_audit.classification_stock_log
        WHERE RunId = TRIM(@normalization_run_id)
        UNION ALL
        SELECT RunId FROM financeapp_classification_audit.classification_mapping_log
        WHERE RunId = TRIM(@normalization_run_id)
    ) logs;

    INSERT INTO tmp_verify_checks
    SELECT 'STOCK_LOG_STATE_MISMATCH',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_stock_log l
    LEFT JOIN Stocks st ON st.Id = l.StockId
    WHERE l.RunId = TRIM(@normalization_run_id)
      AND (
          st.Id IS NULL
          OR NOT (st.SectorId <=> l.NewSectorId)
          OR NOT (st.IndustryId <=> l.NewIndustryId)
          OR NOT (BINARY COALESCE(st.Ticker, '') <=> BINARY COALESCE(l.Ticker, ''))
          OR NOT (BINARY COALESCE(st.Exchange, '') <=> BINARY COALESCE(l.Exchange, ''))
          OR NOT (BINARY COALESCE(st.Isin, '') <=> BINARY COALESCE(l.Isin, ''))
      );

    INSERT INTO tmp_verify_checks
    SELECT 'MAPPING_LOG_STATE_MISMATCH',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_mapping_log l
    LEFT JOIN StockMetadataIndustryMappings m ON m.Id = l.MappingId
    WHERE l.RunId = TRIM(@normalization_run_id)
      AND (m.Id IS NULL OR m.IndustryId <> l.NewIndustryId);

    INSERT INTO tmp_verify_checks
    SELECT 'SECTOR_LOG_STATE_MISMATCH',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_sector_log l
    LEFT JOIN Sectors s ON s.Id = l.SectorId
    WHERE l.RunId = TRIM(@normalization_run_id)
      AND (
          (l.ChangeType = 'CREATED' AND s.Id IS NULL)
          OR (l.ChangeType <> 'CREATED' AND (
                 s.Id IS NULL
                 OR NOT (BINARY s.Name <=> BINARY l.NewName)
                 OR NOT (BINARY s.NormalizedName <=> BINARY l.NewNormalizedName)
                 OR s.IsArchived <> l.NewIsArchived
             ))
      );

    INSERT INTO tmp_verify_checks
    SELECT 'INDUSTRY_LOG_STATE_MISMATCH',
           COUNT(*), 0,
           CASE WHEN COUNT(*) = 0 THEN 'PASS' ELSE 'FAIL' END
    FROM financeapp_classification_audit.classification_industry_log l
    LEFT JOIN Industries i ON i.Id = l.IndustryId
    WHERE l.RunId = TRIM(@normalization_run_id)
      AND (
          (l.ChangeType = 'CREATED' AND i.Id IS NULL)
          OR (l.ChangeType <> 'CREATED' AND (
                 i.Id IS NULL
                 OR i.SectorId <> l.NewSectorId
                 OR NOT (BINARY i.Name <=> BINARY l.NewName)
                 OR NOT (BINARY i.NormalizedName <=> BINARY l.NewNormalizedName)
                 OR i.IsArchived <> l.NewIsArchived
             ))
      );

    SELECT CheckName, Observed, Expected, Status
    FROM tmp_verify_checks
    ORDER BY CheckName;

    -- Failing detail rows (must be empty).
    SELECT 'SECTOR' AS EntityType, cs.CanonicalSector AS EntityKey, 'Missing/archived/noncanonical survivor' AS Details
    FROM tmp_verify_canonical_sectors cs
    LEFT JOIN Sectors s ON BINARY s.Name = BINARY cs.CanonicalSector
    WHERE s.Id IS NULL
       OR s.IsArchived <> 0
       OR BINARY s.NormalizedName <> BINARY UPPER(TRIM(cs.CanonicalSector));

    SELECT 'INDUSTRY' AS EntityType, i.Id AS EntityId, i.Name AS Name, s.Name AS Sector, i.IsArchived
    FROM Industries i
    JOIN Sectors s ON s.Id = i.SectorId
    LEFT JOIN tmp_verify_canonical_industries ci
      ON BINARY ci.CanonicalSector = BINARY s.Name
     AND BINARY ci.CanonicalIndustry = BINARY i.Name
    WHERE i.IsArchived = 0
      AND (
          s.IsArchived <> 0
          OR ci.CanonicalIndustry IS NULL
          OR BINARY i.NormalizedName <> BINARY UPPER(TRIM(ci.CanonicalIndustry))
      );

    SELECT 'STOCK' AS EntityType, st.Id AS EntityId, st.Ticker, st.Exchange, st.SectorId, st.IndustryId
    FROM Stocks st
    LEFT JOIN Sectors s ON s.Id = st.SectorId
    LEFT JOIN Industries i ON i.Id = st.IndustryId
    WHERE (st.SectorId IS NOT NULL AND (s.Id IS NULL OR s.IsArchived <> 0))
       OR (st.IndustryId IS NOT NULL AND (i.Id IS NULL OR i.IsArchived <> 0))
       OR (st.IndustryId IS NOT NULL AND st.SectorId IS NULL)
       OR (st.IndustryId IS NOT NULL AND st.SectorId IS NOT NULL AND i.SectorId <> st.SectorId);

    SELECT 'STOCK_LOG' AS EntityType, l.StockId AS EntityId, l.Ticker, l.Exchange,
           l.NewSectorId, l.NewIndustryId, st.SectorId AS CurrentSectorId, st.IndustryId AS CurrentIndustryId
    FROM financeapp_classification_audit.classification_stock_log l
    LEFT JOIN Stocks st ON st.Id = l.StockId
    WHERE l.RunId = TRIM(@normalization_run_id)
      AND (
          st.Id IS NULL
          OR NOT (st.SectorId <=> l.NewSectorId)
          OR NOT (st.IndustryId <=> l.NewIndustryId)
          OR NOT (BINARY COALESCE(st.Ticker, '') <=> BINARY COALESCE(l.Ticker, ''))
          OR NOT (BINARY COALESCE(st.Exchange, '') <=> BINARY COALESCE(l.Exchange, ''))
          OR NOT (BINARY COALESCE(st.Isin, '') <=> BINARY COALESCE(l.Isin, ''))
      );

    SELECT COUNT(*) INTO v_fail_count
    FROM tmp_verify_checks
    WHERE Status <> 'PASS';

    IF v_fail_count > 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'VERIFY FAILED: one or more classification invariants failed; inspect checks/details above.';
    END IF;
END$$
DELIMITER ;

CALL financeapp_verify_classification_normalization();
DROP PROCEDURE financeapp_verify_classification_normalization;
