# Tiêu chí hoàn thành

Danh sách kiểm trước khi báo một việc là xong. File này gom các quy tắc đã có trong [AGENTS.md](../AGENTS.md) và [DEVELOPMENT_WORKFLOW.md](DEVELOPMENT_WORKFLOW.md), không thêm quy tắc mới. Nếu có chỗ khác nhau, theo hai file đó.

Mục nào không liên quan tới việc đang làm thì ghi "không áp dụng" kèm lý do ngắn.

## Mọi thay đổi

- [ ] Kết quả khớp yêu cầu và tiêu chí đã thống nhất. Nghiệp vụ khớp [BUSINESS_DECISIONS_2026-12.md](BUSINESS_DECISIONS_2026-12.md); không còn quy tắc nào bị tự đoán.
- [ ] Chỉ sửa file thuộc phạm vi. Thay đổi chưa commit có từ trước vẫn còn nguyên.
- [ ] Đã xem toàn bộ diff và đọc từng file mới; `git diff --check` không báo lỗi.
- [ ] Không có mật khẩu, token, chuỗi kết nối hoặc khóa trong code, log, tài liệu hay kết quả báo cáo.
- [ ] Tài liệu liên quan đã cập nhật, liên kết trong đó mở được.

## Thay đổi code

- [ ] Build thành công.
- [ ] Hành vi mới hoặc được sửa có test ở các lớp bị ảnh hưởng, và test liên quan đều đạt. Lệnh chạy: [Validation commands](DEVELOPMENT_WORKFLOW.md#validation-commands).
- [ ] Đúng chiều phụ thuộc giữa Domain, Application, Infrastructure và Api. Không thêm package hoặc sửa Accounts, hạ tầng dùng chung khi chưa được duyệt.
- [ ] Giá trị trong SQL đều là tham số; tên cột hoặc thứ tự sắp xếp động lấy từ danh sách cho phép ở server.
- [ ] Giữ nguyên các lớp bảo vệ: cookie HttpOnly, CSRF cho thao tác ghi, phân quyền, kiểm tra phiên, che chi tiết lỗi.
- [ ] Nếu đổi hợp đồng API: đã nêu rõ ảnh hưởng tới repo FE.

## Thay đổi database

- [ ] Có migration `V00N` mới, kèm `.grants.sql` nếu cần thêm quyền. Không sửa `database/install` hoặc migration đã có.
- [ ] Đã chạy test trên MySQL 8.4 dùng tạm ở loopback theo [tests/README.md](../tests/README.md). Test không dùng database không thay thế được bước này.
- [ ] Báo cáo ghi rõ migration đã áp dụng lên Aiven hay chưa. Việc áp dụng là việc riêng, phải được duyệt.

## Thay đổi chỉ có tài liệu

- [ ] Tên file, lệnh và liên kết đã được đối chiếu với repo.
- [ ] Đã chạy build và test không dùng database. Không chạy lệnh cài secret, tạo nhánh, ghi database hoặc phát hành chỉ để thử tài liệu.

## Báo cáo

Báo cáo gồm năm phần:

| Phần | Nội dung |
| --- | --- |
| Changes | Đã thay đổi gì |
| Validation | Lệnh chính xác, kết quả thật và `PASS`, `FAIL` hoặc `NOT RUN` cho từng mục; nêu số test bị bỏ qua |
| Result | `DONE`, `PARTIAL` hoặc `BLOCKED` |
| Limitations | Điều chưa làm hoặc chưa kiểm chứng |
| Risks | Rủi ro còn lại |

Chọn kết quả:

- **DONE:** mọi kiểm tra bắt buộc đều đạt và mọi mục Validation đều là `PASS`.
- **PARTIAL:** đã làm được một phần, hoặc còn kiểm tra bắt buộc chưa chạy hay chưa đạt. Ghi rõ phần còn lại.
- **BLOCKED:** không thể làm tiếp nếu thiếu quyết định, quyền hoặc môi trường. Ghi rõ đang thiếu gì.

Test bị bỏ qua và kết quả của lần chạy cũ không được tính là `PASS`. Build thành công không chứng minh hành vi đúng.

Việc chưa commit vẫn có thể là DONE nếu commit không thuộc phạm vi, nhưng phải nói rõ là chưa commit. DONE không phải là quyền commit, push, tạo PR hoặc merge.
