# Quyền truy cập

JWT xác định caller; không nhận sender/owner/recipient tùy ý từ request để quyết định quyền. Owner đồng thời là thành viên, không có role admin toàn hệ thống trong bản đầu.

| Hành động | Chưa đăng nhập | User ngoài phòng | Thành viên | Owner |
| --- | --- | --- | --- | --- |
| Đăng ký / đăng nhập | Có | Có | Có | Có |
| Xem tài khoản hiện tại | Không | Chỉ của mình | Chỉ của mình | Chỉ của mình |
| Tạo phòng | Không | Có | Có | Có |
| Xem danh sách/metadata public | Không | Có | Có | Có |
| Xem metadata private | Không | Không | Có | Có |
| Tự tham gia public | Không | Có | Idempotent | Idempotent |
| Tự tham gia private | Không | Không | Không | Không |
| Thêm user bằng username vào private | Không | Không | Không | Có |
| Xem các phòng mình tham gia | Không | Có | Có | Có |
| Đọc lịch sử / đồng bộ tin | Không | Không | Có | Có |
| Gửi tin | Không | Không | Có | Có |
| SubscribeRoom | Không | Không | Có | Có |
| UnsubscribeRoom | Không | Dọn subscription của chính connection | Có | Có |
| Rời phòng trong database | Không | No-op theo quy tắc bên dưới | Có | Không |
| Đọc/đánh dấu notification | Không | Chỉ notification của mình | Chỉ notification của mình | Chỉ notification của mình |

Không có API remove member, chuyển owner hoặc xem danh sách người dùng toàn hệ thống. Thêm thành viên vào public qua API dành cho owner không được hỗ trợ; user tự join public.

## Quy tắc trả lỗi và tránh lộ thông tin

- JWT thiếu/không hợp lệ/hết hạn: REST `401`, Hub không được kết nối hoặc bị đóng khi hết hạn.
- Room không tồn tại hoặc là private mà caller không phải thành viên: `404 room_not_found`, áp dụng cả join/send/subscribe. Không phân biệt hai trường hợp cho caller.
- Phòng public có thật nhưng caller chưa là thành viên khi đọc/gửi/subscribe: `403 membership_required`.
- Thành viên private nhưng không phải owner khi thêm người: `403 owner_required`. Owner gọi add-user trên public: `409 private_room_required`.
- Owner rời phòng: `409 owner_cannot_leave`; không xóa membership.
- Join public hoặc owner thêm user đã là thành viên: thành công no-op. Kiểm tra quyền owner/visibility trước khi lookup username; chỉ owner hợp lệ mới nhận `404 user_not_found` nếu không tìm thấy user.
- Leave của non-member: `204` no-op, kể cả room không tồn tại/private, không trả metadata; vẫn cleanup subscription của chính user nếu còn. Với owner thực sự thì áp dụng lỗi ở trên. Điều này giúp retry sau khi membership đã bị xóa.
- Notification không tồn tại hoặc thuộc người khác: `404 notification_not_found`. Query luôn lọc theo recipient caller.
- Notification của mình vẫn được xem/đánh dấu sau khi rời phòng; DTO không có content hoặc tên phòng. Muốn mở message phải kiểm tra membership hiện tại riêng.

## Membership và subscription

`RoomMember` tồn tại lâu dài trong PostgreSQL, quyết định quyền. Join/add tạo membership, leave xóa membership. Thành viên mới được đọc toàn bộ lịch sử phòng, kể cả trước lúc tham gia. Tin cũ của người rời phòng vẫn tồn tại.

`SubscribeRoom(roomId)` chỉ thêm connection hiện tại vào group sau khi kiểm tra membership database. Không tạo membership. `UnsubscribeRoom(roomId)` chỉ gỡ connection hiện tại khỏi group, không xóa membership; không cần còn là member để cleanup. Owner được unsubscribe bình thường.

Một user có thể mở nhiều tab/connection. Leave phải gỡ toàn bộ subscription phòng của user trên instance hiện tại. Mỗi lần REST hoặc subscribe đều kiểm tra quyền hiện tại; không tin room ID, sender ID hoặc cached membership phía client. Reconnect có connection mới và phải subscribe lại. Xem cơ chế tránh race trong [kiến trúc](architecture.md).

## Ma trận kiểm thử dự kiến

Kiểm tra mọi endpoint/Hub với anonymous, non-member public, non-member private, member, owner; kiểm tra user khác đọc notification; username khác hoa thường; owner không rời được; unsubscribe không làm mất membership; leave từ một tab làm mất subscription ở tab khác; JWT hết hạn đóng Hub; event in-flight không khôi phục phòng đã rời trên UI.
