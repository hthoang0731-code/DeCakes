-- =============================================================================
-- DeCakes - Migration V008: khách hủy yêu cầu, tiệm từ chối yêu cầu, yêu cầu quá hạn (quyết định 6.8, 6.10, 6.11)
-- MySQL 8.4 | Áp dụng sau V007. Không cần file grants: cột mới nằm trong quyền bảng design_requests đã có,
-- procedure dùng quyền EXECUTE đã có.
--
-- TRẠNG THÁI: chỉ kiểm thử trên MySQL 8.4 local. CHƯA áp dụng lên Aiven (cần duyệt riêng).
--
-- THAY ĐỔI
--   1. design_requests.cancelled_at, cancel_reason: chỉ có khi KHÁCH hủy yêu cầu. Yêu cầu 'cancelled' vì tiệm
--      từ chối đơn vẫn để NULL.
--   2. sp_cancel_design_request (mới): khách hủy yêu cầu draft/open, lý do tùy chọn; báo giá đang gửi
--      chuyển 'not_selected' nên không ai chọn hoặc sửa được nữa.
--   3. sp_decline_request (mới): thành viên active của tiệm từ chối yêu cầu, bắt buộc lý do, không đổi lại.
--      Còn báo giá hiện hành thì phải rút trước. Không cần tiệm active hay còn hạn gói.
--   4. sp_create_quote, sp_revise_quote (bản V005): thêm REQUEST_OVERDUE khi đã tới giờ khách muốn nhận.
--      sp_withdraw_quote và sp_accept_quote không đổi: quá hạn vẫn rút được và khách vẫn chọn được báo giá còn hạn.
--
-- VẬN HÀNH: DDL tự COMMIT từng câu; migration KHÔNG atomic. Lỗi giữa chừng thì kiểm tra thủ công cột và
-- procedure trước khi xử lý tiếp. Dòng version 8 chỉ được ghi ở câu cuối.
-- =============================================================================

SET NAMES utf8mb4;

USE decakes_db;

DROP PROCEDURE IF EXISTS tmp_v008_precheck;

DELIMITER $$

CREATE PROCEDURE tmp_v008_precheck()
BEGIN
  DECLARE v_v7 INT DEFAULT 0;
  DECLARE v_v8 INT DEFAULT 0;
  SELECT COUNT(*) INTO v_v7 FROM schema_migrations WHERE version = 7;
  SELECT COUNT(*) INTO v_v8 FROM schema_migrations WHERE version = 8;
  IF v_v7 <> 1 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V008_REQUIRES_V7';
  END IF;
  IF v_v8 <> 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V008_ALREADY_APPLIED';
  END IF;
END$$

DELIMITER ;

CALL tmp_v008_precheck();

DROP PROCEDURE tmp_v008_precheck;

ALTER TABLE design_requests
  ADD COLUMN cancelled_at  DATETIME(3)  NULL AFTER status,
  ADD COLUMN cancel_reason VARCHAR(500) NULL AFTER cancelled_at,
  ADD CONSTRAINT chk_design_requests_cancelled CHECK (
        (cancelled_at IS NULL OR status = 'cancelled')
    AND (cancel_reason IS NULL OR cancelled_at IS NOT NULL)
  );

DELIMITER $$

DROP PROCEDURE IF EXISTS sp_cancel_design_request$$
DROP PROCEDURE IF EXISTS sp_decline_request$$
DROP PROCEDURE IF EXISTS sp_create_quote$$
DROP PROCEDURE IF EXISTS sp_revise_quote$$

-- ----- BLOCK: sp_cancel_design_request -----
-- Khách hủy yêu cầu của mình khi chưa chọn báo giá. Chọn báo giá (sp_accept_quote) và hủy cùng khóa
-- dòng design_requests trước nên chỉ một thao tác có hiệu lực; thao tác sau thấy REQUEST_NOT_OPEN.
CREATE PROCEDURE sp_cancel_design_request(
  IN p_request_id  BIGINT,
  IN p_customer_id BIGINT,
  IN p_reason      VARCHAR(500)
)
BEGIN
  DECLARE v_now    DATETIME(3);
  DECLARE v_owner  BIGINT      DEFAULT NULL;
  DECLARE v_status VARCHAR(20) DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_request_id IS NULL OR p_customer_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> quotes
  SELECT customer_id, status INTO v_owner, v_status
  FROM design_requests WHERE id = p_request_id
  FOR UPDATE;
  IF v_owner IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_FOUND';
  END IF;
  CALL sp_guard_active_customer(p_customer_id);
  IF v_owner <> p_customer_id THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'NOT_REQUEST_OWNER';
  END IF;
  IF v_status NOT IN ('draft', 'open') THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_OPEN';
  END IF;
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  UPDATE quotes SET status = 'not_selected', updated_at = v_now
   WHERE design_request_id = p_request_id AND status = 'submitted';
  UPDATE design_requests
     SET status = 'cancelled', cancelled_at = v_now, cancel_reason = NULLIF(TRIM(p_reason), ''), updated_at = v_now
   WHERE id = p_request_id;
  COMMIT;
END$$

-- ----- BLOCK: sp_decline_request -----
-- Thành viên active của tiệm từ chối yêu cầu đang mở. Tạo báo giá cũng khóa design_requests trước nên
-- từ chối và báo giá đồng thời chỉ một thao tác có hiệu lực.
CREATE PROCEDURE sp_decline_request(
  IN p_request_id    BIGINT,
  IN p_bakery_id     BIGINT,
  IN p_actor_user_id BIGINT,
  IN p_reason        VARCHAR(500)
)
BEGIN
  DECLARE v_now           DATETIME(3);
  DECLARE v_status        VARCHAR(20) DEFAULT NULL;
  DECLARE v_rb_status     VARCHAR(20) DEFAULT NULL;
  DECLARE v_current_count INT         DEFAULT 0;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_request_id IS NULL OR p_bakery_id IS NULL OR p_actor_user_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  IF p_reason IS NULL OR TRIM(p_reason) = '' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'DECLINE_REASON_REQUIRED';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> request_bakeries. Báo giá chỉ đổi dưới khóa design_requests nên đọc không khóa.
  SELECT status INTO v_status
  FROM design_requests WHERE id = p_request_id
  FOR UPDATE;
  IF v_status IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_FOUND';
  END IF;
  SELECT status INTO v_rb_status
  FROM request_bakeries WHERE design_request_id = p_request_id AND bakery_id = p_bakery_id
  FOR UPDATE;
  CALL sp_guard_active_bakery_member(p_bakery_id, p_actor_user_id);
  IF v_rb_status IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_SENT_TO_BAKERY';
  END IF;
  IF v_rb_status = 'declined' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_DECLINED_BY_BAKERY';
  END IF;
  IF v_status <> 'open' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_OPEN';
  END IF;
  SELECT COUNT(current_slot) INTO v_current_count
  FROM quotes WHERE design_request_id = p_request_id AND bakery_id = p_bakery_id;
  IF v_current_count > 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_MUST_BE_WITHDRAWN';
  END IF;
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  UPDATE request_bakeries
     SET status = 'declined', decline_reason = TRIM(p_reason),
         responded_at = COALESCE(responded_at, v_now), updated_at = v_now
   WHERE design_request_id = p_request_id AND bakery_id = p_bakery_id;
  COMMIT;
END$$

-- ----- BLOCK: sp_create_quote -----
-- Tiệm gửi báo giá đầu tiên (hoặc báo giá mới sau khi đã rút) cho một yêu cầu.
-- Nếu tiệm đang có phiên bản hiện hành -> QUOTE_ALREADY_EXISTS (dùng sp_revise_quote).
CREATE PROCEDURE sp_create_quote(
  IN  p_request_id          BIGINT,
  IN  p_bakery_id           BIGINT,
  IN  p_actor_user_id       BIGINT,
  IN  p_price               DECIMAL(12,2),
  IN  p_size_description    VARCHAR(100),
  IN  p_servings            SMALLINT UNSIGNED,
  IN  p_flavor              VARCHAR(200),
  IN  p_decoration          TEXT,
  IN  p_inscription         VARCHAR(200),
  IN  p_note                TEXT,
  IN  p_estimated_pickup_at DATETIME(3),
  IN  p_valid_until         DATETIME(3),
  IN  p_design_asset_id     BIGINT,
  OUT p_quote_id            BIGINT
)
BEGIN
  DECLARE v_now            DATETIME(3);
  DECLARE v_request_status VARCHAR(20)  DEFAULT NULL;
  DECLARE v_request_pickup_at DATETIME(3) DEFAULT NULL;
  DECLARE v_rb_status      VARCHAR(20)  DEFAULT NULL;
  DECLARE v_current_count  INT          DEFAULT 0;
  DECLARE v_max_revision   INT UNSIGNED DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  SET p_quote_id = NULL;
  IF p_request_id IS NULL OR p_bakery_id IS NULL OR p_actor_user_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> request_bakeries -> quotes
  SELECT status, pickup_at INTO v_request_status, v_request_pickup_at
  FROM design_requests WHERE id = p_request_id
  FOR UPDATE;
  IF v_request_status IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_FOUND';
  END IF;
  SELECT status INTO v_rb_status
  FROM request_bakeries WHERE design_request_id = p_request_id AND bakery_id = p_bakery_id
  FOR UPDATE;
  SELECT COUNT(current_slot), MAX(revision_no) INTO v_current_count, v_max_revision
  FROM quotes WHERE design_request_id = p_request_id AND bakery_id = p_bakery_id
  FOR UPDATE;
  -- Bảng tham chiếu
  CALL sp_guard_active_bakery_member(p_bakery_id, p_actor_user_id);
  IF v_rb_status IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_SENT_TO_BAKERY';
  END IF;
  IF v_request_status <> 'open' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_OPEN';
  END IF;
  IF v_rb_status = 'declined' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_DECLINED_BY_BAKERY';
  END IF;
  IF v_current_count > 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_ALREADY_EXISTS';
  END IF;
  CALL sp_guard_bakery_active(p_bakery_id);
  CALL sp_guard_quote_design(p_design_asset_id, p_request_id, p_bakery_id);
  -- Thời gian sau khi đã giữ khóa (xem quy ước 5)
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  -- V005: quyền gói của tiệm tại v_now (sau khi đã giữ khóa).
  CALL sp_guard_bakery_entitled(p_bakery_id, v_now);
  -- V008: đã tới giờ khách muốn nhận thì không nhận báo giá mới, kể cả phiên bản mới (báo giá cũ còn hạn vẫn chọn được).
  IF v_request_pickup_at <= v_now THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_OVERDUE';
  END IF;
  CALL sp_guard_quote_content(p_price, p_size_description, p_servings, p_flavor, p_decoration,
                              p_estimated_pickup_at, p_valid_until, v_now);
  INSERT INTO quotes (
    design_request_id, bakery_id, revision_no, price,
    size_description, servings, flavor, decoration_description, inscription_text, note,
    estimated_pickup_at, valid_until, confirmed_design_asset_id, created_by_user_id,
    status, created_at, updated_at
  ) VALUES (
    p_request_id, p_bakery_id, COALESCE(v_max_revision, 0) + 1, p_price,
    NULLIF(TRIM(p_size_description), ''), p_servings, TRIM(p_flavor), TRIM(p_decoration),
    NULLIF(TRIM(p_inscription), ''), p_note,
    p_estimated_pickup_at, p_valid_until, p_design_asset_id, p_actor_user_id,
    'submitted', v_now, v_now
  );
  SET p_quote_id = LAST_INSERT_ID();
  UPDATE request_bakeries
     SET status = 'quoted', responded_at = COALESCE(responded_at, v_now), updated_at = v_now
   WHERE design_request_id = p_request_id AND bakery_id = p_bakery_id;
  COMMIT;
END$$

-- ----- BLOCK: sp_revise_quote -----
-- Tiệm sửa báo giá: phiên bản p_quote_id (phải là phiên bản hiện hành 'submitted')
-- chuyển 'superseded', tạo phiên bản mới revision_no + 1 với toàn bộ nội dung mới.
-- Hai lần sửa đồng thời cùng nhắm p_quote_id: lần sau chờ khóa yêu cầu, rồi thấy
-- p_quote_id đã 'superseded' -> QUOTE_NOT_CURRENT (không mất cập nhật, không có hai
-- phiên bản hiện hành). UNIQUE uq_quotes_current là lớp chặn cuối.
CREATE PROCEDURE sp_revise_quote(
  IN  p_quote_id            BIGINT,
  IN  p_actor_user_id       BIGINT,
  IN  p_price               DECIMAL(12,2),
  IN  p_size_description    VARCHAR(100),
  IN  p_servings            SMALLINT UNSIGNED,
  IN  p_flavor              VARCHAR(200),
  IN  p_decoration          TEXT,
  IN  p_inscription         VARCHAR(200),
  IN  p_note                TEXT,
  IN  p_estimated_pickup_at DATETIME(3),
  IN  p_valid_until         DATETIME(3),
  IN  p_design_asset_id     BIGINT,
  OUT p_new_quote_id        BIGINT
)
BEGIN
  DECLARE v_now            DATETIME(3);
  DECLARE v_request_id     BIGINT       DEFAULT NULL;
  DECLARE v_bakery_id      BIGINT       DEFAULT NULL;
  DECLARE v_request_status VARCHAR(20)  DEFAULT NULL;
  DECLARE v_request_pickup_at DATETIME(3) DEFAULT NULL;
  DECLARE v_quote_status   VARCHAR(20)  DEFAULT NULL;
  DECLARE v_max_revision   INT UNSIGNED DEFAULT NULL;
  DECLARE v_rb_id          BIGINT       DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  SET p_new_quote_id = NULL;
  IF p_quote_id IS NULL OR p_actor_user_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  -- Tra yêu cầu + tiệm của báo giá (hai cột này không bao giờ đổi), ngoài transaction.
  SELECT design_request_id, bakery_id INTO v_request_id, v_bakery_id
  FROM quotes WHERE id = p_quote_id;
  IF v_request_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_NOT_FOUND';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> request_bakeries -> quotes
  SELECT status, pickup_at INTO v_request_status, v_request_pickup_at
  FROM design_requests WHERE id = v_request_id
  FOR UPDATE;
  SELECT id INTO v_rb_id
  FROM request_bakeries WHERE design_request_id = v_request_id AND bakery_id = v_bakery_id
  FOR UPDATE;
  SELECT MAX(revision_no) INTO v_max_revision
  FROM quotes WHERE design_request_id = v_request_id AND bakery_id = v_bakery_id
  FOR UPDATE;
  SELECT status INTO v_quote_status
  FROM quotes WHERE id = p_quote_id
  FOR UPDATE;
  -- Bảng tham chiếu
  CALL sp_guard_active_bakery_member(v_bakery_id, p_actor_user_id);
  IF v_quote_status = 'accepted' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_ALREADY_ACCEPTED';
  END IF;
  IF v_request_status <> 'open' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_OPEN';
  END IF;
  IF v_quote_status <> 'submitted' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_NOT_CURRENT';
  END IF;
  CALL sp_guard_bakery_active(v_bakery_id);
  CALL sp_guard_quote_design(p_design_asset_id, v_request_id, v_bakery_id);
  -- Thời gian sau khi đã giữ khóa (xem quy ước 5)
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  -- V005: quyền gói của tiệm tại v_now (sau khi đã giữ khóa).
  CALL sp_guard_bakery_entitled(v_bakery_id, v_now);
  -- V008: đã tới giờ khách muốn nhận thì không nhận báo giá mới, kể cả phiên bản mới (báo giá cũ còn hạn vẫn chọn được).
  IF v_request_pickup_at <= v_now THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_OVERDUE';
  END IF;
  CALL sp_guard_quote_content(p_price, p_size_description, p_servings, p_flavor, p_decoration,
                              p_estimated_pickup_at, p_valid_until, v_now);
  -- Hạ phiên bản cũ TRƯỚC khi thêm phiên bản mới (uq_quotes_current).
  UPDATE quotes SET status = 'superseded', updated_at = v_now WHERE id = p_quote_id;
  INSERT INTO quotes (
    design_request_id, bakery_id, revision_no, price,
    size_description, servings, flavor, decoration_description, inscription_text, note,
    estimated_pickup_at, valid_until, confirmed_design_asset_id, created_by_user_id,
    status, created_at, updated_at
  ) VALUES (
    v_request_id, v_bakery_id, v_max_revision + 1, p_price,
    NULLIF(TRIM(p_size_description), ''), p_servings, TRIM(p_flavor), TRIM(p_decoration),
    NULLIF(TRIM(p_inscription), ''), p_note,
    p_estimated_pickup_at, p_valid_until, p_design_asset_id, p_actor_user_id,
    'submitted', v_now, v_now
  );
  SET p_new_quote_id = LAST_INSERT_ID();
  COMMIT;
END$$

DELIMITER ;

INSERT INTO schema_migrations (version, description)
VALUES (8, 'customer cancels request, bakery declines request, no new quote for overdue request');
