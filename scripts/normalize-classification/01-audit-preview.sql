-- ============================================================
-- 01-audit-preview.sql - canonical Sector/Industry normalization preview
-- ============================================================
-- READ-ONLY preview. Creates only session TEMPORARY tables and reads the
-- target database. Does not modify Sectors, Industries, Stocks or mappings.
--
-- Run against the target database (default: FinanceApp).
-- Copy CandidateCount, CandidateChecksum and the stock/sector/industry/mapping
-- row counts into 02-apply-normalization.sql after reviewing the output.
-- ============================================================

USE FinanceApp;

SET SESSION group_concat_max_len = 1000000;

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

-- Preview summary.
SELECT
    COUNT(*) AS CandidateCount,
    COALESCE(
        SHA2(GROUP_CONCAT(
            CONCAT(CandidateType, '|', EntityKey, '|', COALESCE(TargetSector, ''),
                   '|', COALESCE(TargetIndustry, ''), '|', Reason)
            ORDER BY CandidateType, EntityKey SEPARATOR '\n'), 256),
        SHA2('', 256)
    ) AS CandidateChecksum,
    COALESCE(SUM(CandidateType = 'REASSIGN_STOCK'), 0) AS StockReassignCount,
    COALESCE(SUM(CandidateType = 'REASSIGN_MAPPING'), 0) AS MappingReassignCount,
    COALESCE(SUM(CandidateType IN ('CREATE_SECTOR', 'UPDATE_SECTOR', 'ARCHIVE_SECTOR')), 0) AS SectorActionCount,
    COALESCE(SUM(CandidateType IN ('CREATE_INDUSTRY', 'UPDATE_INDUSTRY', 'ARCHIVE_INDUSTRY')), 0) AS IndustryActionCount,
    (SELECT COUNT(*) FROM tmp_review_items) AS ReviewRequiredCount,
    (SELECT COUNT(*) FROM Sectors) AS SectorRowCount,
    (SELECT COUNT(*) FROM Industries) AS IndustryRowCount,
    (SELECT COUNT(*) FROM Stocks) AS StockRowCount,
    (SELECT COUNT(*) FROM StockMetadataIndustryMappings) AS MappingRowCount
FROM tmp_candidate_snapshot;

-- Review blockers (must be empty before apply).
SELECT ReviewType, EntityId, Details FROM tmp_review_items ORDER BY ReviewType, EntityId;

-- Exception audit.
SELECT
    e.ExceptionKey,
    COALESCE(m.MatchedStockCount, 0) AS MatchedStockCount,
    COALESCE(m.AppliedCount, 0) AS AppliedCount,
    e.CanonicalSector,
    e.CanonicalIndustry,
    e.Reason
FROM tmp_stock_exception_input e
LEFT JOIN (
    SELECT ExceptionKey, COUNT(*) AS MatchedStockCount, SUM(UseException) AS AppliedCount
    FROM tmp_stock_exception_matches
    GROUP BY ExceptionKey
) m ON m.ExceptionKey = e.ExceptionKey
ORDER BY e.ExceptionKey;

-- Read-only current taxonomy findings.
SELECT r.SectorId, r.SectorName, r.SectorNormalizedName, r.IsArchived, r.MatchedCanonicalSector, r.Role
FROM tmp_sector_resolution r
WHERE r.Role <> 'SURVIVOR' OR r.IsArchived <> 0
ORDER BY r.Role, r.SectorId;

SELECT r.IndustryId, r.SectorId, r.IndustryName, r.IsArchived, r.MatchedCanonicalSector, r.MatchedCanonicalIndustry, r.Role
FROM tmp_industry_resolution r
WHERE r.Role <> 'SURVIVOR' OR r.IsArchived <> 0 OR BINARY r.IndustryName <> BINARY r.MatchedCanonicalIndustry
ORDER BY r.Role, r.IndustryId;

-- Full actionable plan (review before applying).
SELECT CandidateType, EntityId, TargetSector, TargetIndustry, Reason, EntityKey
FROM tmp_candidate_snapshot
ORDER BY CandidateType, EntityKey;
