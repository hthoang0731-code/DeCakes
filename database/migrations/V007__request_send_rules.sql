-- =============================================================================
-- DeCakes - Migration V007: quy tắc gửi yêu cầu (quyết định 1.6a, 6.4, 6.5, 6.6)
-- MySQL 8.4 | Áp dụng sau V006. Không cần file grants: cột mới nằm trong quyền INSERT/UPDATE bảng
-- design_requests đã có, procedure dùng quyền EXECUTE đã có.
--
-- TRẠNG THÁI: chỉ kiểm thử trên MySQL 8.4 local. CHƯA áp dụng lên Aiven (cần duyệt riêng).
--
-- THAY ĐỔI
--   1. design_requests.handover_note: ghi chú nhận/giao tùy chọn, chỉ để ghi khu vực.
--   2. sp_send_request_to_bakery (bản V005): giữ mọi kiểm tra cũ, bỏ khóa khoảng trống trên request_bakeries, thêm:
--      * REQUEST_SIZE_REQUIRED: yêu cầu (kể cả nháp cũ) phải có kích thước hoặc số phần ăn.
--      * REQUEST_PICKUP_TOO_SOON / REQUEST_PICKUP_TOO_FAR: mỗi lần gửi, giờ nhận cách hiện tại
--        từ 24 giờ tới 12 tháng (cả hai mốc đều được nhận).
--      * REQUEST_BAKERY_LIMIT: tối đa 10 tiệm mỗi yêu cầu, tính cả tiệm đã từ chối.
--      * CUSTOMER_OPEN_REQUEST_LIMIT: tối đa 5 yêu cầu đang mở và chưa quá giờ nhận mỗi khách.
--        Khóa dòng users của khách trước khi đếm để hai lần gửi đồng thời không vượt giới hạn.
--
-- Yêu cầu đã mở trước V007 giữ nguyên; quy tắc chỉ áp dụng cho lần gửi mới.
--
-- VẬN HÀNH: DDL tự COMMIT từng câu; migration KHÔNG atomic. Lỗi giữa chừng thì kiểm tra thủ công cột và
-- procedure trước khi xử lý tiếp. Dòng version 7 chỉ được ghi ở câu cuối.
-- =============================================================================

SET NAMES utf8mb4;

USE decakes_db;

DROP PROCEDURE IF EXISTS tmp_v007_precheck;

DELIMITER $$

CREATE PROCEDURE tmp_v007_precheck()
BEGIN
  DECLARE v_v6 INT DEFAULT 0;
  DECLARE v_v7 INT DEFAULT 0;
  SELECT COUNT(*) INTO v_v6 FROM schema_migrations WHERE version = 6;
  SELECT COUNT(*) INTO v_v7 FROM schema_migrations WHERE version = 7;
  IF v_v6 <> 1 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V007_REQUIRES_V6';
  END IF;
  IF v_v7 <> 0 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'MIGRATION_V007_ALREADY_APPLIED';
  END IF;
END$$

DELIMITER ;

CALL tmp_v007_precheck();

DROP PROCEDURE tmp_v007_precheck;

ALTER TABLE design_requests
  ADD COLUMN handover_note VARCHAR(500) NULL AFTER inscription_text;

DELIMITER $$

DROP PROCEDURE IF EXISTS sp_send_request_to_bakery$$

-- ----- BLOCK: sp_send_request_to_bakery -----
-- Khách gửi yêu cầu (draft/open) cho một tiệm 'active' còn hạn gói (bản V007). Yêu cầu draft chuyển open.
CREATE PROCEDURE sp_send_request_to_bakery(
  IN p_request_id  BIGINT,
  IN p_customer_id BIGINT,
  IN p_bakery_id   BIGINT
)
BEGIN
  DECLARE v_now            DATETIME(3);
  DECLARE v_owner          BIGINT       DEFAULT NULL;
  DECLARE v_request_status VARCHAR(20)  DEFAULT NULL;
  DECLARE v_pickup_at      DATETIME(3)  DEFAULT NULL;
  DECLARE v_size           VARCHAR(100) DEFAULT NULL;
  DECLARE v_servings       SMALLINT UNSIGNED DEFAULT NULL;
  DECLARE v_existing       BIGINT       DEFAULT NULL;
  DECLARE v_customer_lock  BIGINT       DEFAULT NULL;
  DECLARE v_count          INT          DEFAULT 0;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;
  IF p_request_id IS NULL OR p_customer_id IS NULL OR p_bakery_id IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'INVALID_ARGUMENT';
  END IF;
  START TRANSACTION;
  -- Khóa: design_requests -> users (chỉ lần gửi đầu) -> guard
  SELECT customer_id, status, pickup_at, size_description, servings
    INTO v_owner, v_request_status, v_pickup_at, v_size, v_servings
  FROM design_requests WHERE id = p_request_id
  FOR UPDATE;
  IF v_owner IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_FOUND';
  END IF;
  -- V007: lần gửi đầu tiên mở thêm một yêu cầu. Khóa độc quyền dòng users (thay vì nâng từ khóa chia sẻ
  -- của guard) để các lần mở yêu cầu của cùng khách xếp hàng trước khi đếm.
  IF v_request_status = 'draft' THEN
    SELECT id INTO v_customer_lock FROM users WHERE id = p_customer_id FOR UPDATE;
  END IF;
  -- V007: đọc không khóa. Dòng gửi chỉ được thêm bởi procedure này, dưới khóa design_requests đang giữ. Bản cũ
  -- đọc FOR UPDATE một dòng chưa có nên giữ khóa khoảng trống: hai yêu cầu cạnh nhau gửi cùng lúc sẽ deadlock.
  -- Đây cũng là lần đọc không khóa đầu tiên nên snapshot đã thấy mọi thay đổi commit trước khi giữ khóa users.
  SELECT id INTO v_existing
  FROM request_bakeries WHERE design_request_id = p_request_id AND bakery_id = p_bakery_id;
  -- Bảng tham chiếu (khóa chia sẻ)
  CALL sp_guard_active_customer(p_customer_id);
  IF v_owner <> p_customer_id THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'NOT_REQUEST_OWNER';
  END IF;
  IF v_request_status NOT IN ('draft', 'open') THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_NOT_OPEN';
  END IF;
  IF v_existing IS NOT NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_ALREADY_SENT';
  END IF;
  IF (v_size IS NULL OR TRIM(v_size) = '') AND v_servings IS NULL THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_SIZE_REQUIRED';
  END IF;
  CALL sp_guard_bakery_active(p_bakery_id);
  -- Thời gian sau khi đã giữ khóa (xem quy ước 5)
  SET v_now = SYSDATE(3) - INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(3), NOW(3)) MICROSECOND;
  -- V005: quyền gói của tiệm tại v_now (sau khi đã giữ khóa).
  CALL sp_guard_bakery_entitled(p_bakery_id, v_now);
  IF v_pickup_at <= v_now THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_PICKUP_IN_PAST';
  END IF;
  IF v_pickup_at < v_now + INTERVAL 24 HOUR THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_PICKUP_TOO_SOON';
  END IF;
  IF v_pickup_at > v_now + INTERVAL 12 MONTH THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_PICKUP_TOO_FAR';
  END IF;
  SELECT COUNT(*) INTO v_count FROM request_bakeries WHERE design_request_id = p_request_id;
  IF v_count >= 10 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'REQUEST_BAKERY_LIMIT';
  END IF;
  IF v_request_status = 'draft' THEN
    SELECT COUNT(*) INTO v_count
    FROM design_requests WHERE customer_id = p_customer_id AND status = 'open' AND pickup_at > v_now;
    IF v_count >= 5 THEN
      SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'CUSTOMER_OPEN_REQUEST_LIMIT';
    END IF;
  END IF;
  INSERT INTO request_bakeries (design_request_id, bakery_id, status, sent_at, updated_at)
  VALUES (p_request_id, p_bakery_id, 'pending', v_now, v_now);
  IF v_request_status = 'draft' THEN
    UPDATE design_requests SET status = 'open', updated_at = v_now WHERE id = p_request_id;
  END IF;
  COMMIT;
END$$

DELIMITER ;

INSERT INTO schema_migrations (version, description)
VALUES (7, 'request send rules: handover note, size required, pickup window, bakery and open request limits');
