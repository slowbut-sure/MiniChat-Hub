# Typing indicator

Typing là trạng thái tạm thời của một backend instance, không lưu database và không replay/catch-up.

| Contract | Nội dung |
| --- | --- |
| Hub `SetTyping(roomId, isTyping)` | UUID phòng và boolean; trả envelope `SubscriptionResult` như SubscribeRoom |
| Event `UserTypingChanged` | `roomId`, `userId`, `username`, `isTyping`, `expiresInMilliseconds`, `revision` (decimal string) |

Server lấy userId từ authenticated context, username từ Identity. Connection phải đang subscribe và user vẫn là RoomMember. Kiểm tra/cập nhật dùng cùng gate với subscribe và REST leave. Không nhận userId hoặc tên group từ client. Event phát tới group phòng do server xây dựng.

Mỗi connection có token bucket burst 4, refill 2 lần/giây, dùng cho cả true/false. Vượt giới hạn trả `typing_rate_limited` trước khi truy cập database; chưa subscribe trả `subscription_required`. Limiter được xóa khi disconnect. Đây là giới hạn mỗi connection, không phải biện pháp chống user cố ý mở nhiều connection.

Mỗi cặp connection/phòng có lease 5 giây. Tổng hợp theo user/phòng: còn bất kỳ lease chưa hết hạn thì user vẫn đang gõ. Dừng một tab hoặc disconnect không tắt tab khác. Unsubscribe, revoke membership và disconnect xóa lease tương ứng rồi phát trạng thái tổng hợp. Thời gian còn lại lấy từ lease dài nhất, không gia hạn lease tab khác. Lease hết hạn bị bỏ qua khi tính tổng hợp và dọn ở cập nhật kế tiếp; client tự hết hạn bằng timer, server không cần timer broadcast false. Không có timer polling HTTP.

`revision` tăng theo thứ tự cập nhật dưới gate, dùng để bỏ event trùng/đến trễ. Client dùng thời lượng còn lại thay vì phụ thuộc đồng hồ client giống server; thời lượng được chặn tối đa 5 giây. Độ trễ vận chuyển có thể làm indicator tồn tại thêm thời gian trễ. Reconnect xóa toàn bộ typing/revision cũ, nên backend restart có thể bắt đầu lại counter.

Frontend gửi true ở lần nhập đầu và tối đa mỗi giây khi tiếp tục nhập; debounce false sau 1,5 giây không nhập hoặc khi xóa hết nội dung. Send/true/false được tuần tự hóa, lỗi bị cô lập khỏi REST gửi tin. Gửi tin dừng typing; đổi phòng/unmount dùng unsubscribe để cleanup server, logout/disconnect dùng cleanup connection. Mất mạng có thể khiến server chưa nhận disconnect ngay; lease bảo đảm indicator tự biến mất. Không tự khôi phục typing từ draft sau reconnect: chỉ thao tác nhập mới kích hoạt lại. Không hiển thị user hiện tại, kể cả typing từ tab khác của chính user.

Phát typing thất bại được log chỉ loại exception; không làm rời phòng hoặc gửi tin thất bại. Đây là tín hiệu best-effort: event có thể mất, indicator có thể tạm thiếu hoặc tồn tại tới timeout. Không tuyên bố giao nhận được đảm bảo. Nhiều backend instance cần registry, limiter, thứ tự event và tổng hợp lease dùng chung; thêm SignalR backplane riêng không đủ.

## Kiểm tra

- Backend integration: outsider/member chưa subscribe bị từ chối; nhiều tab, disconnect và rời phòng thu hồi typing.
- Lease tests dùng thời gian xác định: hết hạn, tổng hợp tab, revision, rate limit/refill.
- Frontend fake timers: throttle/debounce, timeout, event trùng/cũ, self/khác phòng, disconnect, dispose và lỗi gửi typing.
- Thử thủ công với hai tài khoản: cùng join/mở phòng, gõ liên tục rồi dừng; mở thêm tab cùng tài khoản người gõ, đóng một tab và kiểm tra tab còn lại vẫn hiển thị. Gửi tin/đổi phòng/logout phải dừng indicator; tắt mạng thì indicator hết hạn trong khoảng 5 giây sau event cuối.
