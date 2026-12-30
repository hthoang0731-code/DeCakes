# Admin: dữ liệu xét duyệt và snapshot

Ngày 03/11/2026. Nhánh đang dùng `feature/bakery-onboarding-admin-review`. Phạm vi đã được đồng ý: bổ sung thông tin chỉ đọc và chặn quyết định dựa trên dữ liệu admin chưa xem. Không thay schema, migration, grants, Accounts, policy, trạng thái hay quy tắc chọn gói. Không truy cập Aiven, Resend hoặc payOS. Giữ các thay đổi LocalWebHost/FE onboarding sẵn có; không stage/commit/push.

## Hợp đồng

`GET /api/admin/bakeries/{bakeryId}/review-context` dùng cookie và policy Admin như các endpoint Admin hiện có; no-store, không có ngoại lệ session. Anonymous 401; customer/bakery 403; id tiệm không tồn tại 404 `BAKERY_NOT_FOUND`.

Response gồm:

- `profile`: các trường của `AdminBakeryDto`, bao gồm trạng thái, isDemo, createdAt/updatedAt; không dùng predicate public Catalog.
- `owners`: membership owner active, sắp theo userId; mỗi item có `userId`, `fullName`, `email`, `status`, `emailVerifiedAt` nullable. Trả cả owner có user disabled để admin thấy tình trạng thật; không trả staff/removed. Không giả định chỉ có một owner.
- `selectedPlan`: null nếu chưa chọn; nếu có gồm `planId`, `code`, `name`, `status`, `monthlyPrice`, `yearlyPrice`, `currency`, `selectedByUserId`, `selectedAt` (lần chọn gần nhất), `planUpdatedAt`. Vẫn đọc được gói retired; null price là chưa định giá.
- `trial`: null nếu chưa từng có; nếu có gồm `id`, `planId`, `startsAt`, `endsAt` UTC. Không tự suy ra active từ đồng hồ client hoặc gộp trial với kỳ paid.
- `lastReviewEventId`: null nếu chưa có sự kiện; id mới nhất gồm cả submitted.
- `reviewVersion`: chuỗi opaque dạng `v1_` + 64 ký tự hex thường. Đây là marker đồng thời, không phải credential; client giữ nguyên và không tự tính/sửa.

GET dùng transaction repeatable-read để các giá trị hiển thị và marker thuộc cùng snapshot. Chỉ SELECT cột cần thiết; không đọc password hash, session version, user token hay invitation token.

`POST /api/admin/bakeries/{bakeryId}/review` giữ policy Admin và CSRF. Body hiện tại:

```json
{ "decision": "approve", "reason": null, "reviewVersion": "<nguyên giá trị từ review-context>" }
```

- Thiếu/sai dạng reviewVersion → 400 ValidationProblemDetails ở trường `reviewVersion`, chưa gọi store. Client cũ chỉ gửi decision/reason phải được cập nhật cùng backend; không có đường ghi bỏ qua marker.
- Dữ liệu đã đổi nhưng vẫn pending_review → 409 `REVIEW_SNAPSHOT_CHANGED`. Không đổi trạng thái, không thêm sự kiện, không tạo trial; admin phải đọc và xác nhận lại dữ liệu mới. Không tự đọc version mới rồi tự gửi lại POST.
- Đã được xử lý (không còn pending_review) → giữ 409 `BAKERY_NOT_PENDING_REVIEW`; tiệm không có → giữ 404. Chưa chọn gói khi approve → giữ 409 `PLAN_NOT_SELECTED`.
- Thành công vẫn trả danh sách sự kiện như trước. Approve cấp tối đa một trial 30 × 24 giờ; request_changes về draft; reject là kết thúc. Không tự chặn đổi gói khi chờ duyệt hoặc thêm điều kiện email/giá vào quyết định ngoài quy tắc hiện hữu.

## Kiểm tra đồng thời

Store khóa bakery FOR UPDATE trước, sau đó đọc dữ liệu hiện tại bằng FOR SHARE và đối chiếu marker trong chính transaction ghi. Selection/profile ghi bằng cùng khóa bakery; các dòng owner/plan/subscription/trial/event liên quan được giữ khóa đọc tới lúc quyết định commit. Tránh việc đọc version trước lúc chờ khóa hoặc dùng snapshot cũ của transaction khi khóa đã nhả.

Marker SHA-256 gồm hồ sơ, owner và xác minh email, thông tin gói/giá/trạng thái, trial, thời điểm chọn và sự kiện gần nhất. Thay đổi gói A→B→A vẫn bị phát hiện dù trong cùng mili giây: mỗi lần đổi gói thật làm `bakery_subscriptions.updated_at` tăng ít nhất 1 ms bằng GREATEST; chọn lại đúng gói hiện tại vẫn no-op. Profile về draft rồi gửi lại được nhận diện qua id sự kiện mới, kể cả trường nội dung/timestamp trùng.

Không tạo cột revision hoặc lịch sử mới. Marker đối chiếu snapshot hiện tại và dấu vết cập nhật qua ứng dụng; không thay thế audit log hay bảo vệ trước người vận hành trực tiếp ghi lại mọi giá trị/timestamp bằng SQL đặc quyền.

## Tích hợp FE

Trang `/admin/bakeries/:id` đọc review-context làm nguồn cho cả dữ liệu hiển thị và version, hiển thị owner/email, gói, trial. Quyết định gửi đúng version đã hiển thị. Khi context version đổi, bảng xác nhận cũ được dựng lại/đóng; 409 đọc lại nhưng không tự POST. Response thiếu/sai version không cho quyết định. Khóa khi mất mạng/5xx vẫn dùng WriteFlow hiện hữu; marker không cung cấp idempotency hay tự mở khóa một lệnh chưa rõ kết quả.

## File

- Application: `AdminBakeryReviewContext.cs`, `BakeryOnboardingDtos.cs`, `BakeryReviewService.cs`, `IBakeryOnboardingStore.cs`.
- Infrastructure: `MySqlBakeryReviewContext.cs` (partial store đọc snapshot), `MySqlBakeryOnboardingStore.cs` (đối chiếu dưới khóa, timestamp chọn gói tăng đơn điệu).
- Api: `AdminBakeryReviewsController.cs`.
- Tests: `AdminReviewContextApiTests`, `AdminReviewVersionTests`, `MySqlBakeryReviewSnapshotTests`, các test onboarding/Admin/OpenAPI và scripted store hiện hữu.
- FE: `AdminReviewPages.tsx`, `types.ts`, mock tests và local onboarding spec. Không sửa công cụ host/harness đang có thay đổi của lượt trước.

## Kiểm chứng

Lệnh, số PASS/FAIL/SKIP và tài nguyên dọn dẹp của lượt này: [tests/README](../tests/README.md#admin-review-snapshot--03112026). Bằng chứng fake/HTTP mock được tách với SQL thật và trình duyệt local. Không kiểm thử mạng thật bị ngắt giữa POST và commit, Aiven, mail provider, payment provider, Firefox/Safari hoặc thiết bị vật lý trong task này.
