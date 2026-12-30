# DeCakes Backend

Quy tắc làm việc bắt buộc, dùng chung với các công cụ khác:

@AGENTS.md

## Nghiệp vụ

[docs/BUSINESS_DECISIONS_2026-12.md](docs/BUSINESS_DECISIONS_2026-12.md) là nguồn đúng về nghiệp vụ và thứ tự triển khai. Đọc các mục liên quan trước khi lập kế hoạch hoặc code. Tài liệu cũ nói khác thì theo file này. Nhãn **Đổi** nghĩa là code hiện tại đang làm khác. Thiếu quy tắc thì hỏi người dùng.

Trao đổi với người dùng bằng tiếng Việt.

## Lệnh

```powershell
dotnet build DeCakes.slnx --no-restore -m:1 -nr:false
```

Test không dùng database: chạy đúng khối lệnh ở [docs/DEVELOPMENT_WORKFLOW.md](docs/DEVELOPMENT_WORKFLOW.md#validation-commands). Khối đó tạm bỏ biến `DECAKES_TEST_MYSQL_ADMIN` rồi khôi phục.

Test với MySQL thật: đọc [tests/README.md](tests/README.md), chỉ dùng MySQL 8.4 disposable trên loopback.

## Thay đổi database

- Tạo file `database/migrations/V00N__*.sql` mới, kèm `.grants.sql` nếu cần thêm quyền. Không sửa `database/install` hay migration đã có.
- Kiểm thử trên MySQL local trước. Áp dụng lên Aiven là việc riêng, phải được người dùng duyệt.
- Đổi hợp đồng API thì nêu rõ ảnh hưởng tới repo FE và cập nhật tài liệu liên quan.
