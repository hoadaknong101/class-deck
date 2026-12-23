# Kế hoạch

## Cách làm

Bốn đợt, mỗi đợt một PR. Đợt A và B có ích ngay, C và D làm dần.

| Đợt | Nội dung | Yêu cầu | Người dùng thấy gì |
| --- | --- | --- | --- |
| A | Test chặn lỗi mới, kiểu dùng chung còn thiếu | FR-001 đến FR-014, FR-044, FR-048 | không đổi |
| B | Sửa chữ khó đọc, cố định màu nhấn | FR-010, FR-011, FR-013 | giao diện tối đọc được khi coi thi |
| C | Gom kiểu trùng, nhãn trạng thái, hộp hỏi | FR-002, FR-020, FR-022, FR-041, FR-045 | màn hình đồng đều |
| D | Câu chữ | FR-050 đến FR-054 | từ dùng thống nhất |

Đợt A nên xong trước đợt A của 001, để màn hình Giao bài mới dùng luôn kiểu chung. Không bắt buộc: 001 T014 vẫn tự thêm được bút, và T002 bỏ qua phần đã có.

## Test chặn lỗi mới

`tests/QLPM.Tests/UiStyleTests.cs` đọc file `.xaml` và `.cs` như văn bản, nên chạy được trên Linux. Code cũ đang vi phạm nhiều nên test dùng số nợ: một bảng ghi mỗi file còn bao nhiêu lỗi. File vượt số nợ thì đỏ. File giảm nợ mà bảng chưa hạ thì cũng đỏ, để số nợ chỉ có thể đi xuống. File không có trong bảng thì số nợ là 0.

Không dùng test này để thay việc xem ảnh chụp.

## Đối chiếu constitution

| Nguyên tắc | Kết quả |
| --- | --- |
| I. Đặc tả có trước | Đạt. Bốn điều chưa chốt ghi `[CẦN LÀM RÕ]` |
| II đến V | Không đụng tới |
| VI. Giao diện thống nhất | Chi tiết hóa nguyên tắc này. Riêng máy HS chỉ có giao diện sáng thì chưa đạt, xem LR-4 |
| VII. Luật ở Core | Không có luật nghiệp vụ. Đợt C bỏ `Brush` khỏi lớp dữ liệu của màn hình |
| VIII. Báo đúng | PR ghi rõ ảnh chụp ở giao diện nào, cỡ nào |

Đề nghị sửa constitution, chờ Andy đồng ý: thêm vào nguyên tắc VI câu "Chi tiết ở `specs/002-giao-dien`", và giới hạn yêu cầu sáng, tối cho Console nếu LR-4 chọn như đề xuất. Đặc tả này chưa sửa file đó.

## Rủi ro

- Kiểu mới trong `App.xaml` trùng tên với kiểu ở trang thì kiểu ở trang thắng, nên đợt A không làm đổi màn hình cũ. Khi xóa kiểu ở trang (đợt C), khoảng cách có thể xê dịch vài px: phải chụp trước và sau.
- Cố định màu nhấn làm giáo viên đã quen màu Windows thấy khác.
