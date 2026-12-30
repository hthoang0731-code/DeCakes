-- =============================================================================
-- DeCakes - Migration V011: tiến trình và hủy đơn (quyết định 8.6 đến 8.14)
-- MySQL 8.4 | Áp dụng sau V010. Không cần file grants: backend chỉ ghi qua procedure,
-- quyền SELECT và EXECUTE đã có.
--
-- TRẠNG THÁI: chỉ kiểm thử trên MySQL 8.4 local. CHƯA áp dụng lên Aiven (cần duyệt riêng).
--
-- THAY ĐỔI
--   1. orders.ready_at: lúc tiệm đánh dấu sẵn sàng.
--   2. orders.cancelled_by_party, cancelled_by_user_id, cancel_reason_code, cancel_detail: ai hủy, vì sao.
--      Bắt buộc với mọi đơn 'cancelled', phải NULL với đơn khác. cancel_detail chỉ bắt buộc khi tiệm hủy.
--   3. Năm procedure mới. Hủy đơn cũng đưa yêu cầu về 'cancelled'; design_requests.cancelled_at vẫn NULL vì
--      cột đó chỉ dành cho khách hủy chính yêu cầu.
--
-- PRECHECK: trước V011 không API nào tạo đơn 'ready' hoặc 'cancelled'. Có đơn như vậy thì migration dừng,
-- vì không suy ra được ai hủy hay lúc nào sẵn sàng; phải bổ sung thủ công trước.
--
-- VẬN HÀNH: DDL tự COMMIT từng câu; migration KHÔNG atomic. Lỗi giữa chừng thì kiểm tra thủ công cột và
-- procedure trước khi xử lý tiếp. Dòng version 11 chỉ được ghi ở câu cuối.
-- =============================================================================

SET NAMES utf8mb4;

USE decakes_db;

DROP PROCEDURE IF EXISTS tmp_v011_precheck;

DELIMITER $$

CREATE PROCEDURE tmp_v011_precheck()
BEGIN
  DECLARE v_v10 INT DEFAULT 0;
  DECLARE v_v11 INT DEFAULT 0;
  DECLARE v_orders INT DEFAULT 0;
  SELECT COUNT(*) INTO v_v10 FROM schema_migrations WHERE version = 10;
  SELECT COUNT(*) INTO v_v11 FROM schema_migrations WHERE version = 11;
  SELECT COUNT(*) INTO v_orders FROM orders WHERE status IN ('ready', 'cancelled');
  IF v_v10 <> 1 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V011_REQUIRES_V10';
  END IF;
  IF v_v11 <> 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V011_ALREADY_APPLIED';
  END IF;
  IF v_orders <> 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V011_ORDERS_NEED_REVIEW';
  END IF;
END$$

DELIMITER ;

CALL tmp_v011_precheck();

DROP PROCEDURE tmp_v011_precheck;

ALTER TABLE orders
  ADD COLUMN ready_at             DATETIME(3)  NULL AFTER rejection_reason,
  ADD COLUMN cancelled_by_party   VARCHAR(20)  NULL AFTER cancelled_at,
  ADD COLUMN cancelled_by_user_id BIGINT       NULL AFTER cancelled_by_party,
  ADD COLUMN cancel_reason_code   VARCHAR(30)  NULL AFTER cancelled_by_user_id,
  ADD COLUMN cancel_detail        VARCHAR(500) NULL AFTER cancel_reason_code,
  ADD CONSTRAINT fk_orders_cancelled_by FOREIGN KEY (cancelled_by_user_id) REFERENCES users (id),
  ADD CONSTRAINT chk_orders_ready CHECK (
       (status = 'ready' AND ready_at IS NOT NULL)
    OR (status IN ('picked_up', 'cancelled'))
    OR (status IN ('pending_confirmation', 'confirmed', 'rejected_by_bakery') AND ready_at IS NULL)
  ),
  ADD CONSTRAINT chk_orders_cancel_info CHECK (
       (status = 'cancelled' AND cancelled_by_user_id IS NOT NULL AND cancelled_by_party IS NOT NULL
          AND cancel_reason_code IS NOT NULL)
    OR (status <> 'cancelled' AND cancelled_by_user_id IS NULL AND cancelled_by_party IS NULL
          AND cancel_reason_code IS NULL AND cancel_detail IS NULL)
  ),
  ADD CONSTRAINT chk_orders_cancel_reason CHECK (
       cancel_reason_code IS NULL
    OR (cancelled_by_party = 'customer' AND cancel_reason_code IN ('customer_changed_mind', 'not_delivered'))
    OR (cancelled_by_party = 'bakery' AND cancel_detail IS NOT NULL AND cancel_reason_code IN ('customer_request', 'bakery_unable', 'customer_no_show'))
  );

DELIMITER $$

DROP PROCEDURE IF EXISTS sp_customer_cancel_order$$
DROP PROCEDURE IF EXISTS sp_customer_report_undelivered$$
DROP PROCEDURE IF EXISTS sp_bakery_mark_order_ready$$
DROP PROCEDURE IF EXISTS sp_bakery_complete_order$$
DROP PROCEDURE IF EXISTS sp_bakery_cancel_order$$

-- ----- BLOCK: sp_customer_cancel_order -----
-- Chủ đơn hủy khi tiệm chưa xác nhận, không giới hạn thời gian; lý do tùy chọn (8.6). Tranh chấp với sp_bakery_decide_order:
-- cả hai khóa design_requests trước nên chỉ một thao tác có hiệu lực.
CREATE PROCEDURE sp_customer_cancel_order(
  IN p_order_id BIGINT,
  IN p_customer_id BIGINT,
  IN p_reason VARCHAR(500)
)
BEGIN
  DECLARE v_now        DATETIME(3);
  DECLARE v_request_id BIGINT      DEFAULT NULL;
  DECLARE v_req_status VARCHAR(20) DEFAULT NULL;
  DECLARE v_party_id   BIGINT      DEFAULT NULL;
  DECLARE v_status     VARCHAR(30) DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_order_id IS NULL OR p_customer_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  SELECT design_request_id INTO v_request_id
  FROM orders WHERE id = p_order_id;
  IF v_request_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_FOUND';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> orders
  SELECT status INTO v_req_status
  FROM design_requests WHERE id = v_request_id
  FOR UPDATE;
  SELECT customer_id, status INTO v_party_id, v_status
  FROM orders WHERE id = p_order_id
  FOR UPDATE;
  CALL sp_guard_active_customer(p_customer_id);
  IF v_party_id <> p_customer_id THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'NOT_ORDER_OWNER';
  END IF;
  IF v_status <> 'pending_confirmation' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_PENDING';
  END IF;
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  UPDATE orders
     SET status = 'cancelled', cancelled_at = v_now, cancelled_by_party = 'customer',
         cancelled_by_user_id = p_customer_id, cancel_reason_code = 'customer_changed_mind', cancel_detail = NULLIF(TRIM(p_reason), ''), updated_at = v_now
   WHERE id = p_order_id;
  UPDATE design_requests SET status = 'cancelled', updated_at = v_now WHERE id = v_request_id;
  COMMIT;
END$$

-- ----- BLOCK: sp_customer_report_undelivered -----
-- Quá giờ nhận 24 giờ mà tiệm chưa đánh dấu đã giao hoặc hủy: chủ đơn báo "Tiệm không giao bánh" (8.14).
CREATE PROCEDURE sp_customer_report_undelivered(
  IN p_order_id BIGINT,
  IN p_customer_id BIGINT
)
BEGIN
  DECLARE v_now        DATETIME(3);
  DECLARE v_request_id BIGINT      DEFAULT NULL;
  DECLARE v_req_status VARCHAR(20) DEFAULT NULL;
  DECLARE v_party_id   BIGINT      DEFAULT NULL;
  DECLARE v_status     VARCHAR(30) DEFAULT NULL;
  DECLARE v_pickup_at  DATETIME(3) DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_order_id IS NULL OR p_customer_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  SELECT design_request_id INTO v_request_id
  FROM orders WHERE id = p_order_id;
  IF v_request_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_FOUND';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> orders
  SELECT status INTO v_req_status
  FROM design_requests WHERE id = v_request_id
  FOR UPDATE;
  SELECT customer_id, status, agreed_pickup_at INTO v_party_id, v_status, v_pickup_at
  FROM orders WHERE id = p_order_id
  FOR UPDATE;
  CALL sp_guard_active_customer(p_customer_id);
  IF v_party_id <> p_customer_id THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'NOT_ORDER_OWNER';
  END IF;
  IF v_status NOT IN ('confirmed', 'ready') THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_IN_PROGRESS';
  END IF;
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  IF v_now < v_pickup_at + INTERVAL 24 HOUR THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_REPORT_TOO_EARLY';
  END IF;
  UPDATE orders
     SET status = 'cancelled', cancelled_at = v_now, cancelled_by_party = 'customer',
         cancelled_by_user_id = p_customer_id, cancel_reason_code = 'not_delivered', cancel_detail = NULL, updated_at = v_now
   WHERE id = p_order_id;
  UPDATE design_requests SET status = 'cancelled', updated_at = v_now WHERE id = v_request_id;
  COMMIT;
END$$

-- ----- BLOCK: sp_bakery_mark_order_ready -----
-- Thành viên tiệm đánh dấu bánh sẵn sàng (8.10). Không kiểm tra gói hay trạng thái hồ sơ tiệm (8.12).
CREATE PROCEDURE sp_bakery_mark_order_ready(
  IN p_order_id BIGINT,
  IN p_actor_user_id BIGINT
)
BEGIN
  DECLARE v_now        DATETIME(3);
  DECLARE v_request_id BIGINT      DEFAULT NULL;
  DECLARE v_req_status VARCHAR(20) DEFAULT NULL;
  DECLARE v_party_id   BIGINT      DEFAULT NULL;
  DECLARE v_status     VARCHAR(30) DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_order_id IS NULL OR p_actor_user_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  SELECT design_request_id INTO v_request_id
  FROM orders WHERE id = p_order_id;
  IF v_request_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_FOUND';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> orders
  SELECT status INTO v_req_status
  FROM design_requests WHERE id = v_request_id
  FOR UPDATE;
  SELECT bakery_id, status INTO v_party_id, v_status
  FROM orders WHERE id = p_order_id
  FOR UPDATE;
  CALL sp_guard_active_bakery_member(v_party_id, p_actor_user_id);
  IF v_status <> 'confirmed' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_CONFIRMED';
  END IF;
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  UPDATE orders
     SET status = 'ready', ready_at = v_now, updated_at = v_now
   WHERE id = p_order_id;
  COMMIT;
END$$

-- ----- BLOCK: sp_bakery_complete_order -----
-- Thành viên tiệm đánh dấu đã giao cho khách, được bỏ qua bước sẵn sàng (8.10). Không kiểm tra gói hay hồ sơ (8.12).
CREATE PROCEDURE sp_bakery_complete_order(
  IN p_order_id BIGINT,
  IN p_actor_user_id BIGINT
)
BEGIN
  DECLARE v_now        DATETIME(3);
  DECLARE v_request_id BIGINT      DEFAULT NULL;
  DECLARE v_req_status VARCHAR(20) DEFAULT NULL;
  DECLARE v_party_id   BIGINT      DEFAULT NULL;
  DECLARE v_status     VARCHAR(30) DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_order_id IS NULL OR p_actor_user_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  SELECT design_request_id INTO v_request_id
  FROM orders WHERE id = p_order_id;
  IF v_request_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_FOUND';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> orders
  SELECT status INTO v_req_status
  FROM design_requests WHERE id = v_request_id
  FOR UPDATE;
  SELECT bakery_id, status INTO v_party_id, v_status
  FROM orders WHERE id = p_order_id
  FOR UPDATE;
  CALL sp_guard_active_bakery_member(v_party_id, p_actor_user_id);
  IF v_status NOT IN ('confirmed', 'ready') THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_IN_PROGRESS';
  END IF;
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  UPDATE orders
     SET status = 'picked_up', picked_up_at = v_now, updated_at = v_now
   WHERE id = p_order_id;
  COMMIT;
END$$

-- ----- BLOCK: sp_bakery_cancel_order -----
-- Thành viên tiệm hủy đơn đã xác nhận với loại lý do và chi tiết bắt buộc (8.8). "Khách không nhận bánh" chỉ dùng
-- từ giờ nhận trở đi. Không kiểm tra gói hay hồ sơ (8.12).
CREATE PROCEDURE sp_bakery_cancel_order(
  IN p_order_id BIGINT,
  IN p_actor_user_id BIGINT,
  IN p_reason_code VARCHAR(30),
  IN p_detail VARCHAR(500)
)
BEGIN
  DECLARE v_now        DATETIME(3);
  DECLARE v_request_id BIGINT      DEFAULT NULL;
  DECLARE v_req_status VARCHAR(20) DEFAULT NULL;
  DECLARE v_party_id   BIGINT      DEFAULT NULL;
  DECLARE v_status     VARCHAR(30) DEFAULT NULL;
  DECLARE v_pickup_at  DATETIME(3) DEFAULT NULL;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_order_id IS NULL OR p_actor_user_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  IF p_reason_code IS NULL OR p_reason_code NOT IN ('customer_request', 'bakery_unable', 'customer_no_show')
     OR p_detail IS NULL OR TRIM(p_detail) = '' THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_CANCEL_REASON';
  END IF;
  SELECT design_request_id INTO v_request_id
  FROM orders WHERE id = p_order_id;
  IF v_request_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_FOUND';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> orders
  SELECT status INTO v_req_status
  FROM design_requests WHERE id = v_request_id
  FOR UPDATE;
  SELECT bakery_id, status, agreed_pickup_at INTO v_party_id, v_status, v_pickup_at
  FROM orders WHERE id = p_order_id
  FOR UPDATE;
  CALL sp_guard_active_bakery_member(v_party_id, p_actor_user_id);
  IF v_status NOT IN ('confirmed', 'ready') THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_NOT_IN_PROGRESS';
  END IF;
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  IF p_reason_code = 'customer_no_show' AND v_now < v_pickup_at THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'ORDER_PICKUP_NOT_REACHED';
  END IF;
  UPDATE orders
     SET status = 'cancelled', cancelled_at = v_now, cancelled_by_party = 'bakery',
         cancelled_by_user_id = p_actor_user_id, cancel_reason_code = p_reason_code, cancel_detail = TRIM(p_detail), updated_at = v_now
   WHERE id = p_order_id;
  UPDATE design_requests SET status = 'cancelled', updated_at = v_now WHERE id = v_request_id;
  COMMIT;
END$$

DELIMITER ;

-- Ghi ở câu cuối: chỉ có version 11 khi mọi câu trước đã thành công.
INSERT INTO schema_migrations (version, description)
VALUES (11, 'V011: sẵn sàng, đã giao, hủy đơn và báo tiệm không giao bánh');
