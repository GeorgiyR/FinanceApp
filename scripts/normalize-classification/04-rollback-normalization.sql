-- ============================================================
-- 04-rollback-normalization.sql - rollback one normalization run
-- ============================================================
-- Restores ONLY the classification changes recorded for the selected RunId:
--   * StockMetadataIndustryMappings.IndustryId / UpdatedAtUtc
--   * Stocks.SectorId / Stocks.IndustryId
--   * Industries created/updated/archived by the run
--   * Sectors created/updated/archived by the run
-- Keeps all audit logs and marks the run rolled back. Does not touch stock
-- identity, tracking status, prices, transactions, portfolios or indices.
--
-- Hard requirements:
--   * service is stopped (set @ack_service_stopped = 1)
--   * explicit operator identity
--   * @expected_rows_to_restore = total log rows for the run
--     (ExpectedCandidateCount in financeapp_classification_audit
--      .classification_normalization_runs, also CandidateCount from preview)
-- ============================================================

USE FinanceApp;

SET @confirm = 0;                              -- REQUIRED: set to 1
SET @ack_service_stopped = 0;                  -- REQUIRED: set to 1 only after financeapp.service is stopped
SET @normalization_run_id = 'REPLACE_WITH_RUN_ID'; -- REQUIRED: exact RunId from apply output
SET @rolled_back_by = 'REPLACE_WITH_OPERATOR'; -- REQUIRED: operator identity
SET @expected_rows_to_restore = -1;            -- REQUIRED: total log rows for this run

DROP PROCEDURE IF EXISTS financeapp_rollback_classification_normalization;
DELIMITER $$
CREATE PROCEDURE financeapp_rollback_classification_normalization()
BEGIN
    DECLARE v_now DATETIME(6);
    DECLARE v_run_exists INT DEFAULT 0;
    DECLARE v_already_rolled_back INT DEFAULT 0;
    DECLARE v_run_expected_candidates INT DEFAULT 0;
    DECLARE v_run_sector_actions INT DEFAULT 0;
    DECLARE v_run_industry_actions INT DEFAULT 0;
    DECLARE v_run_stock_reassigns INT DEFAULT 0;
    DECLARE v_run_mapping_reassigns INT DEFAULT 0;
    DECLARE v_sector_log_rows INT DEFAULT 0;
    DECLARE v_industry_log_rows INT DEFAULT 0;
    DECLARE v_stock_log_rows INT DEFAULT 0;
    DECLARE v_mapping_log_rows INT DEFAULT 0;
    DECLARE v_total_log_rows INT DEFAULT 0;
    DECLARE v_created_sectors INT DEFAULT 0;
    DECLARE v_changed_sectors INT DEFAULT 0;
    DECLARE v_created_industries INT DEFAULT 0;
    DECLARE v_changed_industries INT DEFAULT 0;
    DECLARE v_rows INT DEFAULT 0;
    DECLARE v_marked INT DEFAULT 0;

    DECLARE EXIT HANDLER FOR SQLEXCEPTION
    BEGIN
        ROLLBACK;
        RESIGNAL;
    END;

    IF COALESCE(@confirm, 0) <> 1 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @confirm = 1 before rollback.';
    END IF;

    IF COALESCE(@ack_service_stopped, 0) <> 1 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @ack_service_stopped = 1 only after financeapp.service is stopped.';
    END IF;

    IF @normalization_run_id IS NULL
       OR TRIM(@normalization_run_id) = ''
       OR UPPER(TRIM(@normalization_run_id)) = 'REPLACE_WITH_RUN_ID' THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @normalization_run_id to the exact run id.';
    END IF;

    IF @rolled_back_by IS NULL
       OR TRIM(@rolled_back_by) = ''
       OR UPPER(TRIM(@rolled_back_by)) = 'REPLACE_WITH_OPERATOR' THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @rolled_back_by to the operator identity.';
    END IF;

    IF COALESCE(@expected_rows_to_restore, -1) < 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: set @expected_rows_to_restore from the run summary before rollback.';
    END IF;

    SELECT
        COUNT(*),
        COALESCE(MAX(RolledBackAtUtc IS NOT NULL), 0),
        COALESCE(MAX(ExpectedCandidateCount), 0),
        COALESCE(MAX(SectorActionsCount), 0),
        COALESCE(MAX(IndustryActionsCount), 0),
        COALESCE(MAX(StockReassignCount), 0),
        COALESCE(MAX(MappingReassignCount), 0)
    INTO
        v_run_exists,
        v_already_rolled_back,
        v_run_expected_candidates,
        v_run_sector_actions,
        v_run_industry_actions,
        v_run_stock_reassigns,
        v_run_mapping_reassigns
    FROM financeapp_classification_audit.classification_normalization_runs
    WHERE RunId = TRIM(@normalization_run_id);

    IF v_run_exists = 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: unknown normalization RunId.';
    END IF;

    IF v_already_rolled_back <> 0 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: this normalization run was already rolled back.';
    END IF;

    SELECT COUNT(*) INTO v_sector_log_rows
    FROM financeapp_classification_audit.classification_sector_log
    WHERE RunId = TRIM(@normalization_run_id);
    SELECT COUNT(*) INTO v_industry_log_rows
    FROM financeapp_classification_audit.classification_industry_log
    WHERE RunId = TRIM(@normalization_run_id);
    SELECT COUNT(*) INTO v_stock_log_rows
    FROM financeapp_classification_audit.classification_stock_log
    WHERE RunId = TRIM(@normalization_run_id);
    SELECT COUNT(*) INTO v_mapping_log_rows
    FROM financeapp_classification_audit.classification_mapping_log
    WHERE RunId = TRIM(@normalization_run_id);

    SET v_total_log_rows = v_sector_log_rows + v_industry_log_rows
                         + v_stock_log_rows + v_mapping_log_rows;

    IF v_sector_log_rows <> v_run_sector_actions
       OR v_industry_log_rows <> v_run_industry_actions
       OR v_stock_log_rows <> v_run_stock_reassigns
       OR v_mapping_log_rows <> v_run_mapping_reassigns
       OR v_total_log_rows <> v_run_expected_candidates THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: audit log rows are incomplete or inconsistent with the run record.';
    END IF;

    IF v_total_log_rows <> @expected_rows_to_restore THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'BLOCKED: expected rollback row count mismatch.';
    END IF;

    SELECT
        COALESCE(SUM(ChangeType = 'CREATED'), 0),
        COALESCE(SUM(ChangeType <> 'CREATED'), 0)
    INTO v_created_sectors, v_changed_sectors
    FROM financeapp_classification_audit.classification_sector_log
    WHERE RunId = TRIM(@normalization_run_id);

    SELECT
        COALESCE(SUM(ChangeType = 'CREATED'), 0),
        COALESCE(SUM(ChangeType <> 'CREATED'), 0)
    INTO v_created_industries, v_changed_industries
    FROM financeapp_classification_audit.classification_industry_log
    WHERE RunId = TRIM(@normalization_run_id);

    SET v_now = UTC_TIMESTAMP(6);
    START TRANSACTION;

    -- 1. Restore metadata mappings first.
    UPDATE StockMetadataIndustryMappings m
    JOIN financeapp_classification_audit.classification_mapping_log l
      ON l.MappingId = m.Id
     AND l.RunId = TRIM(@normalization_run_id)
    SET m.IndustryId = l.OldIndustryId,
        m.UpdatedAtUtc = l.OldUpdatedAtUtc
    WHERE m.IndustryId = l.NewIndustryId
      AND m.UpdatedAtUtc = l.NewUpdatedAtUtc;
    SET v_rows = ROW_COUNT();
    IF v_rows <> v_mapping_log_rows THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'ABORTED: mapping restore row count mismatch; rollback transaction reverted.';
    END IF;

    -- 2. Restore parsed stock classification only where the logged identity
    --    and current classification still match the applied state.
    UPDATE Stocks s
    JOIN financeapp_classification_audit.classification_stock_log l
      ON l.StockId = s.Id
     AND l.RunId = TRIM(@normalization_run_id)
    SET s.SectorId = l.OldSectorId,
        s.IndustryId = l.OldIndustryId
    WHERE s.SectorId <=> l.NewSectorId
      AND s.IndustryId <=> l.NewIndustryId
      AND BINARY COALESCE(s.Ticker, '') = BINARY COALESCE(l.Ticker, '')
      AND BINARY COALESCE(s.Exchange, '') = BINARY COALESCE(l.Exchange, '')
      AND BINARY COALESCE(s.Isin, '') = BINARY COALESCE(l.Isin, '');
    SET v_rows = ROW_COUNT();
    IF v_rows <> v_stock_log_rows THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'ABORTED: stock restore row count mismatch; rollback transaction reverted.';
    END IF;

    -- 3a. Remove canonical industries created by this run once unreferenced.
    DELETE i
    FROM Industries i
    JOIN financeapp_classification_audit.classification_industry_log l
      ON l.IndustryId = i.Id
     AND l.RunId = TRIM(@normalization_run_id)
     AND l.ChangeType = 'CREATED'
    WHERE i.SectorId = l.NewSectorId
      AND BINARY i.Name = BINARY l.NewName
      AND BINARY i.NormalizedName = BINARY l.NewNormalizedName
      AND i.IsArchived = l.NewIsArchived
      AND i.UpdatedAtUtc = l.NewUpdatedAtUtc
      AND NOT EXISTS (SELECT 1 FROM Stocks s WHERE s.IndustryId = i.Id)
      AND NOT EXISTS (SELECT 1 FROM StockMetadataIndustryMappings m WHERE m.IndustryId = i.Id);
    SET v_rows = ROW_COUNT();
    IF v_rows <> v_created_industries THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'ABORTED: created industry rollback mismatch (possibly still referenced); rollback transaction reverted.';
    END IF;

    -- 3b. Restore updated/archived industry rows.
    UPDATE Industries i
    JOIN financeapp_classification_audit.classification_industry_log l
      ON l.IndustryId = i.Id
     AND l.RunId = TRIM(@normalization_run_id)
     AND l.ChangeType <> 'CREATED'
    SET i.SectorId = l.OldSectorId,
        i.Name = l.OldName,
        i.NormalizedName = l.OldNormalizedName,
        i.IsArchived = l.OldIsArchived,
        i.UpdatedAtUtc = l.OldUpdatedAtUtc
    WHERE i.SectorId = l.NewSectorId
      AND BINARY i.Name = BINARY l.NewName
      AND BINARY i.NormalizedName = BINARY l.NewNormalizedName
      AND i.IsArchived = l.NewIsArchived
      AND i.UpdatedAtUtc = l.NewUpdatedAtUtc;
    SET v_rows = ROW_COUNT();
    IF v_rows <> v_changed_industries THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'ABORTED: changed industry restore mismatch; rollback transaction reverted.';
    END IF;

    -- 4a. Remove sectors created by this run once unreferenced.
    DELETE s
    FROM Sectors s
    JOIN financeapp_classification_audit.classification_sector_log l
      ON l.SectorId = s.Id
     AND l.RunId = TRIM(@normalization_run_id)
     AND l.ChangeType = 'CREATED'
    WHERE BINARY s.Name = BINARY l.NewName
      AND BINARY s.NormalizedName = BINARY l.NewNormalizedName
      AND s.IsArchived = l.NewIsArchived
      AND s.UpdatedAtUtc = l.NewUpdatedAtUtc
      AND NOT EXISTS (SELECT 1 FROM Industries i WHERE i.SectorId = s.Id)
      AND NOT EXISTS (SELECT 1 FROM Stocks st WHERE st.SectorId = s.Id);
    SET v_rows = ROW_COUNT();
    IF v_rows <> v_created_sectors THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'ABORTED: created sector rollback mismatch (possibly still referenced); rollback transaction reverted.';
    END IF;

    -- 4b. Restore updated/archived sector rows.
    UPDATE Sectors s
    JOIN financeapp_classification_audit.classification_sector_log l
      ON l.SectorId = s.Id
     AND l.RunId = TRIM(@normalization_run_id)
     AND l.ChangeType <> 'CREATED'
    SET s.Name = l.OldName,
        s.NormalizedName = l.OldNormalizedName,
        s.IsArchived = l.OldIsArchived,
        s.UpdatedAtUtc = l.OldUpdatedAtUtc
    WHERE BINARY s.Name = BINARY l.NewName
      AND BINARY s.NormalizedName = BINARY l.NewNormalizedName
      AND s.IsArchived = l.NewIsArchived
      AND s.UpdatedAtUtc = l.NewUpdatedAtUtc;
    SET v_rows = ROW_COUNT();
    IF v_rows <> v_changed_sectors THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'ABORTED: changed sector restore mismatch; rollback transaction reverted.';
    END IF;

    -- 5. Mark the run rolled back; keep immutable logs.
    UPDATE financeapp_classification_audit.classification_normalization_runs
    SET RolledBackAtUtc = v_now,
        RolledBackBy = TRIM(@rolled_back_by)
    WHERE RunId = TRIM(@normalization_run_id)
      AND RolledBackAtUtc IS NULL;
    SET v_marked = ROW_COUNT();
    IF v_marked <> 1 THEN
        SIGNAL SQLSTATE '45000'
            SET MESSAGE_TEXT = 'ABORTED: run could not be marked rolled back; rollback transaction reverted.';
    END IF;

    COMMIT;

    SELECT
        TRIM(@normalization_run_id) AS RunId,
        v_total_log_rows AS ExpectedRows,
        v_mapping_log_rows AS MappingsRestored,
        v_stock_log_rows AS StocksRestored,
        v_created_industries AS CreatedIndustriesDeleted,
        v_changed_industries AS ChangedIndustriesRestored,
        v_created_sectors AS CreatedSectorsDeleted,
        v_changed_sectors AS ChangedSectorsRestored,
        TRIM(@rolled_back_by) AS RolledBackBy,
        v_now AS RolledBackAtUtc;
END$$
DELIMITER ;

CALL financeapp_rollback_classification_normalization();
DROP PROCEDURE financeapp_rollback_classification_normalization;
