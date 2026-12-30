-- =============================================================================
-- DeCakes - Migration V009: quy tắc báo giá (quyết định 7.7, 7.8, 7.10)
-- MySQL 8.4 | Áp dụng sau V008. Không cần file grants: backend chỉ ghi quotes qua procedure,
-- quyền SELECT và EXECUTE đã có.
--
-- TRẠNG THÁI: chỉ kiểm thử trên MySQL 8.4 local. CHƯA áp dụng lên Aiven (cần duyệt riêng).
--
-- THAY ĐỔI
--   1. quotes.withdraw_reason: lý do tiệm rút báo giá, khách xem được. Báo giá đã rút trước V009 để NULL.
--   2. sp_guard_quote_content (bản install/02): giá phải là số nguyên đồng; hạn báo giá cách hiện tại
--      ít nhất 2 giờ (QUOTE_VALIDITY_TOO_SHORT). Chỉ áp dụng cho bản tạo hoặc sửa từ nay, không thêm CHECK
--      lên bảng vì báo giá cũ có thể có phần lẻ.
--   3. sp_withdraw_quote (bản install/02): thêm p_reason bắt buộc (QUOTE_WITHDRAW_REASON_REQUIRED).
--      ĐỔI CHỮ KÝ: backend cũ gọi 2 tham số sẽ lỗi, nên triển khai cùng backend mới.
--
-- VẬN HÀNH: DDL tự COMMIT từng câu; migration KHÔNG atomic. Lỗi giữa chừng thì kiểm tra thủ công cột và
-- procedure trước khi xử lý tiếp. Dòng version 9 chỉ được ghi ở câu cuối.
-- =============================================================================

SET NAMES utf8mb4;

USE decakes_db;

DROP PROCEDURE IF EXISTS tmp_v009_precheck;

DELIMITER $$

CREATE PROCEDURE tmp_v009_precheck()
BEGIN
  DECLARE v_v8 INT DEFAULT 0;
  DECLARE v_v9 INT DEFAULT 0;
  SELECT COUNT(*) INTO v_v8 FROM schema_migrations WHERE version = 8;
  SELECT COUNT(*) INTO v_v9 FROM schema_migrations WHERE version = 9;
  IF v_v8 <> 1 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V009_REQUIRES_V8';
  END IF;
  IF v_v9 <> 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V009_ALREADY_APPLIED';
  END IF;
END$$

DELIMITER ;

CALL tmp_v009_precheck();

DROP PROCEDURE tmp_v009_precheck;

ALTER TABLE quotes
  ADD COLUMN withdraw_reason VARCHAR(500) NULL AFTER withdrawn_at,
  ADD CONSTRAINT chk_quotes_withdraw_reason CHECK (withdraw_reason IS NULL OR status = 'withdrawn');

DELIMITER $$

DROP PROCEDURE IF EXISTS sp_guard_quote_content$$
DROP PROCEDURE IF EXISTS sp_withdraw_quote$$

-- ----- BLOCK: sp_guard_quote_content -----
CREATE PROCEDURE sp_guard_quote_content(
  IN p_price               DECIMAL(12,2),
  IN p_size_description    VARCHAR(100),
  IN p_servings            SMALLINT UNSIGNED,
  IN p_flavor              VARCHAR(200),
  IN p_decoration          TEXT,
  IN p_estimated_pickup_at DATETIME(3),
  IN p_valid_until         DATETIME(3),
  IN p_now                 DATETIME(3)
)
BEGIN
  IF p_price IS NULL OR p_estimated_pickup_at IS NULL OR p_valid_until IS NULL
     OR p_flavor IS NULL OR TRIM(p_flavor) = ''
     OR p_decoration IS NULL OR TRIM(p_decoration) = ''
     OR ((p_size_description IS NULL OR TRIM(p_size_description) = '') AND p_servings IS NULL)
     OR p_servings = 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  -- Giá trọn gói là số nguyên đồng (7.7). Báo giá cũ có phần lẻ không bị sửa, vẫn đọc và chọn được.
  IF p_price <= 0 OR p_price <> TRUNCATE(p_price, 0) THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_INVALID_PRICE';
  END IF;
  IF p_valid_until <= p_now OR p_estimated_pickup_at <= p_now THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_INVALID_TIMES';
  END IF;
  IF p_valid_until < p_now + INTERVAL 2 HOUR THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_VALIDITY_TOO_SHORT';
  END IF;
END$$

-- ----- BLOCK: sp_withdraw_quote -----
CREATE PROCEDURE sp_withdraw_quote(
  IN p_quote_id      BIGINT,
  IN p_actor_user_id BIGINT,
  IN p_reason        VARCHAR(500)
)
BEGIN
  DECLARE v_now          DATETIME(3);
  DECLARE v_request_id   BIGINT      DEFAULT NULL;
  DECLARE v_bakery_id    BIGINT      DEFAULT NULL;
  DECLARE v_req_status   VARCHAR(20) DEFAULT NULL;
  DECLARE v_quote_status VARCHAR(20) DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_quote_id IS NULL OR p_actor_user_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  IF p_reason IS NULL OR TRIM(p_reason) = '' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_WITHDRAW_REASON_REQUIRED';
  END IF;
  SELECT design_request_id, bakery_id INTO v_request_id, v_bakery_id
  FROM quotes WHERE id = p_quote_id;
  IF v_request_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_NOT_FOUND';
  END IF;
  START TRANSACTION;
  SELECT status INTO v_req_status
  FROM design_requests WHERE id = v_request_id
  FOR UPDATE;
  SELECT status INTO v_quote_status
  FROM quotes WHERE id = p_quote_id
  FOR UPDATE;
  CALL sp_guard_active_bakery_member(v_bakery_id, p_actor_user_id);
  IF v_quote_status = 'accepted' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_ALREADY_ACCEPTED';
  END IF;
  IF v_quote_status <> 'submitted' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_NOT_CURRENT';
  END IF;
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  UPDATE quotes
     SET status = 'withdrawn', withdrawn_at = v_now, withdraw_reason = p_reason, updated_at = v_now
   WHERE id = p_quote_id;
  COMMIT;
END$$

DELIMITER ;

INSERT INTO schema_migrations (version, description)
VALUES (9, 'whole-dong quote price, two-hour minimum validity, withdraw reason');
