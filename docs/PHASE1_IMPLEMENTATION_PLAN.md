# Kế hoạch Đợt 1: hoàn thiện luồng yêu cầu → báo giá → đơn

> Soạn 28/12/2026. **Trạng thái: đã duyệt 29/12/2026**, gồm mọi đề xuất ở mục 1 và nhánh ở mục 6. Tám bước đã làm xong trên môi trường local; V007–V011 chưa áp dụng lên Aiven.
> Nguồn nghiệp vụ: `BUSINESS_DECISIONS_2026-12.md` (1.6a, 2.7, chủ đề 6, 7, 8, mục 14).
> Ngoài phạm vi: gửi thông báo và email của 8.5 (Đợt 5), phần xem của quản trị ở 8.8 và 8.14 (Đợt 4), áp dụng migration lên Aiven (xin duyệt riêng).

## 1. Điểm đã chọn

File quyết định chưa nói rõ các điểm này. Người dùng đã duyệt theo cột "Đề xuất".

| # | Câu hỏi | Đề xuất | Lý do |
| --- | --- | --- | --- |
| H1 | Yêu cầu đã quá ngày nhận, tiệm có được **sửa** báo giá đang có không? (6.11 chặn "báo giá mới", 7.14 cho khách chọn báo giá còn hạn) | Không sửa được, vẫn rút được | Sửa tạo ra một phiên bản mới, tức là một báo giá mới |
| H2 | Còn dưới 24 giờ tới giờ nhận, khách có gửi **thêm tiệm** cho yêu cầu đang mở được không? (6.5) | Không. Mỗi lần gửi đều phải cách giờ nhận từ 24 giờ tới 12 tháng | Tiệm nhận sau cũng cần đủ thời gian |
| H3 | Nhãn "Sắp hết hạn" hiện khi báo giá còn bao lâu? (7.11) | Còn từ 6 giờ trở xuống | Hạn gợi ý là 48 giờ, tối thiểu 2 giờ |
| H4 | Tiệm có thấy **lý do** khách hủy yêu cầu hoặc hủy đơn chờ xác nhận không? (6.8, 8.6) | Có. Ô nhập ghi rõ "Tiệm sẽ thấy lý do này" | Tiệm đã bỏ công báo giá nên cần biết |

Cách hiểu áp dụng cho cả đợt:

- Mỗi yêu cầu vẫn chỉ có một đơn. Đơn bị hủy hoặc từ chối thì yêu cầu kết thúc; khách dùng "Tạo bản sao".
- Khách hủy được cả yêu cầu nháp. Tiệm từ chối yêu cầu được cả khi hết hạn gói hoặc bị đình chỉ, giống quy tắc từ chối đơn hiện nay.
- Giới hạn 10 tiệm tính cả tiệm đã từ chối. Giới hạn 5 yêu cầu chỉ tính yêu cầu đang mở, chưa quá ngày; nháp không tính.
- Mọi tiệm đã nhận yêu cầu nhưng không được chọn đều thấy "Khách đã chọn tiệm khác", kể cả tiệm chưa báo giá.
- Tên người nhận và số điện thoại hiện cho tiệm cùng lúc, sau khi tiệm xác nhận. Trước đó tiệm chỉ thấy họ tên khách. Đơn hủy sau khi đã xác nhận thì tiệm vẫn thấy, để hai bên xử lý tiền cọc.
- Số điện thoại có 8–15 chữ số. Form điền sẵn từ tài khoản, nhưng số nhập khi đặt chỉ lưu vào đơn, không ghi ngược vào tài khoản (không đụng Accounts).
- Ghi chú nhận/giao tối đa 500 ký tự.

## 2. Hiện trạng so với quyết định

| Nhóm | Code và schema hiện tại |
| --- | --- |
| 1.6a, 6.4, 6.5, 6.6 | Chưa có cột ghi chú. Kích thước và số phần đều tùy chọn. `sp_send_request_to_bakery` chỉ chặn giờ nhận đã qua; không giới hạn số tiệm và số yêu cầu |
| 6.7 | Chưa có |
| 6.8 | Trạng thái `cancelled` chỉ được đặt khi tiệm từ chối đơn. Chưa có lý do và thời điểm |
| 6.9, 6.10 | Schema có sẵn `viewed`, `declined`, `decline_reason`, nhưng chưa có API hay giao diện ghi |
| 6.11 | `sp_create_quote` không kiểm tra ngày nhận của yêu cầu |
| 6.12, 7.13 | Inbox không trả tên khách; chỉ có trạng thái chung của yêu cầu |
| 7.7, 7.8 | Giá nhận 2 chữ số thập phân. Hạn báo giá chỉ cần ở tương lai và không sau giờ nhận |
| 7.9, 7.11 | Server đã chặn chọn bản cũ. Giao diện là danh sách phiên bản, chưa so sánh và chưa chỉ ra thay đổi |
| 7.10 | `sp_withdraw_quote` không nhận lý do |
| 2.7, 8.4 | `POST .../accept` không có nội dung gửi kèm; `orders` thiếu cột liên hệ |
| 8.6, 8.8, 8.10, 8.14 | `orders` có trạng thái `ready`, `picked_up`, `cancelled` nhưng chưa có thao tác nào chuyển sang |

## 3. Quy ước chung

- Mỗi bước có migration riêng, chỉ thêm mới; không sửa `database/install` và V002–V006. Không procedure nào bị viết lại ở hai migration.
- Thứ tự khóa giữ nguyên: `design_requests → request_bakeries → quotes → orders`, sau đó mới tới bảng tham chiếu. `v_now` lấy sau khi giữ khóa.
- Mỗi mã lỗi mới có trong danh sách cho phép phía C#, `ProblemDetails.code`, thông điệp tiếng Việt ở FE và test đối chiếu SQL.
- Thao tác ghi mới ở FE dùng `WriteFlow` hoặc `AcceptFlow`: không tự gửi lại; "chưa rõ kết quả" thì khóa và đọc lại.
- Mỗi bước báo theo `DEFINITION_OF_DONE.md`: kiểm tra BE và FE, MySQL 8.4 tạm, E2E giả lập. Bước 8 chạy E2E local thật.

## 4. Các bước

### Bước 1. Quy tắc tạo và gửi yêu cầu — 1.6a, 6.4, 6.5, 6.6

- **Migration `V007__request_send_rules.sql`:** thêm `design_requests.handover_note VARCHAR(500) NULL`; tạo lại `sp_send_request_to_bakery`. Mã mới: `REQUEST_SIZE_REQUIRED`, `REQUEST_PICKUP_TOO_SOON`, `REQUEST_PICKUP_TOO_FAR`, `REQUEST_BAKERY_LIMIT`, `CUSTOMER_OPEN_REQUEST_LIMIT`. Khóa dòng `users` của khách (`FOR UPDATE`) trước khi đếm, để hai lần gửi đồng thời không vượt 5 yêu cầu.
- **API:** `handoverNote` trong tạo, sửa, đọc yêu cầu và trong inbox chi tiết. Lưu nháp cần kích thước hoặc số phần. Mốc 24 giờ và 12 tháng kiểm tra lúc gửi.
- **BE:** `DesignRequests/*` (DTO, validator, service, store), `SendRequestProcedureErrors`, `DesignRequestsController`, `BakeryWorkspace` DTO và store.
- **FE:** `RequestForm`, `RequestPages`, `SendToBakeries` (đếm x/10, dừng khi gặp mã mới), `InboxPages`, `validation.ts`. Chữ nhắc chỉ ghi khu vực, không ghi địa chỉ hoặc số điện thoại.
- **Test:** biên 24 giờ và 12 tháng, tiệm thứ 11, yêu cầu mở thứ 6, yêu cầu quá ngày không bị đếm, nháp cũ thiếu kích thước, hai lần gửi đồng thời ở mốc 5.
- **Rủi ro:** test hiện có dùng giờ nhận ngoài khoảng mới (E2E local dùng năm 2035) nên phải sửa dữ liệu test, không nới quy tắc. Khóa `users` cần test không gây deadlock với `sp_accept_quote`.

### Bước 2. Đã xem, từ chối, hủy, quá hạn, tên khách — 6.8 đến 6.12, 7.13

- **Migration `V008__request_responses.sql`:** thêm `design_requests.cancelled_at`, `cancel_reason VARCHAR(500)`. Procedure mới `sp_cancel_design_request`, `sp_decline_request`. Tạo lại `sp_create_quote`, `sp_revise_quote` để chặn yêu cầu quá ngày (`REQUEST_OVERDUE`; phần sửa theo H1). Hủy yêu cầu chuyển báo giá đang gửi sang `not_selected`.
- **API mới:**
  - `POST /api/design-requests/{id}/cancel` với `{ reason? }`
  - `POST /api/bakery-workspace/bakeries/{b}/requests/{r}/viewed`: gọi lặp vẫn an toàn, chỉ đổi `pending → viewed`, không giành chỗ với báo giá
  - `POST .../requests/{r}/decline` với `{ reason }`; còn báo giá hiện hành thì 409 `QUOTE_MUST_BE_WITHDRAWN`
- **Dữ liệu trả thêm:** `isOverdue` do server tính. Inbox có `customerName` và `outcome` (`open`, `overdue`, `customer_cancelled`, `chose_other`, `ordered_here`), không kèm tên hay giá của tiệm khác.
- **FE:** nút hủy và từ chối có hộp xác nhận; inbox tự ghi "Đã xem" khi mở chi tiết, lỗi ghi không chặn việc đọc; nhãn "Đã quá hạn", "Khách đã hủy", "Khách đã chọn tiệm khác".
- **Test đồng thời:** từ chối với tạo báo giá, hủy với chọn báo giá, đã xem với tạo báo giá. Test quyền: tiệm khác, nhân viên đã bị gỡ, khách khác.
- **Rủi ro:** `cancelled` có hai nguồn. Phân biệt bằng việc yêu cầu có đơn hay không, vì hiện nay chỉ từ chối đơn mới tạo ra `cancelled`.

### Bước 3. Tạo bản sao — 6.7

- **Không cần migration hay API mới.** Nút mở form tạo yêu cầu điền sẵn từ yêu cầu cũ (`/customer/requests/new?copyFrom={id}`); lưu bằng API tạo nháp hiện có. Database không cho lưu giờ nhận đã qua, nên giờ cũ không còn hợp lệ thì để trống cho khách chọn.
- **FE:** `RequestPages`, `RequestForm`, nút ở trang yêu cầu và ở trang đơn đã hủy hoặc bị từ chối.
- **Test:** sao chép từ mọi trạng thái, giờ đã qua, mẫu bánh không còn hiển thị, id của khách khác trả "không tìm thấy", bản gốc không đổi.

### Bước 4. Quy tắc báo giá — 7.7, 7.8, 7.10

- **Migration `V009__quote_rules.sql`:** thêm `quotes.withdraw_reason VARCHAR(500) NULL`; tạo lại `sp_guard_quote_content` (giá nguyên đồng, hạn cách hiện tại ít nhất 2 giờ) và `sp_withdraw_quote` (bắt buộc lý do).
- **API:** `POST .../withdraw` nhận `{ reason }`; `QuoteDto.withdrawReason`; mã `QUOTE_VALIDITY_TOO_SHORT`, `QUOTE_WITHDRAW_REASON_REQUIRED`.
- **FE:** ô giá chỉ nhận số nguyên, ghi "đã gồm phụ thu, chưa gồm phí giao"; hạn điền sẵn 48 giờ nhưng không quá giờ nhận; form lý do rút; khách thấy lý do.
- **Rủi ro:** báo giá cũ có phần lẻ vẫn đọc và chọn được; chỉ bản mới phải là số nguyên. Vì vậy không thêm `CHECK` lên bảng.

### Bước 5. So sánh và cập nhật báo giá — 7.9, 7.11

- **Không cần migration hay API mới.** Dùng danh sách `status=submitted` hiện có.
- **FE:** bảng so sánh các báo giá hiện hành, cuộn ngang trên điện thoại, sắp theo giá hoặc giờ nhận, ba nhãn; lịch sử phiên bản giữ ở phần riêng.
- **Cập nhật khi đang xem:** đọc lại khi quay lại tab, khi mở hộp xác nhận và khi server báo `QUOTE_NOT_AVAILABLE`. Có bản mới thì báo, liệt kê từng trường thay đổi (cũ → mới) và bắt xác nhận lại từ đầu.
- **Test:** nhãn ở đúng mốc, sắp xếp khi bằng nhau, tiệm sửa giữa lúc xác nhận, tiệm rút giữa lúc xác nhận.

### Bước 6. Liên hệ khi đặt — 2.7, 8.4, phần số điện thoại của 6.12

- **Migration `V010__order_contact.sql`:** thêm `orders.recipient_name VARCHAR(150)`, `recipient_phone VARCHAR(20)`, cho phép NULL vì đơn cũ không có; tạo lại `sp_accept_quote` với hai tham số bắt buộc. Tăng `OrderWorkflowVersion` lên 10.
- **API:** `POST .../accept` nhận `{ recipientName, recipientPhone }`. Tách DTO đơn: khách thấy liên hệ mình đã nhập và số công khai của tiệm; tiệm chỉ nhận liên hệ của khách khi đã xác nhận. Server cắt dữ liệu, không để FE ẩn.
- **FE:** hai ô trong hộp xác nhận chọn báo giá, điền sẵn từ tài khoản; phần liên hệ trên trang đơn của hai phía.
- **Test:** số điện thoại không có trong phản hồi cho tiệm (danh sách và chi tiết) khi chờ xác nhận, bị từ chối, hoặc khách hủy trước khi xác nhận; có sau khi xác nhận. Không ghi số điện thoại vào log.
- **Rủi ro:** đổi tham số procedure nên API và database phải lên cùng nhau.

### Bước 7. Tiến trình và hủy đơn — 8.5 (hiển thị), 8.6 đến 8.14

- **Migration `V011__order_lifecycle.sql`:** thêm `orders.ready_at`, `cancelled_by_party` (`customer`, `bakery`), `cancelled_by_user_id`, `cancel_reason_code` (`customer_changed_mind`, `customer_request`, `bakery_unable`, `customer_no_show`, `not_delivered`), `cancel_detail VARCHAR(500)`, cùng `CHECK` giữa các cột. Migration kiểm tra trước, dừng nếu đã có đơn `cancelled` thiếu thông tin. Procedure mới:

| Procedure | Từ → sang | Điều kiện |
| --- | --- | --- |
| `sp_customer_cancel_order` | Chờ xác nhận → Đã hủy | Chủ đơn, lý do tùy chọn |
| `sp_bakery_mark_order_ready` | Đã xác nhận → Sẵn sàng | Thành viên tiệm |
| `sp_bakery_complete_order` | Đã xác nhận, Sẵn sàng → Đã giao | Thành viên tiệm |
| `sp_bakery_cancel_order` | Đã xác nhận, Sẵn sàng → Đã hủy | Loại lý do và chi tiết; "không nhận bánh" chỉ sau giờ nhận |
| `sp_customer_report_undelivered` | Đã xác nhận, Sẵn sàng → Đã hủy | Quá giờ nhận 24 giờ |

- Các thao tác của tiệm không kiểm tra gói và đình chỉ (8.12). Hủy đơn cũng kết thúc yêu cầu.
- Tăng `OrderWorkflowVersion` lên 11.
- **API:** khách `POST /api/orders/{id}/cancel`, `/report-undelivered`; tiệm `POST .../orders/{id}/ready`, `/complete`, `/cancel`. Đơn trả thêm `isConfirmationOverdue`, `canReportUndelivered`.
- **FE:** nút theo trạng thái, hộp xác nhận "không hoàn tác"; dòng "DeCakes không thu hộ, không giữ tiền và không hoàn tiền bánh" ở cả hai trang đơn; nhãn quá 24 giờ chưa xác nhận; hướng dẫn gọi tiệm khi đơn đã xác nhận.
- **Test:** mọi cặp trạng thái không hợp lệ; tranh chấp xác nhận với khách hủy, đã giao với hủy, đã giao với "không giao bánh"; tiệm hết hạn và bị đình chỉ; mốc giờ nhận và mốc 24 giờ.
- **Rủi ro:** đây là bước lớn nhất. Làm BE xong và đạt test rồi mới làm FE.

### Bước 8. Kiểm tra toàn luồng và tài liệu

- E2E local thật từ tạo yêu cầu tới đã giao, cùng các nhánh hủy, từ chối, rút và tạo bản sao; xem giao diện máy tính và điện thoại.
- Chạy lại toàn bộ test BE, MySQL 8.4 và FE.
- Cập nhật `docs/QUOTES.md`, `docs/ORDERS.md`, `database/SCHEMA.md`, `database/STORED_PROCEDURES.md`, `README.md`, và ba tài liệu luồng ở `FE/docs`. Tài liệu API của từng bước sửa ngay trong bước đó.

## 5. Rủi ro chung

- **Aiven đang ở V006.** Từ bước 1, API của nhánh này đọc cột mới nên không chạy được với Aiven cho tới khi V007–V011 được áp dụng. Trong Đợt 1 chỉ chạy bằng `npm run dev:local`.
- **Migration MySQL không quay lui tự động:** `ALTER` và `CREATE PROCEDURE` tự commit từng câu. Trước khi lên Aiven cần kế hoạch riêng, bản sao lưu và kiểm tra dữ liệu cũ.
- **Đơn và yêu cầu cũ** thiếu liên hệ, kích thước hoặc lý do: giao diện hiện "Không có", không tự điền.

## 6. Nhánh và commit

- Đề xuất nhánh mới `feature/phase1-request-quote-order` ở cả hai repo, tách từ HEAD hiện tại (BE `296b011`, FE `9ac59e4`). Không tách từ `main` vì `main` chưa có các phần trước đó.
- Mỗi bước một commit ở mỗi repo sau khi test đạt. Không push, merge hoặc tạo PR.
