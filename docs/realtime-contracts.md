# Hợp đồng SignalR và đồng bộ

Hub endpoint `/hubs/chat`, yêu cầu JWT hợp lệ. JSON payload camelCase, DTO và timestamp/sequence theo [REST](api-contracts.md). Tên method/event giữ chính xác PascalCase bên dưới. Server đóng connection khi JWT hết hạn; client đăng nhập lại, không có refresh token.

Triển khai hiện tại: [signalr.md](signalr.md), [notifications.md](notifications.md), [frontend-signalr.md](frontend-signalr.md) và [notification UI](frontend-notifications.md).

## Client → server

| Hub method | Argument | Kết quả | Quyền / tác động |
| --- | --- | --- | --- |
| `SubscribeRoom` | `roomId` (UUID string) | `HubResult<{roomId}>` | Kiểm tra membership hiện tại rồi thêm connection vào group; idempotent |
| `UnsubscribeRoom` | `roomId` (UUID string) | `HubResult<{roomId}>` | Gỡ chính connection khỏi group; idempotent, không thay membership |
| `SetTyping` | `roomId`, `isTyping` | HubResult | Member đang subscribe; rate limit riêng và typing lease, xem [typing.md](typing.md) |

`HubResult<T>` là `{success: true, data: T, error: null}` hoặc `{success: false, data: null, error: {code, message, traceId}}`. Lỗi nghiệp vụ dự kiến dùng code `validation_failed`, `room_not_found`, `membership_required` theo chính sách REST; lỗi vận hành đã xử lý dùng `service_unavailable`. Transport disconnect/auth handshake failure phải được client xử lý riêng, không bảo đảm nhận được result. Không expose exception/stack trace.

Hub không có `SendMessage`, `JoinRoom`, `LeaveRoom` hoặc thao tác lưu business data. REST chịu trách nhiệm ghi dữ liệu và kiểm tra quyền. Client không truyền group name hoặc user ID để subscribe người khác. Ack thành công SubscribeRoom chỉ được trả sau khi thêm group thành công; ack không đại diện cho snapshot lịch sử.

## Server → client

| Event | Payload | Đích | Khi phát |
| --- | --- | --- | --- |
| `RoomAccessRevoked` | `{roomId}` | Tất cả connection của user rời phòng | Sau delete membership và thử cleanup; có thể lặp khi retry |
| `MessageCreated` | `MessageDto` + eventId/version | `room:{roomId:D}` | Outbox worker sau commit; có thể phát trùng |
| `NotificationCreated` | `NotificationDto` + eventId/version, preview=null | Clients.User(recipientId) | Outbox worker sau commit notification mention |
| `NotificationRead` | `{notificationId, readAtUtc, eventId, version}`; id null nghĩa refetch list/count sau read-all | Clients.User(recipientId) | Outbox worker sau commit mark-read; retry có thể phát lại |

Server tạo room group từ UUID chuẩn lowercase dạng D. Notification dùng Clients.User với user identifier từ JWT sub, gồm các tab/thiết bị của user trên instance. Room group chỉ gồm connection đã gọi SubscribeRoom thành công. Người gửi chỉ nhận MessageCreated qua Hub nếu đã subscribe; REST luôn trả MessageDto khi lưu thành công. Gửi retry không phát thêm event; retry mark-read có thể phát lại NotificationRead để các tab đối soát.

Có RoomAccessRevoked khi rời phòng, UserTypingChanged và các event presence mô tả bên dưới. Chưa có event thêm membership; phòng mới được owner thêm xuất hiện khi client tải lại danh sách. Không cần subscribe room để nhận notification của chính mình.

## Luồng bình thường

```mermaid
sequenceDiagram
    participant C as Client
    participant R as REST / Application
    participant D as PostgreSQL
    participant H as Hub / Api publisher
    C->>H: Connect JWT; SubscribeRoom(roomId)
    H->>D: Check current membership
    H-->>C: Subscription acknowledged
    C->>R: POST message(content, clientMessageId)
    R->>D: Lock room, validate, save message + mentions + outbox
    D-->>R: Commit
    H->>D: Worker claims committed event; closes transaction
    H-->>C: MessageCreated
    R-->>C: MessageDto (REST)
```

REST response và event có thể đến theo thứ tự bất kỳ, thậm chí event tới trước response. UI reconcile tin optimistic bằng `(roomId, sender.id, clientMessageId)`, khử trùng lặp bản đã lưu bằng message ID/`(roomId, sequence)`, không hiển thị hai tin. Sequence so sánh bằng BigInt hoặc comparator chuỗi số, không ép sang Number.

## Reconnect và catch-up

Client giữ theo phòng một `lastSyncedSequence` đại diện mốc đã đồng bộ, tách biệt với sequence lớn nhất vừa thấy từ event. Không nâng mốc chỉ vì nhận một event lớn hơn: có thể bỏ lỡ tin ở giữa. Group không được tự coi là khôi phục sau reconnect.

1. JWT còn hạn: initial retry 0/1/2/5/10 giây; automatic reconnect 0/2/10/30 giây, không jitter hiện tại. JWT hết hạn: ngừng retry auth, yêu cầu đăng nhập lại.
2. Với phòng đang mở, handler đã được đăng ký trước khi start; gọi SubscribeRoom để kiểm tra membership lại và merge event trong lúc đồng bộ. Không tự tải lại toàn bộ danh sách phòng trên mỗi reconnect.
3. Sau ack, gọi REST `afterSequence=lastSyncedSequence`. Trang đầu trả mốc `H=highWatermarkSequence`; tải hết các trang tới H bằng cùng `throughSequence=H`, merge/dedup theo sequence. Chỉ nâng mốc đến H sau khi các trang hoàn tất thành công. Nếu lỗi, giữ mốc trước đó hoặc mốc prefix đã xác minh, retry không mất tin.
4. Merge event buffer và sắp xếp. Event > H không làm bỏ qua khoảng trống; tiếp tục REST catch-up từ H để xác minh khoảng mới. Event <= H bị dedup.
5. Nếu mở phòng lần đầu, subscribe trước rồi tải trang mới nhất, nhận mốc H làm baseline cho tin tương lai; lịch sử trước trang này được tải riêng bằng beforeSequence khi cuộn lên. Không hiểu baseline này là đã tải toàn bộ lịch sử.
6. Đồng bộ notification bằng REST từ trang đầu, phân trang và merge theo ID/readAtUtc; không có notification event replay cursor. Đối chiếu cả các notification đang hiển thị để cập nhật read-state giữa nhiều tab.

```mermaid
sequenceDiagram
    participant C as Client
    participant H as SignalR
    participant R as REST
    C->>H: Reconnect + SubscribeRoom
    H-->>C: Ack
    Note over C: Buffer live events
    C->>R: afterSequence=lastSyncedSequence
    R-->>C: Page + highWatermarkSequence H
    loop While hasMore
        C->>R: afterSequence=next; throughSequence=H
        R-->>C: Next page
    end
    Note over C: Merge/dedup, advance synced watermark to H
    C->>R: Reconcile events newer than H
```

Event mới vượt watermark, mở lại phòng hoặc reconnect kích hoạt đồng bộ. Không polling REST mỗi 30 giây và không tự catch-up chỉ vì focus tab. Nếu publish cuối cùng thất bại mà không có event sau hoặc reconnect, client chưa phát hiện ngay; mở lại phòng để đối soát. Mỗi phòng có một vòng đồng bộ hợp lệ; lỗi HTTP hiển thị nút thử lại, không tự lặp vô hạn. Logout/mất quyền hủy đồng bộ.

NotificationRead có thể tới trước NotificationCreated hoặc REST response cũ. Client giữ read-state mới nhất theo ID và không chuyển đã đọc về chưa đọc; REST là nguồn đối soát. Không dùng thứ tự nhận event làm thứ tự nghiệp vụ.

## Leave, unsubscribe và giới hạn

Unsubscribe chỉ tác động connection gọi; membership và notification không thay đổi. Leave qua REST xóa membership rồi gỡ mọi connection của user khỏi group phòng trên instance, theo gate/cleanup trong [kiến trúc](architecture.md). Client ngừng render event của phòng đã rời ngay khi leave thành công; dữ liệu đã tải trước đó không thể thu hồi khỏi thiết bị.

Một backend instance giữ connection registry/group trong memory; restart mất trạng thái này. Outbox giữ ý định phát và retry sau lỗi/crash, không phải hàng đợi offline hoặc exactly-once delivery. Event có thể trùng/đảo thứ tự khi retry; SignalR send không xác nhận client đã nhận. Message/notification vẫn phục hồi qua REST. Không hỗ trợ multi-instance/backplane hoặc global event ordering.

MessageCreated, NotificationCreated và NotificationRead thêm `eventId` (UUID ổn định qua retry) và `version: 1` bên cạnh các field DTO hiện có. REST DTO không thay đổi. Frontend giữ tối đa 2.048 eventId/session và vẫn merge entity ID khi event cũ được phát lại. Không thêm Redis/broker; xem [outbox](transactional-outbox.md) về lease, retry, retention và giới hạn.

## Typing

Hub method `SetTyping(roomId, isTyping)` và event `UserTypingChanged`: xem [typing.md](typing.md) để biết schema, quyền, rate limit, multi-tab và timeout.

## Presence theo phòng

`RoomPresenceSnapshot` gửi cho connection vừa subscribe; `RoomPresenceChanged` chỉ gửi tới connection còn quyền và subscribe phòng. Schema và vòng đời: [presence.md](presence.md).
