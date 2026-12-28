-- =============================================================================
-- DeCakes - Migration V010: liên hệ người nhận trên đơn (quyết định 2.7, 8.4, 6.12)
-- MySQL 8.4 | Áp dụng sau V009. Không cần file grants: backend chỉ tạo đơn qua procedure,
-- quyền SELECT và EXECUTE đã có.
--
-- TRẠNG THÁI: chỉ kiểm thử trên MySQL 8.4 local. CHƯA áp dụng lên Aiven (cần duyệt riêng).
--
-- THAY ĐỔI
--   1. orders.recipient_name, orders.recipient_phone: tên người nhận và số điện thoại khách xác nhận khi chọn
--      báo giá. Đơn tạo trước V010 để NULL cả hai.
--   2. sp_accept_quote (bản V006): thêm p_recipient_name, p_recipient_phone bắt buộc (ORDER_CONTACT_REQUIRED)
--      và ghi vào đơn. Khóa, guard, thứ tự và bản chốt giữ nguyên.
--      ĐỔI CHỮ KÝ: backend cũ gọi thiếu tham số sẽ lỗi, nên triển khai cùng backend mới.
--
-- Hai cột này là dữ liệu riêng của khách: backend chỉ trả cho tiệm sau khi tiệm xác nhận đơn.
--
-- VẬN HÀNH: DDL tự COMMIT từng câu; migration KHÔNG atomic. Lỗi giữa chừng thì kiểm tra thủ công cột và
-- procedure trước khi xử lý tiếp. Dòng version 10 chỉ được ghi ở câu cuối.
-- =============================================================================

SET NAMES utf8mb4;

USE decakes_db;

DROP PROCEDURE IF EXISTS tmp_v010_precheck;

DELIMITER $$

CREATE PROCEDURE tmp_v010_precheck()
BEGIN
  DECLARE v_v9 INT DEFAULT 0;
  DECLARE v_v10 INT DEFAULT 0;
  SELECT COUNT(*) INTO v_v9 FROM schema_migrations WHERE version = 9;
  SELECT COUNT(*) INTO v_v10 FROM schema_migrations WHERE version = 10;
  IF v_v9 <> 1 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V010_REQUIRES_V9';
  END IF;
  IF v_v10 <> 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V010_ALREADY_APPLIED';
  END IF;
END$$

DELIMITER ;

CALL tmp_v010_precheck();

DROP PROCEDURE tmp_v010_precheck;

ALTER TABLE orders
  ADD COLUMN recipient_name  VARCHAR(150) NULL AFTER agreed_design_url,
  ADD COLUMN recipient_phone VARCHAR(20)  NULL AFTER recipient_name,
  ADD CONSTRAINT chk_orders_recipient CHECK ((recipient_name IS NULL) = (recipient_phone IS NULL));

DELIMITER $$

DROP PROCEDURE IF EXISTS sp_accept_quote$$

-- ----- BLOCK: sp_accept_quote -----
CREATE PROCEDURE sp_accept_quote(
  IN  p_quote_id    BIGINT,
  IN  p_customer_id BIGINT,
  IN  p_recipient_name  VARCHAR(150),
  IN  p_recipient_phone VARCHAR(20),
  OUT p_order_id    BIGINT
)
BEGIN
  DECLARE v_now              DATETIME(3);
  DECLARE v_request_id       BIGINT;
  DECLARE v_request_customer BIGINT;
  DECLARE v_request_status   VARCHAR(20);
  DECLARE v_bakery_id        BIGINT;
  DECLARE v_quote_status     VARCHAR(20);
  DECLARE v_revision_no      INT UNSIGNED;
  DECLARE v_valid_until      DATETIME(3);
  DECLARE v_price            DECIMAL(12,2);
  DECLARE v_currency         CHAR(3);
  DECLARE v_pickup_at        DATETIME(3);
  DECLARE v_size             VARCHAR(100);
  DECLARE v_servings         SMALLINT UNSIGNED;
  DECLARE v_flavor           VARCHAR(200);
  DECLARE v_decoration       TEXT;
  DECLARE v_inscription      VARCHAR(200);
  DECLARE v_note             TEXT;
  DECLARE v_asset_id         BIGINT;
  DECLARE v_asset_kind       VARCHAR(30)   DEFAULT NULL;
  DECLARE v_asset_version    INT UNSIGNED  DEFAULT NULL;
  DECLARE v_asset_url        VARCHAR(1024) DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  SET p_order_id = NULL;
  IF p_quote_id IS NULL OR p_customer_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  -- V010: liên hệ bắt buộc; định dạng số điện thoại do API kiểm tra.
  IF p_recipient_name IS NULL OR TRIM(p_recipient_name) = ''
     OR p_recipient_phone IS NULL OR TRIM(p_recipient_phone) = '' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_CONTACT_REQUIRED';
  END IF;
  -- Tra yêu cầu của báo giá (không đổi), ngoài transaction, không khóa.
  SELECT design_request_id INTO v_request_id
  FROM quotes WHERE id = p_quote_id;
  IF v_request_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_NOT_FOUND';
  END IF;
  START TRANSACTION;
  -- (1) Khóa yêu cầu, rồi báo giá.
  SELECT customer_id, status INTO v_request_customer, v_request_status
  FROM design_requests WHERE id = v_request_id
  FOR UPDATE;
  SELECT bakery_id, status, revision_no, valid_until, price, currency, estimated_pickup_at,
         size_description, servings, flavor, decoration_description, inscription_text, note,
         confirmed_design_asset_id
    INTO v_bakery_id, v_quote_status, v_revision_no, v_valid_until, v_price, v_currency, v_pickup_at,
         v_size, v_servings, v_flavor, v_decoration, v_inscription, v_note,
         v_asset_id
  FROM quotes WHERE id = p_quote_id
  FOR UPDATE;
  -- (2) Bảng tham chiếu (khóa chia sẻ).
  CALL sp_guard_active_customer(p_customer_id);
  IF v_request_customer <> p_customer_id THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'NOT_REQUEST_OWNER';
  END IF;
  IF v_request_status <> 'open' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_OPEN';
  END IF;
  IF v_quote_status <> 'submitted' THEN
    -- withdrawn, superseded, accepted, not_selected
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_NOT_AVAILABLE';
  END IF;
  CALL sp_guard_bakery_active(v_bakery_id);
  -- Kiểm tra lại ảnh thiết kế trước khi chốt (dữ liệu ảnh có thể đã bị sửa trực tiếp).
  CALL sp_guard_quote_design(v_asset_id, v_request_id, v_bakery_id);
  IF v_asset_id IS NOT NULL THEN
    SELECT asset_kind, version_no, storage_url INTO v_asset_kind, v_asset_version, v_asset_url
    FROM media_assets WHERE id = v_asset_id
    FOR SHARE;
  END IF;
  -- (3) Thời gian thực SAU khi giữ đủ khóa (xem quy ước 5 của install/02).
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  -- V005: quyền gói của tiệm tại v_now (sau khi đã giữ khóa nghiệp vụ).
  CALL sp_guard_bakery_entitled(v_bakery_id, v_now);
  -- V006: guard gói đọc FOR SHARE và có thể đã chờ khóa; lấy lại giờ sau mọi lần đọc có khóa.
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  IF v_valid_until <= v_now THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_EXPIRED';
  END IF;
  -- V006: đơn không được chốt với giờ nhận đã qua (kể cả báo giá cũ có valid_until sau giờ nhận).
  IF v_pickup_at <= v_now THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'QUOTE_PICKUP_PASSED';
  END IF;
  -- (5) Tạo đơn với bản chốt.
  INSERT INTO orders (
    quote_id, design_request_id, customer_id, bakery_id,
    agreed_quote_revision_no, agreed_price, currency, agreed_pickup_at,
    agreed_size_description, agreed_servings, agreed_flavor,
    agreed_decoration_description, agreed_inscription_text, agreed_note,
    agreed_design_asset_id, agreed_design_asset_kind, agreed_design_version_no, agreed_design_url,
    recipient_name, recipient_phone,
    status, created_at, updated_at
  ) VALUES (
    p_quote_id, v_request_id, p_customer_id, v_bakery_id,
    v_revision_no, v_price, v_currency, v_pickup_at,
    v_size, v_servings, v_flavor,
    v_decoration, v_inscription, v_note,
    v_asset_id, v_asset_kind, v_asset_version, v_asset_url,
    p_recipient_name, p_recipient_phone,
    'pending_confirmation', v_now, v_now
  );
  SET p_order_id = LAST_INSERT_ID();
  UPDATE quotes SET status = 'accepted', updated_at = v_now WHERE id = p_quote_id;
  UPDATE quotes
     SET status = 'not_selected', updated_at = v_now
   WHERE design_request_id = v_request_id AND id <> p_quote_id AND status = 'submitted';
  UPDATE design_requests SET status = 'ordered', updated_at = v_now WHERE id = v_request_id;
  COMMIT;
END$$

DELIMITER ;

-- Ghi ở câu cuối: chỉ có version 10 khi mọi câu trước đã thành công.
INSERT INTO schema_migrations (version, description)
VALUES (10, 'V010: tên người nhận và số điện thoại trên đơn');
