# Transactional outbox

## Luồng và ranh giới

Trước thay đổi này, MessageService/NotificationService phát SignalR trực tiếp sau
commit và bỏ qua lỗi transport. Process chết giữa commit và publish làm mất lần
phát. Hiện message, mention notification và các record `OutboxEvents` được lưu
trong cùng transaction PostgreSQL. Mark-read/read-all cũng ghi NotificationRead
cùng transaction với cập nhật trạng thái đọc. Mỗi read/read-all hợp lệ tạo event
invalidation cho các tab, kể cả khi đã đọc; timestamp đọc đầu tiên không thay đổi.
Retry message idempotent không ghi thêm notification/outbox.

```mermaid
sequenceDiagram
    participant C as Client
    participant A as REST use case
    participant D as PostgreSQL
    participant W as OutboxWorker
    participant S as SignalR
    C->>A: POST message + clientMessageId
    A->>D: BEGIN; membership + sequence; message + notifications + outbox
    D-->>A: COMMIT
    A-->>C: Saved MessageDto (201 or retry 200)
    W->>D: Short transaction: claim one due event, attempts++, lease 30s
    D-->>W: COMMIT; payload
    W->>S: Publish (timeout 5s, no DB transaction open)
    S-->>C: Versioned DTO; duplicates possible
    W->>D: Success: ProcessedAtUtc; failure: retry time + error type
```

REST response và event vẫn có thể đến theo thứ tự bất kỳ. Không còn publisher trực
tiếp cho MessageCreated/NotificationCreated/NotificationRead. RoomAccessRevoked,
presence và typing giữ cơ chế realtime hiện tại, không ghi outbox vì liên quan
connection hiện hành hoặc tín hiệu tạm thời. Domain/Application không phụ thuộc
ASP.NET Core/SignalR: Application định nghĩa IOutboxStore/IOutboxPublisher;
Infrastructure lưu dữ liệu; Api chứa worker và adapter SignalR.

## Record và worker

- EventId UUID, EventType, TargetId (room/user), Payload jsonb, CreatedAtUtc.
- Attempts, NextAttemptAtUtc, ProcessedAtUtc nullable, LastErrorType nullable.
- Pending: ProcessedAtUtc=null; claimed: NextAttemptAtUtc ở tương lai;
  failed: còn pending với LastErrorType; completed: ProcessedAtUtc có giá trị.
- Partial index `(NextAttemptAtUtc, CreatedAtUtc, EventId) WHERE ProcessedAtUtc IS NULL`
  phục vụ lấy record đến hạn. TargetId không là FK đa hình.
- Một worker tuần tự, mỗi lần lấy một record bằng `FOR UPDATE SKIP LOCKED`, tăng
  attempt và đặt lease 30 giây rồi commit. Không giữ transaction trong network call.
- Không có việc: chờ 1 giây có thể hủy; đây là polling bảng outbox ở backend,
  không phải frontend polling lịch sử thay SignalR. Database lỗi cũng chờ trước retry.
- Publish timeout 5 giây; retry sau 1/2/4/8/16/32/60 giây, trần 60 giây.
  Lỗi ack cũng có thể dẫn đến retry. Shutdown hủy worker, record claim dở được
  lấy lại khi lease hết hạn. Ack/retry kiểm tra Attempts để không ghi đè claim mới.
- Không dead-letter hoặc giới hạn số attempt: payload/version không hỗ trợ sẽ
  tiếp tục retry, không chặn các record khác. Cần theo dõi backlog và sửa forward.
- Log chỉ eventId/attempt/exception type, không exception message, payload, SQL,
  connection string hay token. Payload message có nội dung chat nên outbox cần
  được bảo vệ như bảng Messages và không xuất vào log/artifact.

## Wire contract và duplicate

Ba event bền vững giữ các field DTO hiện có và **thêm field ở cấp ngoài cùng**:

```json
{ "eventId": "<uuid>", "version": 1, "id": "<entity-uuid>", "...": "existing DTO fields" }
```

REST DTO không thay đổi. EventId ổn định qua mọi lần retry; version mô tả schema,
không phải sequence. NotificationCreated luôn preview=null. Message phát qua gate
của ConnectionRegistry để loại connection đã bị revoke kể cả khi cleanup group lỗi.
Notification vẫn qua Clients.User, các tab của recipient đều có thể nhận.

ChatConnection nhớ tối đa 2.048 eventId/session, giữ qua reconnect và xóa khi dispose.
Event trùng trong cửa sổ này bị bỏ qua; version không hỗ trợ bị bỏ qua. Client vẫn
nhận DTO legacy không có metadata trong giai đoạn nâng cấp. Sau eviction/reload,
dedupe message/notification theo entity ID và merge read-state đơn điệu vẫn cần
thiết; badge luôn đối chiếu REST, không cộng trừ mù. Không dựa vào thứ tự phát:
retry một event có thể đến sau event mới hơn.

## Bảo đảm và giới hạn

Outbox giữ ý định phát sau commit và retry sau lỗi/crash. Nếu worker chết sau send
trước ack, event được phát lại: **at-least-once publication attempts, không
exactly-once delivery**. SignalR send thành công không xác nhận user đã nhận/xử lý.
Không có subscriber vẫn được ack. User offline không có hàng đợi SignalR riêng;
history, notification list/count và reconnect/catch-up vẫn bắt buộc.

Chỉ hỗ trợ một backend instance. SKIP LOCKED không tự tạo backplane, đồng bộ
registry/revocation/presence hoặc fan-out sang connection của instance khác.
Không bảo đảm thứ tự global/room trên network, SLA retry hoặc throughput chưa đo.
Không backfill event cho dữ liệu cũ trước migration.

Hiện chưa tự động dọn record đã xử lý hoặc có cảnh báo backlog. Bảng tăng theo
lưu lượng. Vận hành cần theo dõi count/tuổi pending, attempt cao và dung lượng;
chỉ dọn record đã ProcessedAtUtc theo retention được chọn, theo batch, sau backup.
Không xóa pending để làm hết lỗi. Không cung cấp endpoint public đọc payload outbox.

## Migration và xác minh

Migration `TransactionalOutbox` thêm bảng/index, không đổi dữ liệu chat hiện có.
Áp dụng trước khi chạy API mới bằng quy trình migration trong README. Không tự
migrate khi API khởi động, không tự rollback database. Không chạy đồng thời binary
cũ phát trực tiếp và binary mới dùng worker; một instance có maintenance window.

```sh
dotnet test backend/MiniChat.slnx -c Release
cd frontend
npm run lint
npm run typecheck
npm run build
npm test
```

PostgreSQL Testcontainers kiểm tra rollback message/notification/sequence khi ghi
outbox thất bại, concurrent idempotency, metadata, backoff, lease recovery,
send-before-ack duplicate và read-state/outbox atomicity. Tests Kestrel/SignalR thật
kiểm tra phát đến đúng connection sau commit. Frontend kiểm tra duplicate qua
reconnect và version không hỗ trợ; E2E kiểm tra các luồng ứng dụng thật.

### Kết quả xác minh 2026-10-22

- Backend locked restore/build thành công; 28 unit và 114 integration tests pass,
  không skip. Migration áp dụng trên PostgreSQL Testcontainers thật.
- Frontend lint/typecheck/build thành công; 45 tests pass.
- Docker build thành công; cả ba migrations áp dụng trên volume mới riêng biệt,
  API/database/frontend healthy; 4 Playwright E2E pass qua Nginx.
- Kiểm thử crash-before-ack dùng fault injection và tạo worker mới với record/lease
  đã lưu trong PostgreSQL; không tuyên bố đã kiểm thử mất điện vật lý.

Bản Docker kiểm thử local đang dùng `http://localhost:18082`, với file cấu hình
ignored `.env.outbox-check`. Tạo hai tài khoản riêng để thử chat/mention. Có thể dừng
bằng `docker compose --env-file .env.outbox-check down` mà giữ volume. Demo cũ ở
cổng 18081 không bị nâng cấp hoặc đổi dữ liệu bởi lần kiểm thử này.
