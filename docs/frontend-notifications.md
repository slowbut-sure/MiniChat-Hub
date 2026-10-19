# Notification UI

Chuông trong ChatLayout dùng REST và SignalR thật của session hiện tại. Đăng nhập tải
20 notification đầu và unread-count. Badge chỉ dùng số từ endpoint count, không cộng/trừ
dựa vào event. Mở panel có loading/empty/error, làm mới, tải thêm, đọc một và đọc tất cả.
Submit mutation được khóa khi đang chạy; nội dung preview render như text.

## Đồng bộ

- Handler NotificationCreated/NotificationRead được đăng ký một lần trong manager trước start.
- UI đăng ký listeners rồi tải REST; khi transport Connected (kể cả reconnect) tải lại.
- Cache dedupe theo notification ID. Event created merge metadata, không xóa preview đã
  có bằng null; REST mới quyết định preview, RoomAccessRevoked xóa preview phòng ngay.
- Event và mutation thành công tăng version invalidation. Nếu response list/count thuộc
  version cũ thì bỏ và đọc lại. Các invalidation trong cùng request được gộp, không có
  hai vòng refresh song song hoặc timer polling.
- Read một item giữ readAtUtc đơn điệu theo ID, kể cả read tới trước created hoặc response
  cũ. Read-all id=null chỉ invalidates; không đánh dấu nhầm notification mới đến đã đọc.
- Refresh/reconnect tải lại từ đầu đủ số trang đang xem, rồi unread count để đối soát.
  List/count là hai snapshot server khác nhau; event xen giữa sẽ buộc đối soát lại. Nếu
  event bị mất im lặng thì dùng nút làm mới hoặc reconnect, không cam kết badge luôn tức thời.
- Logout/unmount hủy HTTP, tháo listeners và bỏ cache/read-state. Không localStorage,
  sessionStorage, browser push hoặc xin quyền hệ điều hành.

## Mở phòng và định vị tin

Click notification kiểm tra GET room theo membership hiện tại trước khi điều hướng.
403/404 hiển thị thông báo không còn quyền/phòng không tồn tại. Notification có preview
null vẫn có thể click để kiểm tra lại quyền (ví dụ vừa được thêm lại vào phòng).

Sau khi có quyền, mark-read và chuyển tới `/chat/rooms/{roomId}?messageId={messageId}`.
Room API và message API tiếp tục kiểm tra quyền. Giao diện tải trang gần nhất rồi các
trang beforeSequence tới khi tìm được message ID, highlight/focus và cuộn tới tin.
Đổi phòng hoặc notification khác hủy tìm kiếm cũ; bấm lại cùng notification định vị lại.
Có trạng thái đang tìm/lỗi/không tìm thấy. Vì API hiện chưa có lookup message theo ID,
notification rất cũ có thể cần nhiều request; không giả lập hoặc đoán sequence.

## Kiểm thử

```powershell
# frontend
npm run lint
npm run typecheck
npm test
npm run build
# root, Docker và Chromium Playwright đã cài
./frontend/tests/run-live.ps1 -Browser
```

Unit/component tests: created, duplicate, race snapshot, read/read-all, tab khác read,
refresh reconnect, cursor pages, quyền phòng và tìm tin cũ. Auth/room tests mock riêng
NotificationBell để giữ phạm vi các test đó; notification có suite và browser test riêng.
Playwright dùng hai browser contexts đăng nhập cùng recipient, sender qua API thật:
badge, multi-tab read/read-all, reconnect sau mất event, mở tin ngoài 50 tin gần nhất,
và từ chối mở phòng sau leave. Không có mock trong runtime.
