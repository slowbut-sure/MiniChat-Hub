# SignalR frontend — một connection trong tab/session

`@microsoft/signalr` stable 10.0.11 được pin trong package-lock. API builder/token và
reconnect theo [Microsoft JavaScript client](https://learn.microsoft.com/aspnet/core/signalr/javascript-client?view=aspnetcore-10.0).

ChatLayout sở hữu ChatConnection cho session hiện tại. Manager đăng ký MessageCreated,
RoomAccessRevoked và lifecycle handler trước start. React StrictMode setup/cleanup/setup
dùng lease đếm tham chiếu và microtask để tránh mở rồi tạo lại transport. Manager không
lưu token riêng; accessTokenFactory đọc session hiện tại và từ chối dùng session đã thay.
Một tab có một manager hoạt động; session mới chờ transport cũ stop. Không chia sẻ token
hay connection giữa các tab.

Logout/hết hạn session dừng connection ngay, tháo event handlers, xóa room/subscription
state và listeners. React unmount protected tree xóa lịch sử, draft, pending và danh sách
phòng; không có cache người dùng bên ngoài tree hoặc browser storage. Unmount layout
thật cũng dừng manager sau microtask. Kết nối không log payload, token hoặc URL.

Chỉ phòng đang mở được subscribe. Lệnh unsubscribe/subscribe đi qua một hàng đợi;
đổi phòng nhanh cập nhật desired room, gỡ group cũ trước khi thêm group mới. Lỗi cleanup
không rõ kết quả sẽ dừng transport, hiển thị Disconnected và cho phép kết nối lại.
HubResult từ backend được kiểm tra; lỗi quyền xử lý như thu hồi quyền. Backend vẫn quyết
định membership. RoomAccessRevoked chặn event phòng đó, làm mới sidebar và chuyển về
`/chat` nếu đang mở phòng, unmount toàn bộ dữ liệu phòng và hủy REST request còn chạy.

MessageCreated chỉ được chuyển tới phòng hiện tại. Component merge DTO server theo ID,
sort bằng BigInt sequence, không dùng thứ tự mạng. Event từ chính user đối soát pending
bằng clientMessageId; REST trả trước hoặc sau event đều chỉ có một hàng. Event trùng không
làm thay đổi thứ tự hay tạo pending mới. Không có Hub.SendMessage, gửi vẫn qua REST.

## Trạng thái và giới hạn

UI hiển thị Connecting, Connected, Reconnecting, Disconnected. Reconnect cơ bản chờ
0/2/10/30 giây; khi kết nối trở lại chỉ subscribe lại phòng hiện tại. Hết lượt hoặc
start ban đầu thất bại có nút Kết nối lại. Connected là transport hoạt động, không phải
cam kết lịch sử đã đồng bộ hoặc subscription đã được xác nhận.

**Chưa catch-up/buffer/synced watermark/polling**. Tin có thể bị bỏ lỡ trong khoảng mất
kết nối, giữa tải lịch sử và subscribe, hoặc khi backend commit nhưng publish thất bại.
Mở lại phòng để tải trang gần nhất; bước sau sẽ bổ sung đồng bộ đầy đủ. Không tuyên bố
reconnect khôi phục mọi tin. Backend vẫn giới hạn một instance, chưa có outbox/backplane.

## Chạy và kiểm tra

Vite proxy `/api` và `/hubs` (bao gồm WebSocket) về localhost:5080; cấu hình proxy kiểm
thử bằng API_PROXY_TARGET. Nếu đặt VITE_API_BASE_URL thì REST và Hub cùng dùng origin đó;
cần CORS/origin và HTTPS phù hợp. Production reverse proxy phải forward `/hubs` và WebSocket.

```powershell
# Trong frontend
npm ci
npm run lint
npm run typecheck
npm test
npm run build
npm exec playwright -- install chromium
# Từ repository root; Docker đang chạy
./frontend/tests/run-live.ps1 -Browser
```

Playwright 1.64.1 dùng hai Chromium browser contexts, hai account thật và PostgreSQL cô lập.
Kiểm tra truyền tin hai chiều, một hàng mỗi tin, đổi phòng, một socket Hub/context trong
StrictMode, RoomAccessRevoked từ REST ngoài trang và socket đóng sau logout. Không bật
trace/video/screenshot có thể chứa credentials. Unit tests kiểm tra event/REST hai thứ tự,
event trùng/đảo sequence/sai phòng, lease lifecycle và subscribe lại sau reconnect.
