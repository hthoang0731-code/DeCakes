# DeCakes — Quyết định nghiệp vụ tháng 12/2026

Người dùng chốt từng chủ đề, hoàn tất ngày 27/12/2026. Toàn bộ nghiệp vụ được rà lại từ đầu, gồm cả các điểm đã chốt trước đó.

**Hiệu lực:** khi tài liệu này khác với [BUSINESS_SPECIFICATION.md](BUSINESS_SPECIFICATION.md), [BUSINESS_RULES_REVIEW.md](BUSINESS_RULES_REVIEW.md), [ACCOUNTS_AUTHORIZATION_PLAN.md](ACCOUNTS_AUTHORIZATION_PLAN.md) hoặc [FRONTEND_IMPLEMENTATION_PLAN.md](FRONTEND_IMPLEMENTATION_PLAN.md) thì theo tài liệu này.

**Giới hạn:** đây là quyết định nghiệp vụ, chưa phải thiết kế kỹ thuật. Tài liệu không cho phép tự commit, chạy migration hay sửa dữ liệu trên Aiven; mỗi việc đó cần được duyệt riêng.

| Nhãn | Ý nghĩa |
| --- | --- |
| **Giữ** | Đúng với code hoặc phạm vi hiện tại |
| **Đổi** | Code đang làm khác, cần sửa |
| **Mới** | Chưa có hoặc chưa đủ, cần làm thêm |
| **Sau** | Không làm trong MVP |

## 1. Mô hình sản phẩm và vai trò

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 1.1 | Sàn kết nối: khách gửi một yêu cầu tới nhiều tiệm, các tiệm báo giá, khách chọn một báo giá, tiệm xác nhận đơn | Giữ |
| 1.2 | Mẫu bánh chỉ để lấy cảm hứng, giá là tham khảo. Không mua mẫu ngay với giá cố định, không giỏ hàng | Giữ |
| 1.3 | Gửi báo giá là cam kết sơ bộ, tiệm xác nhận đơn là bước chốt cuối | Giữ |
| 1.4 | Mỗi yêu cầu tạo tối đa một đơn. Tiệm từ chối đơn thì khách tạo yêu cầu mới (dùng "Tạo bản sao", 6.7) | Giữ |
| 1.5 | Ngoài MVP: thanh toán tiền bánh, đặt cọc, hoàn tiền bánh, quản lý giao hàng, chat, đánh giá, mã giảm giá, AI tạo ảnh | Sau |
| 1.6 | Giao hàng do khách và tiệm tự thỏa thuận bên ngoài, ghi chú trong yêu cầu. DeCakes không quản lý giao hàng | Mới |
| 1.6a | Yêu cầu có ô tùy chọn "Ghi chú nhận/giao bánh", nhắc khách chỉ ghi khu vực. Địa chỉ cụ thể và số điện thoại chỉ trao đổi sau khi tiệm xác nhận đơn. Phí giao không nằm trong giá báo | Mới |
| 1.7 | DeCakes thu phí gói theo từng tiệm, không thu hoa hồng trên đơn | Giữ |
| 1.8 | Ba vai trò customer, bakery, admin; mỗi email một vai trò. Admin không tự đăng ký | Giữ |
| 1.9 | Tiền chỉ dùng VND. Giờ lưu UTC, hiển thị giờ Việt Nam | Giữ |
| 1.10 | Phạm vi toàn Việt Nam | Giữ |
| 1.10a | Tỉnh/thành của tiệm chọn từ danh sách chuẩn để khách lọc. Khách vẫn gửi được cho tiệm tỉnh khác, nhưng thấy rõ tỉnh/thành trước khi gửi | Đổi |

## 2. Tài khoản

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 2.1 | Khách và chủ tiệm tự đăng ký bằng email và mật khẩu, ở hai trang riêng | Giữ |
| 2.2 | Mật khẩu dài 12–128 ký tự | Giữ |
| 2.3 | Chưa xác minh email vẫn đăng nhập và xem được. Khách chưa tạo/gửi yêu cầu, chọn báo giá được; chủ tiệm chưa gửi duyệt, mời nhân viên, thanh toán được | Giữ |
| 2.4 | Link xác minh hạn 24 giờ, link đặt lại mật khẩu 30 phút, dùng một lần | Giữ |
| 2.5 | Đổi hoặc đặt lại mật khẩu sẽ đăng xuất các thiết bị khác | Giữ |
| 2.6 | Phiên tự gia hạn khi còn dùng: hết sau 8 giờ không hoạt động, tối đa 7 ngày. Admin giữ 2 giờ. Hiện mọi vai trò đều hết sau đúng 2 giờ | Đổi |
| 2.7 | Số điện thoại khách không bắt buộc khi đăng ký, bắt buộc khi chọn báo giá (8.4) | Mới |
| 2.8 | Người dùng tự sửa họ tên, số điện thoại; có trang đổi mật khẩu. Chưa cho đổi email | Mới |
| 2.9 | Đăng nhập bằng Google, Zalo, OTP điện thoại | Sau |
| 2.10 | Xóa tài khoản: nhận yêu cầu qua email hỗ trợ, admin khóa tài khoản, giữ lịch sử đơn | Mới |

## 3. Tiệm, hồ sơ, xét duyệt, nhân viên

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 3.1 | Tự đăng ký → điền hồ sơ → chọn gói → gửi duyệt → admin duyệt thì tiệm mới hoạt động | Giữ |
| 3.2 | Gửi duyệt cần tên, địa chỉ, tỉnh/thành, điện thoại, gói, và link ở 3.8 | Đổi |
| 3.3 | Admin có ba quyết định: duyệt, yêu cầu sửa, từ chối. Hai loại sau bắt buộc lý do | Giữ |
| 3.4 | Đang chờ duyệt thì không sửa hồ sơ, vẫn đổi được gói | Giữ |
| 3.5 | Chỉ chủ tiệm mời/gỡ nhân viên và mua/đổi gói | Giữ |
| 3.6 | Nhân viên báo giá, xác nhận/từ chối đơn như chủ tiệm | Giữ |
| 3.7 | Lời mời qua email, hạn 7 ngày, dùng một lần. Email đã là tài khoản khách thì phải dùng email khác. BE đã có; FE còn thiếu trang nhận lời mời và quản lý thành viên | Mới |
| 3.8 | Hồ sơ bắt buộc ít nhất một link trang bán hàng (Facebook, Zalo hoặc website). Admin gọi điện xác nhận trước khi duyệt. Giấy tờ kinh doanh để sau khi có tải ảnh | Mới |
| 3.9 | Sau khi được duyệt, chủ tiệm tự sửa mô tả, điện thoại, địa chỉ, link, có lưu lịch sử. Đổi tên hoặc tỉnh/thành phải được admin duyệt; trong lúc chờ, tiệm vẫn hoạt động với thông tin cũ | Mới |
| 3.10 | Admin mở lại được hồ sơ bị từ chối về bản nháp, có lý do | Mới |
| 3.11 | Mỗi tài khoản sở hữu một tiệm. Nhiều chi nhánh để sau | Giữ |
| 3.12 | Một nhân viên làm được cho nhiều tiệm. Không giới hạn số nhân viên | Giữ |
| 3.13 | Chuyển chủ tiệm | Sau |
| 3.14 | Nhân viên tự rời tiệm (chủ tiệm gỡ giúp) | Sau |
| 3.15 | Chủ tiệm bật/tắt "Tạm ngưng nhận yêu cầu". Tiệm vẫn hiện trên web kèm nhãn, vẫn xử lý yêu cầu và đơn đã có, hạn gói vẫn tính | Mới |

## 4. Gói, dùng thử, thu phí

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 4.1 | Gói Cơ bản: **600.000đ/tháng, 6.000.000đ/năm**, chỉnh sửa được (9.5). Trên Aiven giá vẫn đang trống | Mới |
| 4.2 | Hai tiệm active cũ trên Aiven là dữ liệu thử: giữ trạng thái bị chặn, ẩn khỏi trang công khai | Mới |
| 4.3 | Dùng thử 30 ngày từ lúc admin duyệt, mỗi tiệm một lần | Giữ |
| 4.4 | Hết hạn thì không nhận yêu cầu, báo giá, đơn mới. Vẫn xem lịch sử, xử lý đơn đã có, gia hạn | Giữ |
| 4.5 | Trả theo tháng hoặc năm qua cổng tự xác nhận, không tự trừ tiền định kỳ | Giữ |
| 4.6 | Gia hạn sớm không mất ngày còn lại | Giữ |
| 4.7 | Cổng thanh toán là payOS. Code đã có, chưa thử với tài khoản thật | Giữ |
| 4.8 | Một gói duy nhất, đủ chức năng, không giới hạn số báo giá hay đơn | Giữ |
| 4.9 | Không có thời gian ân hạn. Nhắc trước 7 ngày, trước 1 ngày và khi hết hạn | Mới |
| 4.10 | Không chọn được báo giá của tiệm vừa hết hạn; giao diện ghi rõ "Tiệm tạm thời không nhận đơn" | Mới |
| 4.11 | Admin tặng thêm ngày sử dụng, bắt buộc lý do, có lịch sử | Mới |
| 4.12 | Không hoàn phí gói. Thu trùng hoặc sai do lỗi hệ thống thì admin xử lý thủ công ngoài hệ thống. Quy định hiện rõ trước khi thanh toán | Mới |
| 4.13 | Tiệm bị đình chỉ: ngày sử dụng vẫn trôi, không gia hạn được. Đình chỉ nhầm thì bù bằng 4.11 | Giữ |
| 4.14 | Giá mới chỉ áp dụng cho lần mua sau, báo trước ít nhất 30 ngày khi tăng giá | Mới |
| 4.15 | MVP chỉ có lịch sử thanh toán trên web, chưa xuất hóa đơn | Mới |

## 5. Catalog và mẫu bánh

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 5.1 | Xem tiệm và mẫu bánh không cần đăng nhập | Giữ |
| 5.2 | Chỉ hiện tiệm đang hoạt động và mẫu đã đăng | Giữ |
| 5.3 | Địa chỉ và số điện thoại tiệm công khai | Giữ |
| 5.4 | Chủ tiệm và nhân viên thêm, sửa, đăng, ẩn mẫu bánh. Không xóa hẳn | Mới |
| 5.5 | Không duyệt mẫu trước khi hiện. Admin ẩn được mẫu vi phạm, có lý do | Mới |
| 5.6 | Mẫu bắt buộc có tên và ít nhất một ảnh; trường khác tùy chọn. Nếu phần ảnh chưa xong thì tạm cho đăng không ảnh | Mới |
| 5.7 | Hiện "Giá tham khảo từ …"; để trống thì hiện "Liên hệ báo giá". Không nhận giá 0đ | Đổi |
| 5.8 | Danh sách dịp cố định do DeCakes quản lý; mỗi mẫu chọn một hoặc nhiều dịp | Mới |
| 5.9 | Tìm theo tên bánh, tên tiệm; lọc theo tỉnh/thành, dịp **và giá**, đều trong MVP | Mới |
| 5.9a | Khi lọc giá thì ẩn mẫu chưa có giá, kèm lựa chọn "Hiện cả mẫu chưa có giá". Ghi rõ là giá tham khảo | Mới |
| 5.10 | Mới nhất đứng trước. Không bán vị trí nổi bật | Đổi |
| 5.11 | Tiệm hết hạn gói: ẩn tiệm và mẫu khỏi danh sách, tìm kiếm; link cũ mở được kèm nhãn "Tạm thời không nhận yêu cầu". Tiệm bị đình chỉ: ẩn hẳn. Khác với tạm nghỉ (3.15) | Đổi |
| 5.12 | Chặn dữ liệu thử ở mọi bước, gồm chọn mẫu cảm hứng và gửi yêu cầu | Đổi |

## 6. Yêu cầu đặt bánh

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 6.1 | Bắt buộc tiêu đề, mô tả ý tưởng, ngân sách tối đa, ngày giờ nhận | Giữ |
| 6.2 | Sửa tự do khi còn nháp, khóa nội dung sau lần gửi đầu tiên | Giữ |
| 6.3 | Mỗi tiệm nhận một yêu cầu một lần. Gửi thêm tiệm khác được khi yêu cầu còn mở | Giữ |
| 6.4 | Khách nhập ít nhất một trong hai: số phần ăn hoặc kích thước | Đổi |
| 6.5 | Giờ nhận cách lúc gửi ít nhất 24 giờ, không quá 12 tháng | Đổi |
| 6.6 | Mỗi yêu cầu gửi tối đa 10 tiệm; mỗi khách tối đa 5 yêu cầu đang mở | Mới |
| 6.7 | Nút "Tạo bản sao" tạo bản nháp mới từ nội dung cũ | Mới |
| 6.8 | Khách hủy được khi chưa chọn báo giá, lý do tùy chọn. Tiệm thấy "Khách đã hủy" và không báo giá được nữa | Mới |
| 6.9 | Tự ghi nhận "Đã xem" khi tiệm mở chi tiết yêu cầu | Mới |
| 6.10 | Chủ tiệm và nhân viên từ chối được yêu cầu, bắt buộc lý do, khách xem được, không đổi lại. Đã báo giá thì phải rút trước | Mới |
| 6.11 | Quá ngày nhận mà chưa chốt: hiện "Đã quá hạn", không nhận báo giá mới, không tính vào giới hạn 6.6, cho tạo bản sao | Mới |
| 6.12 | Trước khi có đơn, tiệm chỉ thấy họ tên khách. Số điện thoại chỉ hiện sau khi tiệm xác nhận đơn. Hiện tiệm chưa thấy cả tên | Đổi |
| 6.13 | Tiệm không biết khách gửi cho tiệm nào khác và không thấy giá của nhau. Khách thấy đầy đủ | Giữ |

## 7. Báo giá

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 7.1 | Bắt buộc giá, hương vị, mô tả trang trí, kích thước hoặc số phần, giờ nhận dự kiến, hạn báo giá | Giữ |
| 7.2 | Được báo cao hơn ngân sách và đề xuất giờ khác; khách phải thấy rõ trước khi chọn | Giữ |
| 7.3 | Hạn báo giá không sau giờ nhận bánh | Giữ |
| 7.4 | Sửa báo giá tạo phiên bản mới; khách xem được bản cũ, chỉ chọn được bản mới nhất | Giữ |
| 7.5 | Rút được khi khách chưa chọn, sau đó báo giá lại được | Giữ |
| 7.6 | Mỗi tiệm một báo giá hiện hành cho mỗi yêu cầu. Gợi ý khác ghi trong ghi chú | Giữ |
| 7.7 | Giá trọn gói cho bánh và trang trí, đã gồm phụ thu, chưa gồm phí giao. Giá là số nguyên đồng | Đổi |
| 7.8 | Hạn báo giá gợi ý sẵn 48 giờ, tối thiểu 2 giờ, vẫn theo 7.3 | Đổi |
| 7.9 | Tiệm sửa khi khách đang xem: báo có cập nhật, hiện chỗ thay đổi, yêu cầu khách xác nhận lại. Server đã chặn chọn bản cũ | Mới |
| 7.10 | Rút báo giá bắt buộc lý do ngắn, khách xem được | Đổi |
| 7.11 | So sánh báo giá cạnh nhau, sắp theo giá hoặc giờ nhận, có nhãn "Vượt ngân sách", "Khác giờ yêu cầu", "Sắp hết hạn" | Mới |
| 7.12 | Thương lượng: khách gọi số công khai của tiệm, tiệm sửa báo giá trên web. Nút "Yêu cầu điều chỉnh" để sau MVP | Giữ |
| 7.13 | Tiệm không được chọn thấy "Khách đã chọn tiệm khác", không thấy tên tiệm hay giá được chọn | Mới |
| 7.14 | Yêu cầu quá ngày nhận nhưng báo giá còn hạn thì khách vẫn chọn được. 6.11 chỉ chặn báo giá mới | Giữ |

## 8. Đơn hàng, bàn giao, hủy

| Từ trạng thái | Sang | Ai | Điều kiện |
| --- | --- | --- | --- |
| Chờ xác nhận | Đã xác nhận | Tiệm | Chưa tới giờ nhận, tiệm không bị đình chỉ |
| Chờ xác nhận | Tiệm từ chối | Tiệm | Bắt buộc lý do |
| Chờ xác nhận | Đã hủy | Khách | Lý do tùy chọn |
| Đã xác nhận | Sẵn sàng | Tiệm | |
| Đã xác nhận, Sẵn sàng | Đã giao cho khách | Tiệm | |
| Đã xác nhận, Sẵn sàng | Đã hủy | Tiệm | Bắt buộc loại lý do và chi tiết (8.8) |
| Đã xác nhận, Sẵn sàng | Đã hủy | Khách | Chỉ khi quá giờ nhận 24 giờ (8.14) |

Tiệm từ chối, Đã giao và Đã hủy là trạng thái kết thúc. Khi hai thao tác xảy ra cùng lúc, chỉ một thao tác có hiệu lực.

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 8.1 | Khi khách chọn, đơn chốt toàn bộ giá, nội dung và giờ nhận của báo giá | Giữ |
| 8.2 | Chủ tiệm và nhân viên xác nhận/từ chối được; từ chối bắt buộc lý do | Giữ |
| 8.3 | Quá giờ nhận thì không xác nhận được, vẫn từ chối được | Giữ |
| 8.4 | Khi chọn báo giá, khách xác nhận tên người nhận và số điện thoại, lưu vào đơn. Tiệm thấy số điện thoại sau khi xác nhận đơn | Mới |
| 8.5 | Tiệm nên xác nhận trong 24 giờ. Quá hạn thì nhắc tiệm và báo khách, không tự hủy đơn | Mới |
| 8.6 | Khách hủy được bất cứ lúc nào khi đơn chờ xác nhận | Mới |
| 8.7 | Sau khi tiệm xác nhận, khách không tự hủy mà liên hệ tiệm. Ngoại lệ duy nhất là 8.14 | Mới |
| 8.8 | Tiệm hủy đơn với lý do: khách yêu cầu hủy; tiệm không thực hiện được; khách không nhận bánh (chỉ sau giờ nhận). Lưu ai hủy, lúc nào. Admin xem được tiệm nào hay hủy | Mới |
| 8.9 | Không sửa đơn sau khi xác nhận. Đổi nhỏ thì tự thỏa thuận; đổi lớn thì hủy và tạo bản sao yêu cầu | Giữ |
| 8.10 | Tiệm đánh dấu "Sẵn sàng" rồi "Đã giao cho khách", được bỏ qua "Sẵn sàng". Khách không cần xác nhận | Mới |
| 8.11 | Có hộp xác nhận trước khi đánh dấu, không hoàn tác | Mới |
| 8.12 | Tiệm hết hạn hoặc bị đình chỉ vẫn đánh dấu tiến trình và hủy được đơn đã xác nhận | Mới |
| 8.13 | Tiền bánh và đặt cọc do hai bên tự xử lý. Trang đơn ghi rõ "DeCakes không thu hộ, không giữ tiền và không hoàn tiền bánh" | Mới |
| 8.14 | Quá giờ nhận 24 giờ mà tiệm chưa đánh dấu đã giao hoặc hủy, khách được bấm "Tiệm không giao bánh" để chuyển đơn sang Đã hủy. Admin thấy trường hợp này để xử lý tiệm | Mới |

## 9. Quản trị

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 9.1 | Tổng quan: số người dùng, tiệm, yêu cầu, đơn theo trạng thái; hồ sơ chờ duyệt; tiệm sắp hết hạn; phí gói đã thu | Mới |
| 9.2 | Tra cứu người dùng, tiệm, lịch sử gói và thanh toán. Yêu cầu, báo giá, đơn chỉ đọc | Mới |
| 9.3 | Khóa/mở tài khoản khách và người của tiệm, bắt buộc lý do. Mất quyền ngay, đơn không tự hủy. Khóa chủ tiệm thì hỏi admin có đình chỉ tiệm không | Mới |
| 9.4 | Đình chỉ/mở lại tiệm, bắt buộc lý do, chủ tiệm xem được lý do | Mới |
| 9.5 | Admin sửa giá gói trên web, có hộp xác nhận và lịch sử giá. Mức giá đầu tiên áp dụng ngay; tăng giá phải chọn ngày cách ít nhất 30 ngày; giảm giá áp dụng ngay được | Mới |
| 9.6 | Các thao tác khác: tặng ngày (4.11), mở lại hồ sơ (3.10), duyệt đổi tên và tỉnh/thành (3.9), ẩn mẫu (5.5), quản lý dịp (5.8) | Mới |
| 9.7 | Admin không báo giá thay tiệm, không xác nhận/hủy/sửa đơn, không đổi vai trò, không đặt mật khẩu cho người khác, không đăng nhập thay | Giữ |
| 9.8 | Mọi thao tác thay đổi đều ghi nhật ký: ai, lúc nào, với ai, lý do. Không sửa hay xóa được trên web | Mới |
| 9.9 | Một loại admin, ngang quyền. Tạo hoặc khóa admin bằng công cụ vận hành (hiện mới có công cụ tạo) | Mới |
| 9.10 | Admin phải xác minh email mới được thao tác. Xác thực hai lớp phải có trước khi ra mắt thật | Mới |
| 9.11 | Khiếu nại qua email hỗ trợ ở chân trang và trang đơn. Nút "Báo cáo" để sau | Mới |

## 10. Ảnh và lưu trữ

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 10.1 | Ảnh mẫu bánh tối đa 5/mẫu; ảnh tham khảo tối đa 5/yêu cầu; ảnh thiết kế 1/báo giá, tùy chọn; logo tiệm 1, tùy chọn | Mới |
| 10.2 | JPG, PNG, WebP, tối đa 10 MB. Tự thu nhỏ và xóa thông tin vị trí chụp | Mới |
| 10.3 | Ảnh mẫu và logo công khai. Ảnh tham khảo: khách và các tiệm nhận yêu cầu. Ảnh thiết kế: khách và tiệm gửi báo giá đó. Admin xem được khi hỗ trợ | Mới |
| 10.4 | Ảnh trong đơn đã chốt không bị thay hay mất khi ảnh gốc đổi | Mới |
| 10.5 | Dùng lưu trữ đám mây tương thích S3, không lưu trong MySQL hay trên máy chủ. Nhà cung cấp chưa chọn | Mới |
| 10.6 | Người tải cam kết có quyền sử dụng ảnh. Admin ẩn được ảnh vi phạm | Mới |
| 10.7 | AI tạo ảnh | Sau |

## 11. Thông báo và liên hệ

| # | Quyết định | Nhãn |
| --- | --- | --- |
| 11.1 | Chuông thông báo trên web và email cho việc quan trọng. Zalo, SMS để sau | Mới |
| 11.2 | Email theo bảng dưới; mọi việc trong bảng cũng hiện ở chuông | Mới |
| 11.3 | Chỉ hiện trên web: tiệm đã xem, tiệm từ chối yêu cầu, tiệm rút báo giá, khách hủy yêu cầu, khách chọn tiệm khác | Mới |
| 11.4 | Email không ghi số điện thoại hay địa chỉ khách, chỉ có tóm tắt và link | Mới |
| 11.5 | Gửi email lỗi không làm hỏng thao tác chính | Mới |
| 11.6 | Chủ tiệm và mọi nhân viên đều nhận. Mỗi người tự tắt được email; chuông luôn có | Mới |
| 11.7 | Không có chat trong MVP | Sau |

| Người nhận | Gửi email khi |
| --- | --- |
| Khách | Có báo giá mới hoặc được sửa; tiệm xác nhận, từ chối, hủy đơn; bánh sẵn sàng; tiệm chưa xác nhận sau 24 giờ |
| Tiệm | Có yêu cầu mới; khách chọn báo giá; khách hủy đơn; đơn chờ xác nhận quá 24 giờ |
| Chủ tiệm | Kết quả duyệt hồ sơ; gói sắp hết hạn (7 ngày, 1 ngày), đã hết hạn; thanh toán thành công; bị đình chỉ; thay đổi giá gói |
| Admin | Có hồ sơ chờ duyệt |

## 12. Thứ tự triển khai

**Trước đợt 1:** commit phần code đang dở ở BE và FE để có mốc an toàn. Cần người dùng cho phép riêng.

| Đợt | Nội dung | Quyết định chính |
| --- | --- | --- |
| 1. Hoàn thiện luồng chính | Quy tắc mới của yêu cầu và báo giá; đã xem, từ chối, hủy, bản sao; liên hệ khi đặt; sẵn sàng, đã giao | 1.6a, 2.7, chủ đề 6, 7, 8 |
| 2. Tiệm, nhân viên, tài khoản | Tỉnh/thành, link bán hàng, sửa hồ sơ, tạm nghỉ; mời nhân viên; thông tin cá nhân, đổi mật khẩu, phiên | 1.10a, 2.6, 2.8, chủ đề 3 |
| 3. Mẫu bánh, ảnh, tìm kiếm | Tải ảnh, đăng mẫu, dịp, tìm và lọc, ẩn tiệm hết hạn | Chủ đề 5, 10 |
| 4. Quản trị | Tổng quan, tra cứu, khóa, đình chỉ, tặng ngày, sửa giá, nhật ký | 3.9, 3.10, 4.11, chủ đề 9 |
| 5. Thông báo | Chuông, email, phần chạy nền để nhắc hạn | 4.9, 8.5, chủ đề 11 |
| 6. Thu phí thật và ra mắt | payOS thật, xác thực hai lớp cho admin, rà pháp lý, kiểm thử toàn luồng | Chủ đề 4, 9.10 |

**Ràng buộc:** chưa duyệt tiệm thật đầu tiên trước khi xong đợt 4. Dùng thử 30 ngày tính ngay từ lúc duyệt, nên khi đó phải có cách tặng thêm ngày hoặc thu phí.

Phần 3.9 và 3.10 cần cả giao diện của tiệm lẫn admin; khi lập kế hoạch đợt 2 và 4 cần tách rõ.

## 13. Các điểm còn để ngỏ

**Người dùng chuẩn bị:**

| Việc | Cần trước |
| --- | --- |
| Nhà cung cấp lưu ảnh (10.5) | Đợt 3 |
| Địa chỉ email hỗ trợ (9.11) | Đợt 4 |
| Tên miền cho web, email, payOS; tài khoản Resend | Đợt 5 |
| Tài khoản payOS đã xác thực | Đợt 6 |

**Hỏi chuyên môn trước khi ra mắt:**

- Nghĩa vụ xuất hóa đơn phí gói (4.15).
- Bảo vệ và xóa dữ liệu cá nhân (2.10).
- Giấy tờ kinh doanh, an toàn thực phẩm mà sàn phải thu thập (3.8).

**Làm rõ khi thiết kế từng đợt:** danh sách tỉnh/thành chuẩn, danh sách dịp ban đầu, thời hạn lưu ảnh, thời hạn lưu thông báo và nhật ký.

## 14. Ảnh hưởng kỹ thuật cần lưu ý

Đây là ghi nhận sơ bộ khi đối chiếu schema, chưa phải thiết kế. Thay đổi database làm bằng migration mới, kiểm thử trên MySQL local trước; áp dụng lên Aiven là phạm vi riêng cần duyệt.

- **Đơn:** `orders` chưa có cột lý do hủy, người hủy, bên hủy, thời điểm sẵn sàng, tên người nhận và số điện thoại.
- **Từ chối yêu cầu (6.10):** phải khóa cùng dòng dữ liệu với tạo báo giá để hai thao tác không vượt qua nhau.
- **Tặng ngày (4.11):** `bakery_subscription_periods.period_kind` chỉ nhận `trial` và `paid`.
- **Sửa giá (9.5):** backend chỉ có quyền đọc `subscription_plans`, cần cấp thêm quyền và chỗ lưu lịch sử giá.
- **Ảnh riêng tư (10.3, 10.4):** cần định danh file ổn định và cơ chế cấp quyền xem. Không dùng link tạm sẽ hết hạn làm bản chốt của đơn. Schema chưa có loại ảnh logo.
- **Nhắc theo giờ (4.9, 8.5):** backend chưa có phần chạy nền.

## 15. Đối chiếu mã quyết định cũ

| Mã cũ | Quyết định mới |
| --- | --- |
| D-02, D-03 (BR-04) | 7.2 |
| D-04 (BR-01) | 7.3, 8.3 |
| D-05 (BR-02) | 8.5, 8.6 |
| D-06 (BR-06) | 6.8, 8.6–8.8, 8.14 |
| D-07 | 8.10 |
| D-08 (BR-07) | 6.9, 6.10 |
| D-09 (BR-08) | Chủ đề 10; nhà cung cấp còn mở |
| D-10 (BR-03) | 5.12 |
| BR-05 | 3.1 |
| A-03, A-04, A-05 | 3.1–3.13 |
| S-02, S-03, S-04 | 5.11; 3.11 và 4.3; 4.2 |
| P-02, P-03, P-04 | 4.1 và 4.8; 4.6, 4.9, 4.12; 4.13 |
