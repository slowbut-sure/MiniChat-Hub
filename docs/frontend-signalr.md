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

UI hiển thị Connecting, Connected, Reconnecting, Disconnected. Initial start chạy tối đa
5 lần: ngay lập tức rồi chờ 1/2/5/10 giây. Chỉ một vòng start được chạy; timer chờ được
hủy khi unmount/logout/token hết hạn. Connection từng thành công dùng automatic reconnect
0/2/10/30 giây. Hết lượt có nút Kết nối lại; không polling kết nối vô hạn.

Mỗi kết nối mới phải SubscribeRoom lại để backend kiểm tra membership hiện tại.
Epoch kết nối loại bỏ ack/error của invocation thuộc connection cũ; room hiện tại được
đọc khi xử lý queue, nên đổi phòng trong reconnect không subscribe lại phòng đã đóng.
Connected chỉ nói về transport; “Đang đồng bộ tin nhắn…” nói về REST synchronization.

## Snapshot và catch-up

Handler được cài trước SubscribeRoom. Lần đầu chỉ tải trang gần nhất **sau ack**;
event trong lúc subscribe/HTTP được merge ngay, không bị snapshot ghi đè. Snapshot trả
highWatermarkSequence H làm baseline (không có nghĩa đã tải hết lịch sử trước trang này).

Sau reconnect/subscribe ack, lấy afterSequence từ **watermark đã xác minh**, không lấy
sequence lớn nhất vừa nhận qua event hoặc response gửi. Trang đầu chốt H, các trang sau
dùng nextAfterSequence và cùng throughSequence=H. Tất cả được merge/sort/dedup; chỉ khi
hoàn tất mới nâng watermark tới H. Nếu trang giữa lỗi, giữ watermark cũ; retry có thể
đọc lại trang nhưng không hiện trùng. UI có nút Thử lại đồng bộ, không tự lặp vô hạn khi lỗi.

Event tới sau H hoặc có sequence cao hơn watermark kích hoạt catch-up để xác minh cả
khoảng còn trống; nhiều event trong cùng đợt được gộp vào vòng đang chạy. Trong HTTP,
event vẫn merge; nếu cuối đợt observed sequence còn lớn hơn watermark thì tải đợt tiếp.
Mỗi phòng có tối đa một vòng hợp lệ. Disconnect hủy HTTP; chuyển phòng/dispose hủy toàn bộ
và bỏ response muộn. History beforeSequence không thay watermark catch-up.

Không dùng timer polling liên tục. Nếu publish thất bại và không có event tiếp theo hay
reconnect, client chưa thể phát hiện tin bị thiếu ngay; mở lại phòng để đối soát. Backend
vẫn giới hạn một instance, có outbox nhưng chưa backplane. JWT hết hạn dọn session và mọi retry;
phải đăng nhập lại, không refresh token.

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
StrictMode, RoomAccessRevoked từ REST ngoài trang và socket đóng sau logout. Playwright giữ
trace/screenshot khi thất bại; chỉ dùng tài khoản test vì artifact có thể chứa credentials.
Unit tests kiểm tra event/REST hai thứ tự,
event trùng/đảo sequence/sai phòng, lease lifecycle và subscribe lại sau reconnect.
Suite browser còn ngắt mạng một context, gửi 55 tin qua API thật, nối lại và xác minh
toàn bộ tin xuất hiện không trùng. Unit tests thêm backoff hữu hạn, expiry khi offline,
event giữa subscribe/snapshot, catch-up nhiều trang với H cố định, lỗi giữa trang và
response muộn khi đổi phòng. Chưa tự động restart process backend trong suite browser;
connection mới được xử lý cùng đường reconnect/resubscribe, không dựa vào ConnectionId cũ.
