# Review bảo mật, truy vấn và vòng đời kết nối

Ngày review: 2026-10-20. Phạm vi là ứng dụng một backend instance hiện tại; không thêm Redis, caching hoặc hệ thống phân tán.

## Vấn đề phát hiện và cách sửa

| Vấn đề | Cách sửa | Xác minh |
| --- | --- | --- |
| Login/register chưa rate limit; password hashing có thể bị gọi liên tục | Fixed-window limiter riêng theo địa chỉ IP, không queue; 429 ProblemDetails và Retry-After trước controller | `AuthLimitsReturnSafe429BeforePasswordWork` kiểm tra quota cho login và cả register không hợp lệ |
| Gửi tin chưa rate limit | Limiter theo JWT sub đã xác thực, dùng chung mọi tab/phòng của user; không dựa vào clientMessageId để né quota | 10 request song song với quota 2: đúng 2 tin được lưu, 8 request 429; user khác có quota riêng |
| HTTP rate limit không đếm invocation bên trong WebSocket | Singleton `HubTrafficFilter` với token bucket theo connection, chạy trước method/DB; giữ limiter typing riêng chặt hơn | Gửi đồng thời nhiều SubscribeRoom trên WebSocket Kestrel thật: nhận `hub_rate_limited`; connection mới có budget mới |
| CORS không bảo vệ WebSocket upgrade | Middleware kiểm tra Origin trên đường dẫn Hub và negotiate theo allowlist; client native không có Origin vẫn phải có JWT | Kestrel/ClientWebSocket từ Origin lạ bị từ chối, Origin cho phép được upgrade; kiểm tra preflight |
| Request/frame có giới hạn mặc định quá rộng so với DTO nhỏ | HTTP body tối đa 16 KiB (Content-Length kiểm tra sớm, Kestrel/MVC xử lý body stream), request line Kestrel 4 KiB, Hub receive frame 4 KiB, parallel invocation = 1 | Request quá lớn trả 413 ProblemDetails trên Kestrel; DTO vẫn giới hạn nội dung 2.000 ký tự/page 100 |
| Registry không có trần subscription/connection | Trần connection toàn instance/theo user và phòng mỗi connection; limiter Hub được dispose khi disconnect hoặc lỗi connect; kiểm tra tồn tại connection trước khi tạo bucket typing | Cap subscription; cap connection và 12 vòng connect/disconnect, callback disconnect lặp; tests concurrency subscribe/leave và multi-tab cũ tiếp tục chạy |
| Remove-group và abort cùng lỗi có thể để connection đã revoke còn trong group nhận tin mới | Message/typing publication dùng registry gate và GroupExcept để loại mọi subscription inactive còn chờ cleanup; không chỉ tin vào SignalR group | Mở rộng test AbortFailure hiện có: xác nhận connection hỏng nằm trong danh sách loại trừ khi phát MessageCreated, giữ nguyên các assertion lỗi 503/retry/cleanup |
| Framework hosting log có thể bị bật Information và ghi query access_token | Đặt filter code cho Hosting.Diagnostics = None; tiếp tục log route template qua RequestContextMiddleware; tắt EF/Npgsql logs bằng filter code | Bật cấu hình Hosting.Diagnostics Information trong test, kết nối bằng query token rồi xác nhận log không chứa token/access_token |
| Lỗi DB trong OnConnectedAsync có thể đi tới logger SignalR dưới dạng exception gốc | Bọc khởi tạo connection bằng timeout 5 giây, chỉ log loại exception; abort và ném HubException thông điệp cố định không inner exception | Kiểm tra code path, tests cap/reconnect; REST global handler vẫn có tests chống lộ exception/SQL |
| Promise stop lỗi có thể làm promise dùng chung `stopped` reject và chặn session kế tiếp | Cleanup handler/cache không phụ thuộc stop thành công; bắt lỗi stop và cho session kế tiếp khởi tạo transport mới | Frontend test giả lập stop reject khi logout, đăng nhập mới vẫn Connected, handler cũ đã xóa |
| Unread count/read-all phải lọc qua lịch sử notification đã đọc | Thêm partial index RecipientId WHERE ReadAtUtc IS NULL | Migration `QueryIndexes` áp dụng trên PostgreSQL; test đọc pg_indexes xác nhận predicate |
| Danh sách member phân trang theo JoinedAtUtc/UserId chưa có index cùng thứ tự | Thêm `(RoomId, JoinedAtUtc DESC, UserId DESC)` | Migration và test pg_indexes kiểm tra index/thứ tự |
| Notification list materialize entity dù chỉ trả DTO | Projection NotificationDto trong query, AsNoTracking; preview vẫn một query theo lô có kiểm tra membership | Tests notification ownership, preview sau leave, pagination/read-all giữ nguyên và chạy trên PostgreSQL |

Test migration trước đây khẳng định chỉ có một migration. Sau khi thêm migration mới, test được nâng thành đối chiếu toàn bộ migrations trong assembly với migrations đã áp dụng, kiểm tra không pending/model drift và kiểm tra index thật. Không bỏ kiểm tra schema hay sửa kỳ vọng business để che lỗi.

## Các luồng đã rà soát và giữ nguyên

- Auth register/login là anonymous; `/me` cần Authorize và tìm user hiện tại. Room, message, notification controllers đều Authorize, lấy userId từ sub; payload không nhận role/senderId/timestamp. Health public là chủ đích, readiness chỉ trả Healthy/503; OpenAPI chỉ bật Development theo cấu hình.
- Phòng private: outsider nhận 404; public metadata được list để join nhưng chi tiết/member/history cần membership. Owner thêm private member; owner không được leave. Leave non-member trả 204 đồng nhất, không tiết lộ phòng private.
- Hub bắt buộc JWT; SubscribeRoom kiểm tra DB dưới cùng gate với leave; UnsubscribeRoom chỉ tác động connection gọi; typing cần subscription còn quyền và kiểm tra membership. Group name do server tạo. Snapshot/presence chọn recipient từ registry còn quyền.
- Notification list/count/read/read-all đều scope recipient. Preview chỉ lấy khi còn membership; read-all dùng ExecuteUpdate, unread dùng SQL COUNT, không tải toàn bộ rows để đếm.
- Lịch sử message dùng projection DTO, AsNoTracking, giới hạn `limit + 1`, cursor sequence và high-watermark; index unique `(RoomId, Sequence)` phục vụ cả hai chiều. Sender được lấy trong SQL projection, không query riêng trong vòng lặp. Recipient mention được lấy bằng query theo lô, không tải toàn bộ member.
- Notification cursor `(RecipientId, CreatedAtUtc DESC, Id DESC)` đã có index phù hợp; preview có tối đa một truy vấn bổ sung theo page, không N+1. Preview hiện fetch content tối đa 2.000 ký tự/tin rồi cắt 200 ký tự; tối đa 101 rows nội bộ, không tải toàn lịch sử.
- Concurrent send/leave dùng row locks; sequence cấp bằng UPDATE row phòng trong transaction; dedupe dựa unique constraint. Registry gate giữ thứ tự subscribe/leave/revoke và cleanup nhiều tab. Các tests race/concurrent hiện có được giữ nguyên.
- JWT validate issuer/audience/key/expiration/algorithm, clock skew 0; query access_token chỉ đọc trên `/hubs/chat`. Hub đóng khi token hết hạn. Frontend chỉ giữ token memory, 401 hoặc expiry xóa session/cache/handler; lỗi mạng thường không logout; retry có giới hạn và bị hủy khi hết phiên.
- Content render như React text, không dangerouslySetInnerHTML. Test XSS hiện có xác minh chuỗi `<img ...>` hiển thị nguyên văn và không tạo element img. DTO/domain đều kiểm tra plain text không rỗng, tối đa 2.000 UTF-16 code units, không null character. Không sửa nội dung bằng HTML sanitizer vì không render HTML.
- REST ProblemDetails chuẩn hóa lỗi, không trả stack trace, SQL hoặc connection string; validation không phản chiếu attempted values. Các logger do ứng dụng viết không ghi payload, token, password hoặc exception object.

## Giới hạn và cấu hình

| Cấu hình `TrafficLimits` | Mặc định |
| --- | --- |
| LoginPerMinute | 30/IP/phút |
| RegisterPerMinute | 10/IP/phút |
| MessagesPerTenSeconds | 60/user/10 giây |
| HubBurst / HubPerSecond | burst 20, bổ sung 5/giây/connection |
| ConnectionsPerUser / TotalConnections | 8 / 4096 |
| RoomsPerConnection | 32 |

HTTP còn có global limit 600 request/IP/phút (cả REST/handshake). Quota không queue; fixed windows cho phép burst quanh ranh giới cửa sổ. Typing vẫn burst 4, refill 2/giây bên cạnh Hub budget. Quota tính cả request retry/invalid; client cần chờ khi 429, không tự retry vòng lặp. Có thể chỉnh qua environment như `TrafficLimits__LoginPerMinute`; giá trị phải 1–10000.

Thiết lập `Cors__AllowedOrigins__0` bằng origin frontend chính xác, kể cả frontend cùng domain. Development mặc định localhost:5173; E2E runners dùng localhost:5174. Không wildcard hoặc AllowCredentials vì client dùng bearer và withCredentials:false. Không có Origin không đồng nghĩa anonymous: native client vẫn phải xác thực. Origin có thể bị client ngoài trình duyệt giả mạo; quyền thực sự luôn từ JWT/membership.

Rate limiting/registry nằm trong memory, reset khi restart và chỉ đúng cho một instance. Limiter HTTP chuẩn tự thu hồi partition idle; limiter Hub không có timer theo connection và được dispose trên disconnect. Trần connection không thay thế bảo vệ TCP/handshake ở reverse proxy. IP lấy từ RemoteIpAddress; ứng dụng không tin X-Forwarded-For tùy ý. Sau reverse proxy cần cấu hình trusted proxy theo hạ tầng thực tế, nếu không các user chia sẻ quota IP của proxy. Chưa làm chống brute force phân tán theo account hoặc WAF.

Gate chung và fan-out presence vẫn có thể gây nghẽn ở quy mô lớn; giới hạn bộ nhớ không phải benchmark tải. Index được kiểm tra trên PostgreSQL nhưng chưa có benchmark production/EXPLAIN ANALYZE với dữ liệu lớn. Migration tạo index thường, có thể khóa ghi trong lúc tạo: production phải lên lịch áp dụng riêng, ứng dụng không tự migrate khi startup.

Nếu stop transport lỗi, client đã xóa state/handler nhưng không thể khẳng định socket phía server đóng ngay; server dọn khi nhận disconnect/timeout/expiry. Mất mạng không làm presence offline tức thời. Message/notification nay có [transactional outbox](transactional-outbox.md) retry publication; SignalR không ack client receipt, nên database/catch-up vẫn là cơ chế phục hồi.

Filter code áp dụng cho ứng dụng; reverse proxy, hosting ngoài ứng dụng và APM phải tự cấu hình bỏ/redact query `access_token`. Quản trị viên không nên thêm provider/filter chi tiết ghi request URL/body hoặc bật sensitive-data logging. Trace E2E chỉ dùng credentials/data test sinh riêng, không dùng tài khoản thật.

## Chạy xác minh

```powershell
dotnet test backend/MiniChat.slnx -c Release
cd frontend
npm run lint
npm run typecheck
npm test
npm run build
cd ..
./frontend/tests/run-live.ps1 -Browser
```

Docker cần chạy để Testcontainers và E2E áp dụng cả migration index mới trên PostgreSQL thật. Không thay bằng InMemory hoặc bỏ integration tests khi thiếu Docker.
