# Presence trong phòng

Một user online trong phòng khi registry còn ít nhất một connection hoạt động có subscription đã xác nhận trong phòng đó. Đăng nhập, RoomMember trong database hoặc mở trang nhưng chưa subscribe không tự tạo presence. Một user nhiều tab xuất hiện một lần; tab cuối unsubscribe/disconnect mới phát offline. Unsubscribe không xóa membership.

| Event | Recipient | DTO JSON |
| --- | --- | --- |
| `RoomPresenceSnapshot` | Connection vừa SubscribeRoom thành công, kể cả gọi lặp | `{ roomId, users: [{ userId, username }], revision }` |
| `RoomPresenceChanged` | Các connection còn subscribe và có quyền trong phòng | `{ roomId, user: { userId, username }, isOnline, revision }` |

`revision` là decimal string tăng trong registry của instance. Snapshot và thay đổi presence được tạo/phát dưới cùng gate với subscribe, unsubscribe, disconnect và REST leave. Snapshot bao gồm chính user vừa subscribe. Delta chỉ phát khi user chuyển offline → online hoặc online → offline, không phát cho từng tab. Username lấy từ Identity khi connection được xác thực, không nhận từ client.

Registry phân biệt `Rooms` dùng để theo dõi cleanup SignalR group với `ActiveRooms` là subscription đã xác nhận và còn quyền. Presence được tính trực tiếp từ `ActiveRooms`, không lưu thuộc tính Hub, bảng database hoặc một nguồn presence riêng. Khi revoke membership, loại tất cả tab khỏi `ActiveRooms` trước khi phát event và cleanup group. Event presence gửi tới danh sách connection được chọn từ registry, tránh gửi cho tab đã bị revoke dù thao tác remove SignalR group thất bại. Không có API liệt kê toàn bộ user online.

Frontend cài handler trước subscribe, lấy snapshot làm baseline và áp dụng delta mới hơn theo revision. Khi disconnect, đổi phòng, revoke hoặc logout, xóa trạng thái hiển thị cũ. Reconnect subscribe lại và nhận snapshot mới, kể cả khi server restart và revision bắt đầu lại. Không suy ra offline từ việc thiếu hoạt động chat/typing, không polling HTTP.

Snapshot lỗi làm subscribe thất bại và yêu cầu abort connection. Delta lỗi được log an toàn (chỉ loại exception); server yêu cầu abort các connection nhận để reconnect lấy snapshot, không cam kết abort/giao nhận tức thời. Không có outbox hoặc lịch sử presence. Event đã enqueue cũng không đảm bảo client đã xử lý; snapshot sau subscribe/reconnect là cơ chế dựng lại trạng thái.

## Giới hạn

- Mất mạng/máy tắt đột ngột: offline chỉ được phát hiện khi SignalR nhận disconnect hoặc hết timeout kết nối, **không bảo đảm tức thời**. Trong khoảng đó registry có thể còn coi connection hoạt động.
- Restart xóa toàn bộ registry; presence được dựng lại từ connection mới và subscription mới. Không khôi phục connection cũ từ database.
- Một backend instance. Chạy nhiều instance cần cơ chế registry/aggregation và điều phối event chung; chỉ thêm backplane không làm dữ liệu presence hiện tại trở thành toàn cục.
- Gate chung ưu tiên tính đúng ở quy mô bản đầu. Việc gửi event có timeout nhưng vẫn có thể làm chậm thao tác khác trong thời gian giữ gate.

## Kiểm tra

Integration tests dùng PostgreSQL thật và SignalR TestServer: snapshot sau subscribe, user chưa có quyền không nhận presence, hai tab chỉ một user, đóng tab đầu không offline, unsubscribe tab cuối offline nhưng vẫn giữ membership, subscribe lặp không tạo transition trùng, disconnect tab cuối offline. Frontend tests kiểm tra snapshot/delta, revision, dedupe, khác phòng và reset sau reconnect/restart.

Chạy ứng dụng theo README, đăng nhập hai tài khoản cùng phòng và mở thêm tab cho một tài khoản (mỗi tab đăng nhập riêng vì token chỉ nằm trong memory). Quan sát dòng “Đang ở trong phòng”: đóng một tab không xóa user còn tab khác; chuyển phòng hoặc đóng tab cuối cập nhật danh sách. Thử mất mạng cần chờ timeout kết nối.
