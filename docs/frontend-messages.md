# Giao diện tin nhắn REST

Mở phòng tải 50 tin gần nhất. “Tải tin cũ hơn” gửi `beforeSequence` từ
`nextBeforeSequence` của backend. Tin sắp tăng dần bằng BigInt từ sequence dạng
chuỗi, gộp theo server ID để các trang giao nhau và response retry không tạo hàng trùng.
Mỗi hàng đã lưu dùng sender, thời gian và nội dung từ DTO server; thời gian hiển thị
theo múi giờ thiết bị, thuộc tính `datetime` giữ UTC. Nội dung render như text và giữ xuống dòng.

Composer chặn whitespace-only, hơn 2.000 UTF-16 code units và ký tự null.
Enter gửi, Shift+Enter xuống dòng; composition/isComposing/keyCode 229 ngăn Enter
gửi khi đang nhập IME. Mỗi lần gửi mới tạo UUID; xóa draft đồng bộ để tránh hai
submit liền nhau sinh hai ý định. Người dùng có thể soạn tin tiếp theo khi đang gửi.

Tin đang gửi/thất bại là hàng tạm riêng, không giả id/sequence/timestamp của server.
“Thử gửi lại” giữ nguyên content (kể cả whitespace) và clientMessageId; không tự retry.
Lỗi mạng chỉ có nghĩa chưa xác nhận, vì server có thể đã commit. Response thành công
thay hàng tạm bằng DTO chính thức; lịch sử đã chứa cùng sender/clientMessageId cũng
ẩn hàng tạm tương ứng. Không sửa payload của một ý định thất bại.

Mỗi phòng có component riêng và AbortController. Rời component hủy request và kiểm tra
signal trước cập nhật state, kể cả nếu transport vẫn trả response muộn. Hủy POST không
có nghĩa server rollback. Draft/hàng thất bại hiện nằm trong component memory: đổi
phòng hoặc reload sẽ mất hàng tạm, nhưng tin đã lưu vẫn xuất hiện khi tải lịch sử lại.
Không lưu chat/token vào browser storage hoặc log.

Tải tin cũ giữ offset của hàng đang nhìn thấy, không dựa vào chiều cao toàn trang.
Tin gửi mới tự cuộn khi cách đáy không quá 80px; nếu đang đọc phía trên thì giữ vị trí
và hiện “Có tin mới · Xuống cuối”. Nút này chỉ phản ánh cập nhật REST trong giao diện;
không phải unread count trên server. Đã có [SignalR frontend](frontend-signalr.md) cho
tin từ người khác trong phòng đang mở và catch-up nhiều trang sau mất kết nối; không polling liên tục.

## Kiểm tra và chạy thử

Khởi động backend theo README rồi `npm run dev` trong frontend. Đăng nhập, mở phòng,
gửi tin; dùng hai tài khoản để gửi và mở lại phòng kiểm tra lịch sử.

Trong frontend: `npm run lint`, `npm run typecheck`, `npm test`, `npm run build`.
Tests gồm mất response/retry giữ key, response phòng cũ, merge và Int64, IME/Enter,
whitespace, text escaping, chỉ báo tin mới và giữ vị trí khi prepend.
Các phép đo cuộn ở jsdom được mô phỏng; chưa có Playwright xác minh layout trên browser thật.

Từ root chạy `./frontend/tests/run-live.ps1` để kiểm thử UI React qua HTTP thật trên
PostgreSQL cô lập. Suite hai tài khoản gồm owner gửi, member mở phòng đọc lịch sử,
gửi trả lời và mất quyền gửi sau leave. Không thay backend bằng mock trong ứng dụng.
