# Kiểm thử real-time và end-to-end

## Backend qua network thật

`KestrelRealtimeTests` dùng `ApiFactory.UseKestrel(0)` (.NET 10) trước khi tạo client. OS cấp cổng động; HTTP client và .NET SignalR client kết nối tới địa chỉ Kestrel đó bằng TCP/WebSocket, có negotiate bình thường. Không dùng `factory.Server`, custom WebSocketFactory hoặc mock IHubContext trong suite này.

PostgresFixture tạo PostgreSQL Testcontainer riêng cho test class và áp dụng migrations đã commit. Tên user/phòng, clientMessageId và signing key sinh mới mỗi lần chạy. Các connection, HTTP clients, host và container được dispose kể cả khi test lỗi.

| Kịch bản | Kiểm chứng |
| --- | --- |
| Không token | Kestrel trả 401 khi SignalR client start |
| Non-member/private | SubscribeRoom bị từ chối |
| Hai member | Cả owner và hai tab member nhận cùng message ID |
| Phòng khác | Connection đã subscribe phòng khác không nhận MessageCreated |
| Commit trước event | Callback nhận event mở DbContext riêng và đọc message từ PostgreSQL ngay lúc nhận |
| Rời phòng | Hai tab nhận revoke, không subscribe lại được, không nhận tin mới; REST đọc/gửi bị từ chối |
| Connection mới | Stop/start tạo ConnectionId mới, subscribe lại và nhận tin nếu còn quyền |
| Notification đúng recipient | Recipient nhận; sender và user khác không nhận |
| Recipient nhiều tab | Hai tab nhận cùng notification ID; sau leave không nhận mention mới |

Các test TestServer sẵn có vẫn giữ để kiểm tra HTTP, lỗi và race. Chúng không thay thế suite Kestrel.

## Playwright

`journey.spec.ts` chạy hai browser context độc lập: đăng ký/đăng nhập từ UI, A tạo phòng public, B join, A mention B, B nhận tin và badge không reload. B offline; A gửi 52 tin qua composer; B reconnect, nhận đủ đúng thứ tự không trùng. B rời phòng từ UI rồi dùng API thật xác minh không thể đọc/gửi nữa. Các suite hiện có tiếp tục kiểm tra phòng private, nhiều tab notification, presence và typing.

Không có `waitForTimeout` hoặc sleep để che race. Chờ DOM/event/subscription/readiness cụ thể, có timeout hữu hạn. Assertion không nhận event dùng channel với cancellation deadline ngắn sau khi đã xác nhận dispatch tới recipient hợp lệ; đây là quan sát có giới hạn, không chứng minh không bao giờ nhận event trong tương lai. Reconnect có thể cần tối đa 45 giây để SignalR phát hiện mất mạng. Playwright không tự retry test lỗi.

## Chạy local

Yêu cầu SDK/Node đã khóa trong repository, Docker đang chạy và frontend đã `npm ci`.

```powershell
dotnet test backend/MiniChat.slnx -c Release
cd frontend
npm exec playwright -- install chromium
cd ..
./frontend/tests/run-live.ps1 -Browser
```

Linux (giống E2E CI job):

```bash
cd frontend
npm ci
npm exec playwright -- install --with-deps chromium
cd ..
bash frontend/tests/run-e2e.sh
```

Runner tạo container tên ngẫu nhiên, database mới, password/JWT key ngẫu nhiên trong environment; không dùng database cá nhân hay production. API E2E dùng cổng 5089 và frontend 5174; không chạy hai browser runner cùng lúc trên cùng máy. Backend Kestrel integration tests dùng cổng động nên không cần hai cổng này. Readiness polling có deadline và chỉ chờ tiếp khi PostgreSQL/API chưa sẵn sàng. Cleanup luôn chạy qua finally/trap.

## CI và artifacts

Workflow chạy trên push/PR với quyền `contents: read`. Backend job chạy unit + toàn bộ integration (gồm Kestrel/Testcontainers). E2E job riêng trên Ubuntu có Docker chạy toàn bộ Playwright; không deploy, không bỏ qua lỗi và không phụ thuộc test database bên ngoài.

Khi E2E thất bại: Playwright giữ trace, HTML report; helper chụp screenshot của mọi context còn mở trước cleanup. CI upload `frontend/test-results/` và `frontend/playwright-report/`, giữ 7 ngày. Lỗi setup trước khi browser chạy có thể chưa có trace/screenshot. Mở trace bằng `npm exec playwright -- show-trace <trace.zip>` trong frontend.

Trace chứa request/response, có thể chứa password/token và nội dung chat **của tài khoản test sinh riêng**. Không chạy suite bằng tài khoản thật; không đưa artifact lên công khai. Không ghi các giá trị này vào console log. Database test được xóa sau mỗi lần chạy; các key/token không được tái dùng cho môi trường khác.
