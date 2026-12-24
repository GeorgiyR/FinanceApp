-- ============================================================
-- 02-apply-normalization.sql - guarded canonical classification apply
-- ============================================================
-- Hard requirements:
--   * service is stopped and a verified DB backup exists
--   * 01-audit-preview.sql was reviewed and its CandidateCount,
--     CandidateChecksum and row counts copied below
--   * ReviewRequiredCount was 0
--
-- Updates only classification columns (Stocks.SectorId/IndustryId,
-- StockMetadataIndustryMappings.IndustryId/UpdatedAtUtc) and archives
-- legacy/unresolved Sector/Industry rows. It never changes Stock Id,
-- Ticker, Exchange, ISIN, WKN, TrackingStatus, prices, transactions,
-- portfolios, orders, index memberships or user tracking rows.
-- ============================================================

USE FinanceApp;

SET @confirm = 0;                              -- REQUIRED: set to 1
SET @ack_service_stopped = 0;                  -- REQUIRED: set to 1
SET @normalization_run_id = 'REPLACE_WITH_RUN_ID'; -- REQUIRED: stable id (e.g. UUID)
SET @applied_by = 'REPLACE_WITH_OPERATOR';     -- REQUIRED: operator name
SET @expected_candidate_count = -1;            -- REQUIRED: from preview
SET @expected_candidate_checksum = 'REPLACE_WITH_64_CHAR_SHA256'; -- REQUIRED: from preview
SET @expected_stock_count = -1;                -- REQUIRED: StockRowCount from preview
SET @expected_sector_count = -1;               -- REQUIRED: SectorRowCount from preview
SET @expected_industry_count = -1;             -- REQUIRED: IndustryRowCount from preview
SET @expected_mapping_count = -1;              -- REQUIRED: MappingRowCount from preview

DROP PROCEDURE IF EXISTS financeapp_apply_classification_normalization;
DELIMITER $$
CREATE PROCEDURE financeapp_apply_classification_normalization()
BEGIN
    DECLARE v_now DATETIME(6);
    DECLARE v_candidate_count INT DEFAULT 0;
    DECLARE v_observed_checksum CHAR(64) DEFAULT NULL;
    DECLARE v_review_count INT DEFAULT 0;
    DECLARE v_rows INT DEFAULT 0;
    DECLARE v_expected_rows INT DEFAULT 0;
    DECLARE v_log_count INT DEFAULT 0;
    DECLARE v_bad_count INT DEFAULT 0;
    DECLARE v_stock_count_before INT DEFAULT 0;
    DECLARE v_sector_count_before INT DEFAULT 0;
    DECLARE v_industry_count_before INT DEFAULT 0;
    DECLARE v_mapping_count_before INT DEFAULT 0;
    DECLARE v_required_tables INT DEFAULT 0;

    DECLARE EXIT HANDLER FOR SQLEXCEPTION
    BEGIN
        ROLLBACK;
        RESIGNAL;
    END;

    SET SESSION group_concat_max_len = 1000000;

    IF COALESCE(@confirm, 0) <> 1 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @confirm = 1 before applying classification normalization.';
    END IF;

    IF COALESCE(@ack_service_stopped, 0) <> 1 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @ack_service_stopped = 1 only after financeapp.service is stopped.';
    END IF;

    IF @normalization_run_id IS NULL
       OR TRIM(@normalization_run_id) = ''
       OR UPPER(TRIM(@normalization_run_id)) = 'REPLACE_WITH_RUN_ID' THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @normalization_run_id to an explicit run identifier.';
    END IF;

    IF @applied_by IS NULL
       OR TRIM(@applied_by) = ''
       OR UPPER(TRIM(@applied_by)) = 'REPLACE_WITH_OPERATOR' THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @applied_by to the operator identity.';
    END IF;

    IF COALESCE(@expected_candidate_count, -1) <= 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @expected_candidate_count (> 0) from preview output.';
    END IF;

    IF @expected_candidate_checksum IS NULL
       OR LENGTH(TRIM(@expected_candidate_checksum)) <> 64
       OR UPPER(TRIM(@expected_candidate_checksum)) = 'REPLACE_WITH_64_CHAR_SHA256' THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @expected_candidate_checksum to the 64-char SHA256 from preview.';
    END IF;

    IF COALESCE(@expected_stock_count, -1) < 0
       OR COALESCE(@expected_sector_count, -1) < 0
       OR COALESCE(@expected_industry_count, -1) < 0
       OR COALESCE(@expected_mapping_count, -1) < 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set expected row counts from preview output.';
    END IF;

    SELECT COUNT(*) INTO v_required_tables
    FROM information_schema.tables
    WHERE table_schema = DATABASE()
      AND table_name IN ('Sectors', 'Industries', 'Stocks', 'StockMetadataIndustryMappings');

    IF v_required_tables <> 4 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: required classification tables are missing in the target database.';
    END IF;

    CREATE DATABASE IF NOT EXISTS financeapp_classification_audit
        CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;

    CREATE TABLE IF NOT EXISTS financeapp_classification_audit.classification_normalization_runs (
        RunId VARCHAR(64) NOT NULL PRIMARY KEY,
        ExpectedCandidateCount INT NOT NULL,
        ObservedCandidateCount INT NOT NULL,
        ExpectedCandidateChecksum CHAR(64) NOT NULL,
        ObservedCandidateChecksum CHAR(64) NOT NULL,
        ReviewRequiredCount INT NOT NULL,
        StockCountBefore INT NOT NULL,
        SectorCountBefore INT NOT NULL,
        IndustryCountBefore INT NOT NULL,
        MappingCountBefore INT NOT NULL,
        StockReassignCount INT NOT NULL,
        MappingReassignCount INT NOT NULL,
        SectorActionsCount INT NOT NULL,
        IndustryActionsCount INT NOT NULL,
        ServiceStoppedAck TINYINT(1) NOT NULL,
        AppliedBy VARCHAR(128) NULL,
        AppliedAtUtc DATETIME(6) NOT NULL,
        RolledBackAtUtc DATETIME(6) NULL,
        RolledBackBy VARCHAR(128) NULL
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

    CREATE TABLE IF NOT EXISTS financeapp_classification_audit.classification_sector_log (
        Id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
        RunId VARCHAR(64) NOT NULL,
        SectorId INT NOT NULL,
        ChangeType VARCHAR(16) NOT NULL,
        OldName VARCHAR(200) NULL,
        OldNormalizedName VARCHAR(200) NULL,
        OldIsArchived TINYINT(1) NULL,
        OldUpdatedAtUtc DATETIME(6) NULL,
        NewName VARCHAR(200) NULL,
        NewNormalizedName VARCHAR(200) NULL,
        NewIsArchived TINYINT(1) NULL,
        NewUpdatedAtUtc DATETIME(6) NULL,
        LoggedAtUtc DATETIME(6) NOT NULL,
        UNIQUE KEY ux_cls_sector_log_run_sector (RunId, SectorId),
        CONSTRAINT fk_cls_sector_log_run FOREIGN KEY (RunId)
            REFERENCES financeapp_classification_audit.classification_normalization_runs (RunId)
            ON DELETE RESTRICT ON UPDATE RESTRICT
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

    CREATE TABLE IF NOT EXISTS financeapp_classification_audit.classification_industry_log (
        Id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
        RunId VARCHAR(64) NOT NULL,
        IndustryId INT NOT NULL,
        ChangeType VARCHAR(16) NOT NULL,
        OldSectorId INT NULL,
        OldName VARCHAR(200) NULL,
        OldNormalizedName VARCHAR(200) NULL,
        OldIsArchived TINYINT(1) NULL,
        OldUpdatedAtUtc DATETIME(6) NULL,
        NewSectorId INT NULL,
        NewName VARCHAR(200) NULL,
        NewNormalizedName VARCHAR(200) NULL,
        NewIsArchived TINYINT(1) NULL,
        NewUpdatedAtUtc DATETIME(6) NULL,
        LoggedAtUtc DATETIME(6) NOT NULL,
        UNIQUE KEY ux_cls_industry_log_run_industry (RunId, IndustryId),
        CONSTRAINT fk_cls_industry_log_run FOREIGN KEY (RunId)
            REFERENCES financeapp_classification_audit.classification_normalization_runs (RunId)
            ON DELETE RESTRICT ON UPDATE RESTRICT
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

    CREATE TABLE IF NOT EXISTS financeapp_classification_audit.classification_stock_log (
        Id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
        RunId VARCHAR(64) NOT NULL,
        StockId INT NOT NULL,
        Ticker VARCHAR(20) NULL,
        Exchange VARCHAR(32) NULL,
        Isin VARCHAR(12) NULL,
        OldSectorId INT NULL,
        OldIndustryId INT NULL,
        NewSectorId INT NULL,
        NewIndustryId INT NULL,
        ChangeReason VARCHAR(80) NOT NULL,
        LoggedAtUtc DATETIME(6) NOT NULL,
        UNIQUE KEY ux_cls_stock_log_run_stock (RunId, StockId),
        CONSTRAINT fk_cls_stock_log_run FOREIGN KEY (RunId)
            REFERENCES financeapp_classification_audit.classification_normalization_runs (RunId)
            ON DELETE RESTRICT ON UPDATE RESTRICT
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

    CREATE TABLE IF NOT EXISTS financeapp_classification_audit.classification_mapping_log (
        Id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
        RunId VARCHAR(64) NOT NULL,
        MappingId INT NOT NULL,
        OldIndustryId INT NOT NULL,
        NewIndustryId INT NOT NULL,
        OldUpdatedAtUtc DATETIME(6) NOT NULL,
        NewUpdatedAtUtc DATETIME(6) NOT NULL,
        LoggedAtUtc DATETIME(6) NOT NULL,
        UNIQUE KEY ux_cls_mapping_log_run_mapping (RunId, MappingId),
        CONSTRAINT fk_cls_mapping_log_run FOREIGN KEY (RunId)
            REFERENCES financeapp_classification_audit.classification_normalization_runs (RunId)
            ON DELETE RESTRICT ON UPDATE RESTRICT
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

    IF EXISTS (
        SELECT 1 FROM financeapp_classification_audit.classification_normalization_runs
        WHERE RunId = TRIM(@normalization_run_id)
    ) THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: this normalization RunId already exists. Use a new run id.';
    END IF;

    START TRANSACTION;

-- BEGIN NORMALIZATION_PLAN
DROP TEMPORARY TABLE IF EXISTS tmp_label_map;
CREATE TEMPORARY TABLE tmp_label_map (
    LabelKey VARCHAR(200) NOT NULL PRIMARY KEY,
    CanonicalSector VARCHAR(100) NOT NULL,
    CanonicalIndustry VARCHAR(200) NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

INSERT INTO tmp_label_map (LabelKey, CanonicalSector, CanonicalIndustry) VALUES
('COMMUNICATION SERVICES', 'Communication Services', NULL),
('CONSUMER DISCRETIONARY', 'Consumer Discretionary', NULL),
('CONSUMER STAPLES', 'Consumer Staples', NULL),
('ENERGY', 'Energy', NULL),
('FINANCIALS', 'Financials', NULL),
('HEALTH CARE', 'Health Care', NULL),
('INDUSTRIALS', 'Industrials', NULL),
('INFORMATION TECHNOLOGY', 'Information Technology', NULL),
('MATERIALS', 'Materials', NULL),
('REAL ESTATE', 'Real Estate', 'Real Estate'),
('UTILITIES', 'Utilities', NULL),
('MEDIA', 'Communication Services', 'Media'),
('TELECOMMUNICATIONS', 'Communication Services', 'Telecommunications'),
('AUTOMOBILES AND PARTS', 'Consumer Discretionary', 'Automobiles and Parts'),
('CONSUMER SERVICES', 'Consumer Discretionary', 'Consumer Services'),
('HOUSEHOLD GOODS AND HOME CONSTRUCTION', 'Consumer Discretionary', 'Household Goods and Home Construction'),
('LEISURE GOODS', 'Consumer Discretionary', 'Leisure Goods'),
('PERSONAL GOODS', 'Consumer Discretionary', 'Personal Goods'),
('RETAIL', 'Consumer Discretionary', 'Retail'),
('TRAVEL AND LEISURE', 'Consumer Discretionary', 'Travel and Leisure'),
('BEVERAGES', 'Consumer Staples', 'Beverages'),
('FOOD PRODUCERS', 'Consumer Staples', 'Food Producers'),
('PERSONAL CARE, DRUG AND GROCERY STORES', 'Consumer Staples', 'Personal Care, Drug and Grocery Stores'),
('TOBACCO', 'Consumer Staples', 'Tobacco'),
('OIL & GAS', 'Energy', 'Oil & Gas'),
('BANKS', 'Financials', 'Banks'),
('CLOSED END INVESTMENTS', 'Financials', 'Closed End Investments'),
('FINANCIAL SERVICES', 'Financials', 'Financial Services'),
('INSURANCE', 'Financials', 'Insurance'),
('INVESTMENT BANKING AND BROKERAGE SERVICES', 'Financials', 'Investment Banking and Brokerage Services'),
('MEDICAL EQUIPMENT AND SERVICES', 'Health Care', 'Medical Equipment and Services'),
('PHARMACEUTICALS', 'Health Care', 'Pharmaceuticals'),
('AEROSPACE AND DEFENSE', 'Industrials', 'Aerospace and Defense'),
('CONSTRUCTION AND MATERIALS', 'Industrials', 'Construction and Materials'),
('ELECTRONIC AND ELECTRICAL EQUIPMENT', 'Industrials', 'Electronic and Electrical Equipment'),
('GENERAL INDUSTRIALS', 'Industrials', 'General Industrials'),
('INDUSTRIAL ENGINEERING', 'Industrials', 'Industrial Engineering'),
('INDUSTRIAL SUPPORT SERVICES', 'Industrials', 'Industrial Support Services'),
('SEMICONDUCTORS', 'Information Technology', 'Semiconductors'),
('SOFTWARE AND COMPUTER SERVICES', 'Information Technology', 'Software and Computer Services'),
('TECHNOLOGY HARDWARE AND EQUIPMENT', 'Information Technology', 'Technology Hardware and Equipment'),
('CHEMICALS', 'Materials', 'Chemicals'),
('MINING AND METALS', 'Materials', 'Mining and Metals'),
('REAL ESTATE INVESTMENT TRUSTS', 'Real Estate', 'Real Estate Investment Trusts'),
('ELECTRICITY', 'Utilities', 'Electricity'),
('GAS, WATER AND MULTI-UTILITIES', 'Utilities', 'Gas, Water and Multi-utilities'),
('HEALTHCARE', 'Health Care', NULL),
('TECHNOLOGY', 'Information Technology', NULL),
('BASIC MATERIALS', 'Materials', NULL),
('CONSUMER CYCLICAL', 'Consumer Discretionary', NULL),
('CONSUMER DEFENSIVE', 'Consumer Staples', NULL),
('OIL', 'Energy', 'Oil & Gas'),
('BANKEN', 'Financials', 'Banks'),
('GOLD', 'Materials', 'Mining and Metals'),
('WOLFRAM', 'Materials', 'Mining and Metals'),
('SILBER', 'Materials', 'Mining and Metals'),
('URAN', 'Materials', 'Mining and Metals'),
('FINANCE AND CREDIT SERVICES', 'Financials', 'Financial Services'),
('INDUSTRIAL METALS AND MINING', 'Materials', 'Mining and Metals'),
('LIFE INSURANCE', 'Financials', 'Insurance'),
('NON-LIFE INSURANCE', 'Financials', 'Insurance'),
('NON-RENEWABLE ENERGY', 'Energy', 'Oil & Gas'),
('PHARMACEUTICALS, BIOTECHNOLOGY AND MARIJUANA PRODUCERS', 'Health Care', 'Pharmaceuticals'),
('PRECIOUS METALS AND MINING', 'Materials', 'Mining and Metals'),
('TELECOMMUNICATIONS SERVICE PROVIDERS', 'Communication Services', 'Telecommunications'),
('RETAILERS', 'Consumer Discretionary', 'Retail'),
('BASIC RESOURCES', 'Materials', 'Mining and Metals'),
('CONSUMER PRODUCTS AND SERVICES', 'Consumer Discretionary', NULL),
('FOOD, BEVERAGE AND TOBACCO', 'Consumer Staples', NULL),
('INDUSTRIAL GOODS AND SERVICES', 'Industrials', NULL),
('BANK', 'Financials', 'Banks'),
('VERSICHERUNG', 'Financials', 'Insurance'),
('INFORMATIONSSICHERHEIT', 'Information Technology', 'Software and Computer Services'),
('DATA-CENTER NETWORKING', 'Information Technology', 'Technology Hardware and Equipment'),
('SOFTWARE DEVELOPMENT', 'Information Technology', 'Software and Computer Services'),
('IT SERVICES & CONSULTING', 'Information Technology', 'Software and Computer Services'),
('CLOUD COMPUTING', 'Information Technology', 'Software and Computer Services'),
('DATA MANAGEMENT & ANALYTICS', 'Information Technology', 'Software and Computer Services'),
('ARTIFICIAL INTELLIGENCE & MACHINE LEARNING', 'Information Technology', 'Software and Computer Services'),
('ENTERPRISE SOFTWARE / ERP', 'Information Technology', 'Software and Computer Services'),
('IT OUTSOURCING', 'Information Technology', 'Software and Computer Services'),
('HARDWARE & COMPUTER SYSTEMS', 'Information Technology', 'Technology Hardware and Equipment');

DROP TEMPORARY TABLE IF EXISTS tmp_canonical_sectors;
CREATE TEMPORARY TABLE tmp_canonical_sectors (
    CanonicalSector VARCHAR(100) NOT NULL PRIMARY KEY,
    SortOrder INT NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_canonical_sectors (CanonicalSector, SortOrder) VALUES
('Communication Services', 10), ('Consumer Discretionary', 20), ('Consumer Staples', 30),
('Energy', 40), ('Financials', 50), ('Health Care', 60), ('Industrials', 70),
('Information Technology', 80), ('Materials', 90), ('Real Estate', 100), ('Utilities', 110);

DROP TEMPORARY TABLE IF EXISTS tmp_canonical_industries;
CREATE TEMPORARY TABLE tmp_canonical_industries (
    CanonicalSector VARCHAR(100) NOT NULL,
    CanonicalIndustry VARCHAR(200) NOT NULL,
    SortOrder INT NOT NULL,
    PRIMARY KEY (CanonicalSector, CanonicalIndustry)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_canonical_industries (CanonicalSector, CanonicalIndustry, SortOrder) VALUES
('Communication Services', 'Media', 10), ('Communication Services', 'Telecommunications', 20),
('Consumer Discretionary', 'Automobiles and Parts', 10), ('Consumer Discretionary', 'Consumer Services', 20),
('Consumer Discretionary', 'Household Goods and Home Construction', 30),
('Consumer Discretionary', 'Leisure Goods', 40), ('Consumer Discretionary', 'Personal Goods', 50),
('Consumer Discretionary', 'Retail', 60), ('Consumer Discretionary', 'Travel and Leisure', 70),
('Consumer Staples', 'Beverages', 10), ('Consumer Staples', 'Food Producers', 20),
('Consumer Staples', 'Personal Care, Drug and Grocery Stores', 30), ('Consumer Staples', 'Tobacco', 40),
('Energy', 'Oil & Gas', 10),
('Financials', 'Banks', 10), ('Financials', 'Closed End Investments', 20),
('Financials', 'Financial Services', 30), ('Financials', 'Insurance', 40),
('Financials', 'Investment Banking and Brokerage Services', 50),
('Health Care', 'Medical Equipment and Services', 10), ('Health Care', 'Pharmaceuticals', 20),
('Industrials', 'Aerospace and Defense', 10), ('Industrials', 'Construction and Materials', 20),
('Industrials', 'Electronic and Electrical Equipment', 30), ('Industrials', 'General Industrials', 40),
('Industrials', 'Industrial Engineering', 50), ('Industrials', 'Industrial Support Services', 60),
('Information Technology', 'Semiconductors', 10),
('Information Technology', 'Software and Computer Services', 20),
('Information Technology', 'Technology Hardware and Equipment', 30),
('Materials', 'Chemicals', 10), ('Materials', 'Mining and Metals', 20),
('Real Estate', 'Real Estate', 10), ('Real Estate', 'Real Estate Investment Trusts', 20),
('Utilities', 'Electricity', 10), ('Utilities', 'Gas, Water and Multi-utilities', 20);

-- Operator-reviewed per-stock exceptions. Med is intentionally NOT mapped globally.
-- Identities are validated by Ticker + Exchange (+ expected ISIN when set).
DROP TEMPORARY TABLE IF EXISTS tmp_stock_exception_input;
CREATE TEMPORARY TABLE tmp_stock_exception_input (
    ExceptionKey VARCHAR(200) NOT NULL PRIMARY KEY,
    TickerKey VARCHAR(20) NOT NULL,
    ExchangeKey VARCHAR(32) NOT NULL,
    ExpectedIsin VARCHAR(12) NULL,
    CanonicalSector VARCHAR(100) NOT NULL,
    CanonicalIndustry VARCHAR(200) NOT NULL,
    Reason VARCHAR(200) NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_stock_exception_input VALUES
('FCX|NYSE|US35671D8570', 'FCX', 'NYSE', 'US35671D8570', 'Materials', 'Mining and Metals', 'Med per-company review'),
('FPMB|FRANKFURT|US35671D8570', 'FPMB', 'FRANKFURT', 'US35671D8570', 'Materials', 'Mining and Metals', 'Med per-company review');

DROP TEMPORARY TABLE IF EXISTS tmp_sector_resolution;
CREATE TEMPORARY TABLE tmp_sector_resolution (
    SectorId INT NOT NULL PRIMARY KEY,
    SectorName VARCHAR(200) NULL,
    SectorNormalizedName VARCHAR(200) NULL,
    IsArchived TINYINT(1) NOT NULL,
    MatchedCanonicalSector VARCHAR(100) NULL,
    MatchedCanonicalIndustry VARCHAR(200) NULL,
    Role VARCHAR(20) NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_sector_resolution
SELECT
    s.Id,
    s.Name,
    s.NormalizedName,
    s.IsArchived,
    lm.CanonicalSector AS MatchedCanonicalSector,
    lm.CanonicalIndustry AS MatchedCanonicalIndustry,
    CASE
        WHEN lm.CanonicalSector IS NULL THEN 'UNRESOLVED'
        WHEN UPPER(TRIM(s.NormalizedName)) = UPPER(TRIM(lm.CanonicalSector)) THEN 'SURVIVOR'
        ELSE 'ALIAS'
    END AS Role
FROM Sectors s
LEFT JOIN tmp_label_map lm
    ON lm.LabelKey = UPPER(TRIM(s.NormalizedName))
    OR lm.LabelKey = UPPER(TRIM(s.Name));

DROP TEMPORARY TABLE IF EXISTS tmp_sector_survivor;
CREATE TEMPORARY TABLE tmp_sector_survivor (
    CanonicalSector VARCHAR(100) NOT NULL PRIMARY KEY,
    SurvivorSectorId INT NULL,
    SurvivorName VARCHAR(200) NULL,
    SurvivorNormalizedName VARCHAR(200) NULL,
    SurvivorIsArchived TINYINT(1) NULL,
    SurvivorUpdatedAtUtc DATETIME(6) NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_sector_survivor
SELECT cs.CanonicalSector, r.SectorId, s.Name, s.NormalizedName, s.IsArchived, s.UpdatedAtUtc
FROM tmp_canonical_sectors cs
LEFT JOIN tmp_sector_resolution r
    ON r.Role = 'SURVIVOR' AND r.MatchedCanonicalSector = cs.CanonicalSector
LEFT JOIN Sectors s ON s.Id = r.SectorId;

DROP TEMPORARY TABLE IF EXISTS tmp_industry_resolution;
CREATE TEMPORARY TABLE tmp_industry_resolution (
    IndustryId INT NOT NULL PRIMARY KEY,
    SectorId INT NOT NULL,
    IndustryName VARCHAR(200) NOT NULL,
    IndustryNormalizedName VARCHAR(200) NOT NULL,
    IsArchived TINYINT(1) NOT NULL,
    MatchedCanonicalSector VARCHAR(100) NULL,
    MatchedCanonicalIndustry VARCHAR(200) NULL,
    Role VARCHAR(20) NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_industry_resolution
SELECT
    i.Id,
    i.SectorId,
    i.Name,
    i.NormalizedName,
    i.IsArchived,
    mapped.CanonicalSector,
    mapped.CanonicalIndustry,
    CASE
        WHEN mapped.CanonicalIndustry IS NULL THEN 'UNRESOLVED'
        WHEN i.SectorId = ss.SurvivorSectorId
             AND UPPER(TRIM(i.NormalizedName)) = UPPER(TRIM(mapped.CanonicalIndustry)) THEN 'SURVIVOR'
        ELSE 'ALIAS'
    END AS Role
FROM Industries i
LEFT JOIN (
    SELECT x.Id AS IndustryId,
           lm.CanonicalSector,
           lm.CanonicalIndustry
    FROM Industries x
    LEFT JOIN tmp_label_map lm
        ON lm.LabelKey = UPPER(TRIM(x.NormalizedName))
        OR lm.LabelKey = UPPER(TRIM(x.Name))
) mapped ON mapped.IndustryId = i.Id
LEFT JOIN tmp_sector_survivor ss ON ss.CanonicalSector = mapped.CanonicalSector;

DROP TEMPORARY TABLE IF EXISTS tmp_stock_exception_matches;
CREATE TEMPORARY TABLE tmp_stock_exception_matches (
    StockId INT NOT NULL,
    ExceptionKey VARCHAR(200) NOT NULL,
    CanonicalSector VARCHAR(100) NOT NULL,
    CanonicalIndustry VARCHAR(200) NOT NULL,
    UseException TINYINT(1) NOT NULL,
    TargetIsCanonical TINYINT(1) NOT NULL,
    Reason VARCHAR(200) NOT NULL,
    INDEX ix_stock (StockId),
    INDEX ix_exception (ExceptionKey)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_stock_exception_matches
SELECT
    s.Id,
    e.ExceptionKey,
    e.CanonicalSector,
    e.CanonicalIndustry,
    CASE WHEN r.IndustryId IS NOT NULL AND r.Role = 'UNRESOLVED' THEN 1 ELSE 0 END,
    CASE WHEN ci.CanonicalIndustry IS NOT NULL THEN 1 ELSE 0 END,
    e.Reason
FROM tmp_stock_exception_input e
JOIN Stocks s
  ON UPPER(TRIM(s.Ticker)) = e.TickerKey
 AND UPPER(TRIM(s.Exchange)) = e.ExchangeKey
 AND (e.ExpectedIsin IS NULL OR UPPER(TRIM(COALESCE(s.Isin, ''))) = e.ExpectedIsin)
LEFT JOIN tmp_industry_resolution r ON r.IndustryId = s.IndustryId
LEFT JOIN tmp_canonical_industries ci
  ON ci.CanonicalSector = e.CanonicalSector AND ci.CanonicalIndustry = e.CanonicalIndustry;

DROP TEMPORARY TABLE IF EXISTS tmp_stock_exception_primary;
CREATE TEMPORARY TABLE tmp_stock_exception_primary (
    StockId INT NOT NULL PRIMARY KEY,
    ExceptionKey VARCHAR(200) NOT NULL,
    CanonicalSector VARCHAR(100) NOT NULL,
    CanonicalIndustry VARCHAR(200) NOT NULL,
    UseException TINYINT(1) NOT NULL,
    TargetIsCanonical TINYINT(1) NOT NULL,
    StockMatchCount INT NOT NULL,
    ExceptionMatchCount INT NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_stock_exception_primary
SELECT StockId, ExceptionKey, CanonicalSector, CanonicalIndustry, UseException, TargetIsCanonical,
       StockMatchCount, ExceptionMatchCount
FROM (
    SELECT
        em.StockId,
        em.ExceptionKey,
        em.CanonicalSector,
        em.CanonicalIndustry,
        em.UseException,
        em.TargetIsCanonical,
        COUNT(*) OVER (PARTITION BY em.StockId) AS StockMatchCount,
        COUNT(*) OVER (PARTITION BY em.ExceptionKey) AS ExceptionMatchCount,
        ROW_NUMBER() OVER (PARTITION BY em.StockId ORDER BY em.ExceptionKey) AS rn
    FROM tmp_stock_exception_matches em
) ranked
WHERE rn = 1;

DROP TEMPORARY TABLE IF EXISTS tmp_industry_needed_targets;
CREATE TEMPORARY TABLE tmp_industry_needed_targets (
    TargetSector VARCHAR(100) NOT NULL,
    TargetIndustry VARCHAR(200) NOT NULL,
    PRIMARY KEY (TargetSector, TargetIndustry)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT IGNORE INTO tmp_industry_needed_targets
SELECT DISTINCT r.MatchedCanonicalSector, r.MatchedCanonicalIndustry
FROM tmp_industry_resolution r
WHERE r.MatchedCanonicalSector IS NOT NULL
  AND r.MatchedCanonicalIndustry IS NOT NULL
  AND (
      r.IsArchived = 0
      OR EXISTS (SELECT 1 FROM Stocks s WHERE s.IndustryId = r.IndustryId)
      OR EXISTS (SELECT 1 FROM StockMetadataIndustryMappings m WHERE m.IndustryId = r.IndustryId)
  );
INSERT IGNORE INTO tmp_industry_needed_targets
SELECT DISTINCT em.CanonicalSector, em.CanonicalIndustry
FROM tmp_stock_exception_primary em
WHERE em.UseException = 1 AND em.TargetIsCanonical = 1
  AND em.StockMatchCount = 1 AND em.ExceptionMatchCount = 1;

DROP TEMPORARY TABLE IF EXISTS tmp_stock_plan;
CREATE TEMPORARY TABLE tmp_stock_plan (
    StockId INT NOT NULL PRIMARY KEY,
    Ticker VARCHAR(20) NULL,
    Exchange VARCHAR(32) NULL,
    Isin VARCHAR(12) NULL,
    OldSectorId INT NULL,
    OldIndustryId INT NULL,
    TargetSector VARCHAR(100) NULL,
    TargetIndustry VARCHAR(200) NULL,
    UseException TINYINT(1) NOT NULL,
    BlockedReview TINYINT(1) NOT NULL,
    ReviewReason VARCHAR(255) NULL,
    WillChange TINYINT(1) NOT NULL DEFAULT 0
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_stock_plan
SELECT
    src.StockId, src.Ticker, src.Exchange, src.Isin, src.OldSectorId, src.OldIndustryId,
    CASE
        WHEN src.ExceptionApplied = 1 THEN src.ExceptionSector
        WHEN src.OldIndustryId IS NOT NULL THEN src.OldIndustryTargetSector
        WHEN src.OldSectorId IS NOT NULL THEN src.OldSectorTarget
        ELSE NULL
    END AS TargetSector,
    CASE
        WHEN src.ExceptionApplied = 1 THEN src.ExceptionIndustry
        WHEN src.OldIndustryId IS NOT NULL THEN src.OldIndustryTargetIndustry
        WHEN src.OldSectorId IS NOT NULL AND src.OldSectorRole = 'ALIAS' THEN src.OldSectorIndustryTarget
        ELSE NULL
    END AS TargetIndustry,
    src.ExceptionApplied,
    CASE
        WHEN src.ExceptionInvalid = 1 THEN 1
        WHEN src.ExceptionApplied = 1 THEN 0
        WHEN src.OldIndustryId IS NOT NULL AND src.OldIndustryTargetSector IS NULL THEN 1
        WHEN src.OldIndustryId IS NULL AND src.OldSectorId IS NOT NULL AND src.OldSectorTarget IS NULL THEN 1
        ELSE 0
    END AS BlockedReview,
    CASE
        WHEN src.ExceptionInvalid = 1 THEN 'Manual per-stock exception is ambiguous or has a non-canonical target.'
        WHEN src.ExceptionApplied = 1 THEN NULL
        WHEN src.OldIndustryId IS NOT NULL AND src.OldIndustryTargetSector IS NULL THEN 'Unresolved non-canonical industry requires manual review.'
        WHEN src.OldIndustryId IS NULL AND src.OldSectorId IS NOT NULL AND src.OldSectorTarget IS NULL THEN 'Unresolved non-canonical sector requires manual review.'
        ELSE NULL
    END AS ReviewReason,
    0
FROM (
    SELECT
        s.Id AS StockId,
        s.Ticker,
        s.Exchange,
        s.Isin,
        s.SectorId AS OldSectorId,
        s.IndustryId AS OldIndustryId,
        sr.Role AS OldSectorRole,
        sr.MatchedCanonicalSector AS OldSectorTarget,
        sr.MatchedCanonicalIndustry AS OldSectorIndustryTarget,
        ir.MatchedCanonicalSector AS OldIndustryTargetSector,
        ir.MatchedCanonicalIndustry AS OldIndustryTargetIndustry,
        em.CanonicalSector AS ExceptionSector,
        em.CanonicalIndustry AS ExceptionIndustry,
        CASE
            WHEN em.StockId IS NOT NULL
             AND em.UseException = 1
             AND em.TargetIsCanonical = 1
             AND em.StockMatchCount = 1
             AND em.ExceptionMatchCount = 1
            THEN 1 ELSE 0
        END AS ExceptionApplied,
        CASE
            WHEN em.StockId IS NOT NULL
             AND em.UseException = 1
             AND NOT (em.TargetIsCanonical = 1 AND em.StockMatchCount = 1 AND em.ExceptionMatchCount = 1)
            THEN 1 ELSE 0
        END AS ExceptionInvalid
    FROM Stocks s
    LEFT JOIN tmp_industry_resolution ir ON ir.IndustryId = s.IndustryId
    LEFT JOIN tmp_sector_resolution sr ON sr.SectorId = s.SectorId
    LEFT JOIN tmp_stock_exception_primary em ON em.StockId = s.Id
) src;

INSERT IGNORE INTO tmp_industry_needed_targets
SELECT DISTINCT sp.TargetSector, sp.TargetIndustry
FROM tmp_stock_plan sp
WHERE sp.BlockedReview = 0
  AND sp.TargetSector IS NOT NULL
  AND sp.TargetIndustry IS NOT NULL;

DROP TEMPORARY TABLE IF EXISTS tmp_industry_target_survivor;
CREATE TEMPORARY TABLE tmp_industry_target_survivor (
    TargetSector VARCHAR(100) NOT NULL,
    TargetIndustry VARCHAR(200) NOT NULL,
    SurvivorIndustryId INT NULL,
    SurvivorName VARCHAR(200) NULL,
    SurvivorNormalizedName VARCHAR(200) NULL,
    SurvivorIsArchived TINYINT(1) NULL,
    SurvivorUpdatedAtUtc DATETIME(6) NULL,
    PRIMARY KEY (TargetSector, TargetIndustry)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_industry_target_survivor
SELECT nt.TargetSector, nt.TargetIndustry, r.IndustryId, i.Name, i.NormalizedName, i.IsArchived, i.UpdatedAtUtc
FROM tmp_industry_needed_targets nt
LEFT JOIN tmp_industry_resolution r
  ON r.Role = 'SURVIVOR'
 AND r.MatchedCanonicalSector = nt.TargetSector
 AND r.MatchedCanonicalIndustry = nt.TargetIndustry
LEFT JOIN Industries i ON i.Id = r.IndustryId;

UPDATE tmp_stock_plan sp
LEFT JOIN tmp_sector_survivor ss
  ON ss.CanonicalSector = sp.TargetSector
LEFT JOIN tmp_industry_target_survivor ti
  ON ti.TargetSector = sp.TargetSector AND ti.TargetIndustry = sp.TargetIndustry
SET sp.WillChange = CASE
    WHEN sp.BlockedReview = 1 THEN 0
    WHEN sp.TargetSector IS NULL THEN CASE WHEN sp.OldSectorId IS NOT NULL OR sp.OldIndustryId IS NOT NULL THEN 1 ELSE 0 END
    WHEN ss.SurvivorSectorId IS NULL OR sp.OldSectorId IS NULL OR sp.OldSectorId <> ss.SurvivorSectorId THEN 1
    WHEN sp.TargetIndustry IS NULL THEN CASE WHEN sp.OldIndustryId IS NOT NULL THEN 1 ELSE 0 END
    WHEN ti.SurvivorIndustryId IS NULL OR sp.OldIndustryId IS NULL OR sp.OldIndustryId <> ti.SurvivorIndustryId THEN 1
    ELSE 0
END;

DROP TEMPORARY TABLE IF EXISTS tmp_mapping_plan;
CREATE TEMPORARY TABLE tmp_mapping_plan (
    MappingId INT NOT NULL PRIMARY KEY,
    OldIndustryId INT NOT NULL,
    OldUpdatedAtUtc DATETIME(6) NOT NULL,
    TargetSector VARCHAR(100) NULL,
    TargetIndustry VARCHAR(200) NULL,
    BlockedReview TINYINT(1) NOT NULL,
    ReviewReason VARCHAR(255) NULL,
    WillChange TINYINT(1) NOT NULL DEFAULT 0
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_mapping_plan
SELECT
    m.Id,
    m.IndustryId,
    m.UpdatedAtUtc,
    r.MatchedCanonicalSector,
    r.MatchedCanonicalIndustry,
    CASE WHEN r.MatchedCanonicalIndustry IS NULL THEN 1 ELSE 0 END,
    CASE WHEN r.MatchedCanonicalIndustry IS NULL THEN 'Mapping points to unresolved non-canonical industry.' ELSE NULL END,
    0
FROM StockMetadataIndustryMappings m
LEFT JOIN tmp_industry_resolution r ON r.IndustryId = m.IndustryId;

UPDATE tmp_mapping_plan mp
LEFT JOIN tmp_industry_target_survivor ti
  ON ti.TargetSector = mp.TargetSector AND ti.TargetIndustry = mp.TargetIndustry
SET mp.WillChange = CASE
    WHEN mp.BlockedReview = 1 THEN 0
    WHEN ti.SurvivorIndustryId IS NULL OR mp.OldIndustryId <> ti.SurvivorIndustryId THEN 1
    ELSE 0
END;

DROP TEMPORARY TABLE IF EXISTS tmp_review_items;
CREATE TEMPORARY TABLE tmp_review_items (
    ReviewKey VARCHAR(120) NOT NULL PRIMARY KEY,
    ReviewType VARCHAR(40) NOT NULL,
    EntityId INT NULL,
    Details VARCHAR(500) NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
INSERT INTO tmp_review_items
SELECT CONCAT('STOCK:', sp.StockId), 'STOCK', sp.StockId,
       CONCAT(COALESCE(sp.Ticker, ''), ' ', COALESCE(sp.Exchange, ''), ': ', COALESCE(sp.ReviewReason, 'Review required.'))
FROM tmp_stock_plan sp WHERE sp.BlockedReview = 1;
INSERT INTO tmp_review_items
SELECT CONCAT('MAPPING:', mp.MappingId), 'MAPPING', mp.MappingId,
       CONCAT('Mapping ', mp.MappingId, ': ', COALESCE(mp.ReviewReason, 'Review required.'))
FROM tmp_mapping_plan mp WHERE mp.BlockedReview = 1;

DROP TEMPORARY TABLE IF EXISTS tmp_candidate_snapshot;
CREATE TEMPORARY TABLE tmp_candidate_snapshot (
    CandidateType VARCHAR(32) NOT NULL,
    EntityKey VARCHAR(400) NOT NULL PRIMARY KEY,
    EntityId INT NULL,
    TargetSector VARCHAR(100) NULL,
    TargetIndustry VARCHAR(200) NULL,
    Reason VARCHAR(80) NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

INSERT INTO tmp_candidate_snapshot
SELECT 'CREATE_SECTOR', CONCAT('SECTOR:NEW:', cs.CanonicalSector), NULL, cs.CanonicalSector, NULL, 'CREATE_CANONICAL_SECTOR'
FROM tmp_canonical_sectors cs
JOIN tmp_sector_survivor ss ON ss.CanonicalSector = cs.CanonicalSector
WHERE ss.SurvivorSectorId IS NULL;

INSERT INTO tmp_candidate_snapshot
SELECT 'UPDATE_SECTOR', CONCAT('SECTOR:', s.Id), s.Id, ss.CanonicalSector, NULL, 'UPDATE_CANONICAL_SECTOR'
FROM tmp_sector_survivor ss
JOIN Sectors s ON s.Id = ss.SurvivorSectorId
WHERE BINARY s.Name <> BINARY ss.CanonicalSector
   OR BINARY s.NormalizedName <> BINARY UPPER(TRIM(ss.CanonicalSector))
   OR s.IsArchived <> 0;

INSERT INTO tmp_candidate_snapshot
SELECT 'ARCHIVE_SECTOR', CONCAT('SECTOR:', r.SectorId), r.SectorId, r.MatchedCanonicalSector, NULL, 'ARCHIVE_LEGACY_SECTOR'
FROM tmp_sector_resolution r
WHERE r.Role = 'ALIAS' AND r.IsArchived = 0;

INSERT INTO tmp_candidate_snapshot
SELECT 'ARCHIVE_SECTOR', CONCAT('SECTOR:', r.SectorId), r.SectorId, NULL, NULL, 'ARCHIVE_UNRESOLVED_SECTOR'
FROM tmp_sector_resolution r
WHERE r.Role = 'UNRESOLVED' AND r.IsArchived = 0
  AND NOT EXISTS (
      SELECT 1 FROM tmp_stock_plan sp WHERE sp.OldSectorId = r.SectorId AND sp.BlockedReview = 1
  );

INSERT INTO tmp_candidate_snapshot
SELECT 'CREATE_INDUSTRY', CONCAT('INDUSTRY:NEW:', ts.TargetSector, '|', ts.TargetIndustry),
       NULL, ts.TargetSector, ts.TargetIndustry, 'CREATE_CANONICAL_INDUSTRY'
FROM tmp_industry_target_survivor ts
WHERE ts.SurvivorIndustryId IS NULL;

INSERT INTO tmp_candidate_snapshot
SELECT 'UPDATE_INDUSTRY', CONCAT('INDUSTRY:', i.Id), i.Id, ts.TargetSector, ts.TargetIndustry, 'UPDATE_CANONICAL_INDUSTRY'
FROM tmp_industry_target_survivor ts
JOIN Industries i ON i.Id = ts.SurvivorIndustryId
WHERE BINARY i.Name <> BINARY ts.TargetIndustry
   OR BINARY i.NormalizedName <> BINARY UPPER(TRIM(ts.TargetIndustry))
   OR i.IsArchived <> 0;

INSERT INTO tmp_candidate_snapshot
SELECT 'ARCHIVE_INDUSTRY', CONCAT('INDUSTRY:', r.IndustryId), r.IndustryId,
       r.MatchedCanonicalSector, r.MatchedCanonicalIndustry, 'ARCHIVE_LEGACY_INDUSTRY'
FROM tmp_industry_resolution r
WHERE r.Role = 'ALIAS' AND r.IsArchived = 0;

INSERT INTO tmp_candidate_snapshot
SELECT 'ARCHIVE_INDUSTRY', CONCAT('INDUSTRY:', r.IndustryId), r.IndustryId, NULL, NULL, 'ARCHIVE_UNRESOLVED_INDUSTRY'
FROM tmp_industry_resolution r
WHERE r.Role = 'UNRESOLVED' AND r.IsArchived = 0
  AND NOT EXISTS (
      SELECT 1 FROM tmp_stock_plan sp
      WHERE sp.OldIndustryId = r.IndustryId AND sp.BlockedReview = 1
  )
  AND NOT EXISTS (
      SELECT 1 FROM tmp_mapping_plan mp
      WHERE mp.OldIndustryId = r.IndustryId AND mp.BlockedReview = 1
  );

INSERT INTO tmp_candidate_snapshot
SELECT 'REASSIGN_STOCK', CONCAT('STOCK:', sp.StockId), sp.StockId,
       sp.TargetSector, sp.TargetIndustry,
       CASE WHEN sp.UseException = 1 THEN 'REASSIGN_STOCK_REVIEWED_EXCEPTION' ELSE 'REASSIGN_STOCK' END
FROM tmp_stock_plan sp
WHERE sp.WillChange = 1 AND sp.BlockedReview = 0;

INSERT INTO tmp_candidate_snapshot
SELECT 'REASSIGN_MAPPING', CONCAT('MAPPING:', mp.MappingId), mp.MappingId,
       mp.TargetSector, mp.TargetIndustry, 'REASSIGN_MAPPING'
FROM tmp_mapping_plan mp
WHERE mp.WillChange = 1 AND mp.BlockedReview = 0;
-- END NORMALIZATION_PLAN

    SELECT COUNT(*) INTO v_candidate_count FROM tmp_candidate_snapshot;
    SELECT COALESCE(SHA2(GROUP_CONCAT(
        CONCAT(CandidateType, '|', EntityKey, '|', COALESCE(TargetSector, ''),
               '|', COALESCE(TargetIndustry, ''), '|', Reason)
        ORDER BY CandidateType, EntityKey SEPARATOR '\n'), 256), SHA2('', 256))
    INTO v_observed_checksum
    FROM tmp_candidate_snapshot;
    SELECT COUNT(*) INTO v_review_count FROM tmp_review_items;

    IF v_review_count > 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: unresolved review items exist. Resolve them and rerun preview before apply.';
    END IF;

    IF v_candidate_count <> @expected_candidate_count THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: candidate count differs from preview. Rerun preview and review.';
    END IF;

    IF BINARY v_observed_checksum <> BINARY LOWER(TRIM(@expected_candidate_checksum)) THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: candidate checksum differs from preview. Rerun preview and review.';
    END IF;

    SELECT COUNT(*) INTO v_stock_count_before FROM Stocks;
    SELECT COUNT(*) INTO v_sector_count_before FROM Sectors;
    SELECT COUNT(*) INTO v_industry_count_before FROM Industries;
    SELECT COUNT(*) INTO v_mapping_count_before FROM StockMetadataIndustryMappings;

    IF v_stock_count_before <> @expected_stock_count
       OR v_sector_count_before <> @expected_sector_count
       OR v_industry_count_before <> @expected_industry_count
       OR v_mapping_count_before <> @expected_mapping_count THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: source row counts differ from preview. Rerun preview and review.';
    END IF;

    SET v_now = UTC_TIMESTAMP(6);

    -- Record the run inside the same transaction before per-entity logs (FK target).
    INSERT INTO financeapp_classification_audit.classification_normalization_runs
        (RunId, ExpectedCandidateCount, ObservedCandidateCount,
         ExpectedCandidateChecksum, ObservedCandidateChecksum, ReviewRequiredCount,
         StockCountBefore, SectorCountBefore, IndustryCountBefore, MappingCountBefore,
         StockReassignCount, MappingReassignCount, SectorActionsCount, IndustryActionsCount,
         ServiceStoppedAck, AppliedBy, AppliedAtUtc)
    SELECT TRIM(@normalization_run_id), @expected_candidate_count, v_candidate_count,
           LOWER(TRIM(@expected_candidate_checksum)), v_observed_checksum, v_review_count,
           v_stock_count_before, v_sector_count_before, v_industry_count_before, v_mapping_count_before,
           COALESCE(SUM(CandidateType = 'REASSIGN_STOCK'), 0),
           COALESCE(SUM(CandidateType = 'REASSIGN_MAPPING'), 0),
           COALESCE(SUM(CandidateType IN ('CREATE_SECTOR', 'UPDATE_SECTOR', 'ARCHIVE_SECTOR')), 0),
           COALESCE(SUM(CandidateType IN ('CREATE_INDUSTRY', 'UPDATE_INDUSTRY', 'ARCHIVE_INDUSTRY')), 0),
           @ack_service_stopped, TRIM(@applied_by), v_now
    FROM tmp_candidate_snapshot;

    DROP TEMPORARY TABLE IF EXISTS tmp_sector_original;
    CREATE TEMPORARY TABLE tmp_sector_original AS
    SELECT Id, Name, NormalizedName, IsArchived, UpdatedAtUtc FROM Sectors;
    DROP TEMPORARY TABLE IF EXISTS tmp_industry_original;
    CREATE TEMPORARY TABLE tmp_industry_original AS
    SELECT Id, SectorId, Name, NormalizedName, IsArchived, UpdatedAtUtc FROM Industries;
    DROP TEMPORARY TABLE IF EXISTS tmp_mapping_original;
    CREATE TEMPORARY TABLE tmp_mapping_original AS
    SELECT Id, UpdatedAtUtc FROM StockMetadataIndustryMappings;

    -- 1. Ensure all 11 canonical sectors exist and are active with canonical casing.
    DROP TEMPORARY TABLE IF EXISTS tmp_sector_runtime;
    CREATE TEMPORARY TABLE tmp_sector_runtime (
        CanonicalSector VARCHAR(100) NOT NULL PRIMARY KEY,
        SectorId INT NOT NULL,
        WasCreated TINYINT(1) NOT NULL
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

    INSERT INTO tmp_sector_runtime (CanonicalSector, SectorId, WasCreated)
    SELECT cs.CanonicalSector, r.SectorId, 0
    FROM tmp_canonical_sectors cs
    JOIN tmp_sector_resolution r
      ON r.Role = 'SURVIVOR' AND r.MatchedCanonicalSector = cs.CanonicalSector;

    INSERT INTO Sectors (Name, NormalizedName, IsArchived, SortOrder, CreatedAtUtc, UpdatedAtUtc)
    SELECT cs.CanonicalSector, UPPER(TRIM(cs.CanonicalSector)), 0, cs.SortOrder, v_now, v_now
    FROM tmp_canonical_sectors cs
    WHERE NOT EXISTS (
        SELECT 1 FROM tmp_sector_resolution r
        WHERE r.Role = 'SURVIVOR' AND r.MatchedCanonicalSector = cs.CanonicalSector
    );
    SET v_rows = ROW_COUNT();
    SELECT COUNT(*) INTO v_expected_rows FROM tmp_candidate_snapshot WHERE CandidateType = 'CREATE_SECTOR';
    IF v_rows <> v_expected_rows THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: created sector count mismatch.';
    END IF;

    INSERT INTO tmp_sector_runtime (CanonicalSector, SectorId, WasCreated)
    SELECT cs.CanonicalSector, s.Id, 1
    FROM tmp_canonical_sectors cs
    JOIN Sectors s
      ON UPPER(TRIM(s.NormalizedName)) = UPPER(TRIM(cs.CanonicalSector))
    WHERE NOT EXISTS (
        SELECT 1 FROM tmp_sector_resolution r
        WHERE r.Role = 'SURVIVOR' AND r.MatchedCanonicalSector = cs.CanonicalSector
    );

    UPDATE Sectors s
    JOIN tmp_sector_runtime sr ON sr.SectorId = s.Id AND sr.WasCreated = 0
    SET s.Name = sr.CanonicalSector,
        s.NormalizedName = UPPER(TRIM(sr.CanonicalSector)),
        s.IsArchived = 0,
        s.UpdatedAtUtc = v_now
    WHERE BINARY s.Name <> BINARY sr.CanonicalSector
       OR BINARY s.NormalizedName <> BINARY UPPER(TRIM(sr.CanonicalSector))
       OR s.IsArchived <> 0;

    -- 2. Materialize needed canonical industries and normalize canonical survivors.
    DROP TEMPORARY TABLE IF EXISTS tmp_industry_runtime;
    CREATE TEMPORARY TABLE tmp_industry_runtime (
        TargetSector VARCHAR(100) NOT NULL,
        TargetIndustry VARCHAR(200) NOT NULL,
        IndustryId INT NOT NULL,
        WasCreated TINYINT(1) NOT NULL,
        PRIMARY KEY (TargetSector, TargetIndustry)
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

    INSERT INTO tmp_industry_runtime (TargetSector, TargetIndustry, IndustryId, WasCreated)
    SELECT ts.TargetSector, ts.TargetIndustry, ts.SurvivorIndustryId, 0
    FROM tmp_industry_target_survivor ts
    WHERE ts.SurvivorIndustryId IS NOT NULL;

    INSERT INTO Industries (SectorId, Name, NormalizedName, IsArchived, SortOrder, CreatedAtUtc, UpdatedAtUtc)
    SELECT sr.SectorId, ci.CanonicalIndustry, UPPER(TRIM(ci.CanonicalIndustry)), 0, ci.SortOrder, v_now, v_now
    FROM tmp_industry_target_survivor ts
    JOIN tmp_canonical_industries ci
      ON ci.CanonicalSector = ts.TargetSector AND ci.CanonicalIndustry = ts.TargetIndustry
    JOIN tmp_sector_runtime sr ON sr.CanonicalSector = ts.TargetSector
    WHERE ts.SurvivorIndustryId IS NULL;
    SET v_rows = ROW_COUNT();
    SELECT COUNT(*) INTO v_expected_rows FROM tmp_candidate_snapshot WHERE CandidateType = 'CREATE_INDUSTRY';
    IF v_rows <> v_expected_rows THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: created industry count mismatch.';
    END IF;

    INSERT INTO tmp_industry_runtime (TargetSector, TargetIndustry, IndustryId, WasCreated)
    SELECT ts.TargetSector, ts.TargetIndustry, i.Id, 1
    FROM tmp_industry_target_survivor ts
    JOIN tmp_canonical_industries ci
      ON ci.CanonicalSector = ts.TargetSector AND ci.CanonicalIndustry = ts.TargetIndustry
    JOIN tmp_sector_runtime sr ON sr.CanonicalSector = ts.TargetSector
    JOIN Industries i
      ON i.SectorId = sr.SectorId
     AND UPPER(TRIM(i.NormalizedName)) = UPPER(TRIM(ts.TargetIndustry))
    WHERE ts.SurvivorIndustryId IS NULL;

    UPDATE Industries i
    JOIN tmp_industry_runtime irt ON irt.IndustryId = i.Id AND irt.WasCreated = 0
    SET i.Name = irt.TargetIndustry,
        i.NormalizedName = UPPER(TRIM(irt.TargetIndustry)),
        i.IsArchived = 0,
        i.UpdatedAtUtc = v_now
    WHERE BINARY i.Name <> BINARY irt.TargetIndustry
       OR BINARY i.NormalizedName <> BINARY UPPER(TRIM(irt.TargetIndustry))
       OR i.IsArchived <> 0;

    -- 3. Reassign stocks in the reviewed candidate snapshot only.
    DROP TEMPORARY TABLE IF EXISTS tmp_stock_runtime;
    CREATE TEMPORARY TABLE tmp_stock_runtime (
        StockId INT NOT NULL PRIMARY KEY,
        OldSectorId INT NULL,
        OldIndustryId INT NULL,
        TargetSector VARCHAR(100) NULL,
        TargetIndustry VARCHAR(200) NULL,
        NewSectorId INT NULL,
        NewIndustryId INT NULL,
        ChangeReason VARCHAR(80) NOT NULL
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
    INSERT INTO tmp_stock_runtime
    SELECT
        sp.StockId, sp.OldSectorId, sp.OldIndustryId, sp.TargetSector, sp.TargetIndustry,
        sr.SectorId,
        irt.IndustryId,
        CASE WHEN sp.UseException = 1 THEN 'REASSIGN_STOCK_REVIEWED_EXCEPTION' ELSE 'REASSIGN_STOCK' END
    FROM tmp_stock_plan sp
    JOIN tmp_candidate_snapshot cs
      ON cs.CandidateType = 'REASSIGN_STOCK' AND cs.EntityId = sp.StockId
    LEFT JOIN tmp_sector_runtime sr ON sr.CanonicalSector = sp.TargetSector
    LEFT JOIN tmp_industry_runtime irt
      ON irt.TargetSector = sp.TargetSector AND irt.TargetIndustry = sp.TargetIndustry;

    SELECT COUNT(*) INTO v_expected_rows FROM tmp_stock_runtime;
    IF v_expected_rows <> (SELECT COUNT(*) FROM tmp_candidate_snapshot WHERE CandidateType = 'REASSIGN_STOCK') THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: stock runtime snapshot does not match candidate snapshot.';
    END IF;

    SELECT COUNT(*) INTO v_bad_count FROM tmp_stock_runtime
    WHERE (TargetSector IS NOT NULL AND NewSectorId IS NULL)
       OR (TargetIndustry IS NOT NULL AND NewIndustryId IS NULL)
       OR (TargetSector IS NULL AND NewSectorId IS NOT NULL)
       OR (TargetIndustry IS NULL AND NewIndustryId IS NOT NULL);
    IF v_bad_count > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: missing canonical sector/industry target for stock reassignment.';
    END IF;

    INSERT INTO financeapp_classification_audit.classification_stock_log
        (RunId, StockId, Ticker, Exchange, Isin, OldSectorId, OldIndustryId,
         NewSectorId, NewIndustryId, ChangeReason, LoggedAtUtc)
    SELECT TRIM(@normalization_run_id), rt.StockId, sp.Ticker, sp.Exchange, sp.Isin,
           rt.OldSectorId, rt.OldIndustryId, rt.NewSectorId, rt.NewIndustryId, rt.ChangeReason, v_now
    FROM tmp_stock_runtime rt
    JOIN tmp_stock_plan sp ON sp.StockId = rt.StockId;

    UPDATE Stocks s
    JOIN tmp_stock_runtime rt ON rt.StockId = s.Id
    SET s.SectorId = rt.NewSectorId,
        s.IndustryId = rt.NewIndustryId
    WHERE s.SectorId <=> rt.OldSectorId
      AND s.IndustryId <=> rt.OldIndustryId;
    SET v_rows = ROW_COUNT();
    IF v_rows <> v_expected_rows THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: stock update row count mismatch; concurrent changes blocked apply.';
    END IF;

    -- 4. Reassign metadata mappings in the reviewed candidate snapshot only.
    DROP TEMPORARY TABLE IF EXISTS tmp_mapping_runtime;
    CREATE TEMPORARY TABLE tmp_mapping_runtime (
        MappingId INT NOT NULL PRIMARY KEY,
        OldIndustryId INT NOT NULL,
        OldUpdatedAtUtc DATETIME(6) NOT NULL,
        TargetSector VARCHAR(100) NULL,
        TargetIndustry VARCHAR(200) NULL,
        NewIndustryId INT NULL
    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
    INSERT INTO tmp_mapping_runtime
    SELECT mp.MappingId, mp.OldIndustryId, mp.OldUpdatedAtUtc, mp.TargetSector, mp.TargetIndustry, irt.IndustryId
    FROM tmp_mapping_plan mp
    JOIN tmp_candidate_snapshot cs
      ON cs.CandidateType = 'REASSIGN_MAPPING' AND cs.EntityId = mp.MappingId
    LEFT JOIN tmp_industry_runtime irt
      ON irt.TargetSector = mp.TargetSector AND irt.TargetIndustry = mp.TargetIndustry;

    SELECT COUNT(*) INTO v_expected_rows FROM tmp_mapping_runtime;
    SELECT COUNT(*) INTO v_bad_count FROM tmp_mapping_runtime WHERE NewIndustryId IS NULL;
    IF v_bad_count > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: missing canonical target for metadata mapping.';
    END IF;

    INSERT INTO financeapp_classification_audit.classification_mapping_log
        (RunId, MappingId, OldIndustryId, NewIndustryId, OldUpdatedAtUtc, NewUpdatedAtUtc, LoggedAtUtc)
    SELECT TRIM(@normalization_run_id), rt.MappingId, rt.OldIndustryId, rt.NewIndustryId,
           rt.OldUpdatedAtUtc, v_now, v_now
    FROM tmp_mapping_runtime rt;

    UPDATE StockMetadataIndustryMappings m
    JOIN tmp_mapping_runtime rt ON rt.MappingId = m.Id
    SET m.IndustryId = rt.NewIndustryId,
        m.UpdatedAtUtc = v_now
    WHERE m.IndustryId = rt.OldIndustryId
      AND m.UpdatedAtUtc = rt.OldUpdatedAtUtc;
    SET v_rows = ROW_COUNT();
    IF v_rows <> v_expected_rows THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: mapping update row count mismatch; concurrent changes blocked apply.';
    END IF;

    -- 5. Archive legacy/unresolved industries only after all references moved.
    SELECT COUNT(*) INTO v_bad_count
    FROM tmp_candidate_snapshot cs
    WHERE cs.CandidateType = 'ARCHIVE_INDUSTRY'
      AND (EXISTS (SELECT 1 FROM Stocks s WHERE s.IndustryId = cs.EntityId)
           OR EXISTS (SELECT 1 FROM StockMetadataIndustryMappings m WHERE m.IndustryId = cs.EntityId));
    IF v_bad_count > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: an industry planned for archive is still referenced.';
    END IF;

    UPDATE Industries i
    JOIN tmp_candidate_snapshot cs
      ON cs.CandidateType = 'ARCHIVE_INDUSTRY' AND cs.EntityId = i.Id
    SET i.IsArchived = 1,
        i.UpdatedAtUtc = v_now
    WHERE i.IsArchived = 0;
    SET v_rows = ROW_COUNT();
    SELECT COUNT(*) INTO v_expected_rows FROM tmp_candidate_snapshot WHERE CandidateType = 'ARCHIVE_INDUSTRY';
    IF v_rows <> v_expected_rows THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: archived industry count mismatch.';
    END IF;

    -- 6. Archive legacy/unresolved sectors only after all stock references moved.
    SELECT COUNT(*) INTO v_bad_count
    FROM tmp_candidate_snapshot cs
    WHERE cs.CandidateType = 'ARCHIVE_SECTOR'
      AND EXISTS (SELECT 1 FROM Stocks s WHERE s.SectorId = cs.EntityId);
    IF v_bad_count > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: a sector planned for archive is still referenced by Stocks.';
    END IF;

    UPDATE Sectors s
    JOIN tmp_candidate_snapshot cs
      ON cs.CandidateType = 'ARCHIVE_SECTOR' AND cs.EntityId = s.Id
    SET s.IsArchived = 1,
        s.UpdatedAtUtc = v_now
    WHERE s.IsArchived = 0;
    SET v_rows = ROW_COUNT();
    SELECT COUNT(*) INTO v_expected_rows FROM tmp_candidate_snapshot WHERE CandidateType = 'ARCHIVE_SECTOR';
    IF v_rows <> v_expected_rows THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: archived sector count mismatch.';
    END IF;

    -- 7. Record immutable per-entity logs.
    INSERT INTO financeapp_classification_audit.classification_sector_log
        (RunId, SectorId, ChangeType, OldName, OldNormalizedName, OldIsArchived, OldUpdatedAtUtc,
         NewName, NewNormalizedName, NewIsArchived, NewUpdatedAtUtc, LoggedAtUtc)
    SELECT TRIM(@normalization_run_id), sr.SectorId, 'CREATED', NULL, NULL, NULL, NULL,
           s.Name, s.NormalizedName, s.IsArchived, s.UpdatedAtUtc, v_now
    FROM tmp_candidate_snapshot cs
    JOIN tmp_sector_runtime sr ON cs.CandidateType = 'CREATE_SECTOR' AND cs.TargetSector = sr.CanonicalSector
    JOIN Sectors s ON s.Id = sr.SectorId;

    INSERT INTO financeapp_classification_audit.classification_sector_log
        (RunId, SectorId, ChangeType, OldName, OldNormalizedName, OldIsArchived, OldUpdatedAtUtc,
         NewName, NewNormalizedName, NewIsArchived, NewUpdatedAtUtc, LoggedAtUtc)
    SELECT TRIM(@normalization_run_id), cs.EntityId, cs.CandidateType,
           o.Name, o.NormalizedName, o.IsArchived, o.UpdatedAtUtc,
           s.Name, s.NormalizedName, s.IsArchived, s.UpdatedAtUtc, v_now
    FROM tmp_candidate_snapshot cs
    JOIN tmp_sector_original o ON o.Id = cs.EntityId
    JOIN Sectors s ON s.Id = cs.EntityId
    WHERE cs.CandidateType IN ('UPDATE_SECTOR', 'ARCHIVE_SECTOR');

    INSERT INTO financeapp_classification_audit.classification_industry_log
        (RunId, IndustryId, ChangeType, OldSectorId, OldName, OldNormalizedName, OldIsArchived, OldUpdatedAtUtc,
         NewSectorId, NewName, NewNormalizedName, NewIsArchived, NewUpdatedAtUtc, LoggedAtUtc)
    SELECT TRIM(@normalization_run_id), irt.IndustryId, 'CREATED', NULL, NULL, NULL, NULL, NULL,
           i.SectorId, i.Name, i.NormalizedName, i.IsArchived, i.UpdatedAtUtc, v_now
    FROM tmp_candidate_snapshot cs
    JOIN tmp_industry_runtime irt
      ON cs.CandidateType = 'CREATE_INDUSTRY'
     AND irt.TargetSector = cs.TargetSector
     AND irt.TargetIndustry = cs.TargetIndustry
    JOIN Industries i ON i.Id = irt.IndustryId;

    INSERT INTO financeapp_classification_audit.classification_industry_log
        (RunId, IndustryId, ChangeType, OldSectorId, OldName, OldNormalizedName, OldIsArchived, OldUpdatedAtUtc,
         NewSectorId, NewName, NewNormalizedName, NewIsArchived, NewUpdatedAtUtc, LoggedAtUtc)
    SELECT TRIM(@normalization_run_id), cs.EntityId, cs.CandidateType,
           o.SectorId, o.Name, o.NormalizedName, o.IsArchived, o.UpdatedAtUtc,
           i.SectorId, i.Name, i.NormalizedName, i.IsArchived, i.UpdatedAtUtc, v_now
    FROM tmp_candidate_snapshot cs
    JOIN tmp_industry_original o ON o.Id = cs.EntityId
    JOIN Industries i ON i.Id = cs.EntityId
    WHERE cs.CandidateType IN ('UPDATE_INDUSTRY', 'ARCHIVE_INDUSTRY');

    -- 8. Final invariants and exact action/log accounting before commit.
    SELECT
        (SELECT COUNT(*) FROM financeapp_classification_audit.classification_sector_log WHERE RunId = TRIM(@normalization_run_id))
      + (SELECT COUNT(*) FROM financeapp_classification_audit.classification_industry_log WHERE RunId = TRIM(@normalization_run_id))
      + (SELECT COUNT(*) FROM financeapp_classification_audit.classification_stock_log WHERE RunId = TRIM(@normalization_run_id))
      + (SELECT COUNT(*) FROM financeapp_classification_audit.classification_mapping_log WHERE RunId = TRIM(@normalization_run_id))
    INTO v_log_count;
    IF v_log_count <> @expected_candidate_count THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: audit log row count does not match candidate count.';
    END IF;

    SELECT COUNT(*) INTO v_bad_count FROM Sectors s
    WHERE s.IsArchived = 0
      AND NOT EXISTS (
          SELECT 1 FROM tmp_canonical_sectors cs
          WHERE BINARY cs.CanonicalSector = BINARY s.Name
            AND BINARY UPPER(TRIM(cs.CanonicalSector)) = BINARY s.NormalizedName
      );
    IF v_bad_count > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: non-canonical active sector remains after normalization.';
    END IF;

    SELECT COUNT(*) INTO v_bad_count FROM Sectors WHERE IsArchived = 0;
    IF v_bad_count <> (SELECT COUNT(*) FROM tmp_canonical_sectors) THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: active sector count is not exactly 11.';
    END IF;

    SELECT COUNT(*) INTO v_bad_count
    FROM Industries i
    JOIN Sectors s ON s.Id = i.SectorId
    WHERE i.IsArchived = 0
      AND NOT (
          s.IsArchived = 0
          AND EXISTS (
              SELECT 1 FROM tmp_canonical_industries ci
              WHERE ci.CanonicalSector = s.Name
                AND ci.CanonicalIndustry = i.Name
                AND UPPER(TRIM(ci.CanonicalIndustry)) = i.NormalizedName
          )
      );
    IF v_bad_count > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: non-canonical active industry remains after normalization.';
    END IF;

    SELECT COUNT(*) INTO v_bad_count
    FROM Stocks st
    LEFT JOIN Sectors s ON s.Id = st.SectorId
    LEFT JOIN Industries i ON i.Id = st.IndustryId
    WHERE (st.SectorId IS NOT NULL AND (s.Id IS NULL OR s.IsArchived <> 0))
       OR (st.IndustryId IS NOT NULL AND (i.Id IS NULL OR i.IsArchived <> 0))
       OR (st.IndustryId IS NOT NULL AND st.SectorId IS NULL)
       OR (st.IndustryId IS NOT NULL AND st.SectorId IS NOT NULL AND i.SectorId <> st.SectorId);
    IF v_bad_count > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: stock classification invariant failed after normalization.';
    END IF;

    SELECT COUNT(*) INTO v_bad_count
    FROM StockMetadataIndustryMappings m
    JOIN Industries i ON i.Id = m.IndustryId
    JOIN Sectors s ON s.Id = i.SectorId
    WHERE i.IsArchived <> 0 OR s.IsArchived <> 0;
    IF v_bad_count > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: metadata mapping still points to archived classification.';
    END IF;

    IF (SELECT COUNT(*) FROM Stocks) <> v_stock_count_before
       OR (SELECT COUNT(*) FROM StockMetadataIndustryMappings) <> v_mapping_count_before THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ABORTED: stock or mapping row count changed unexpectedly.';
    END IF;

    COMMIT;

    SELECT RunId, ExpectedCandidateCount, ObservedCandidateCount,
           ExpectedCandidateChecksum, ObservedCandidateChecksum,
           StockReassignCount, MappingReassignCount, SectorActionsCount, IndustryActionsCount,
           StockCountBefore, AppliedAtUtc
    FROM financeapp_classification_audit.classification_normalization_runs
    WHERE RunId = TRIM(@normalization_run_id);
END$$
DELIMITER ;

CALL financeapp_apply_classification_normalization();
