# Kiến trúc MiniChat Hub

## Ranh giới project

Backend có đúng bốn project ứng dụng sau (project kiểm thử được bổ sung riêng khi triển khai):

| Project | Trách nhiệm | Project được tham chiếu |
| --- | --- | --- |
| MiniChat.Domain | ChatRoom, RoomMember, Message, Notification, enum và invariant nghiệp vụ | Không |
| MiniChat.Application | Use case, DTO, kiểm tra quyền, interface persistence/Identity/phát event | Domain |
| MiniChat.Infrastructure | EF Core, PostgreSQL, migrations, transaction, Identity và JWT issuance | Application, Domain |
| MiniChat.Api | Composition root, Controller, SignalR Hub, auth middleware, ProblemDetails, adapter `IHubContext` | Application, Infrastructure |

Domain và Application không tham chiếu ASP.NET Core, SignalR, EF Core hay Identity. Application dùng user ID từ abstraction người gọi, không dùng `HttpContext`, `ClaimsPrincipal` hoặc `HubCallerContext`. Infrastructure triển khai Identity/persistence; Api chuyển principal đã xác thực thành caller ID.

`ApplicationUser` kế thừa kiểu Identity và nằm trong Infrastructure, không nằm trong Domain. Domain lưu `UserId`/`OwnerId`/`SenderId` là UUID và không có navigation tới `ApplicationUser`. Một EF Core context của Infrastructure chứa Identity và các entity nghiệp vụ, cho phép transaction chung. Api cung cấp adapter phát DTO bằng `IHubContext<ChatHub>` cho interface publisher của Application.

```mermaid
flowchart TD
    Frontend[React client] -->|REST / JWT| API[MiniChat.Api Controllers]
    Frontend <-->|SignalR / JWT| Hub[MiniChat.Api ChatHub]
    API --> App[MiniChat.Application]
    Hub --> App
    App --> Domain[MiniChat.Domain]
    Infra[MiniChat.Infrastructure] --> App
    Infra --> Domain
    API -->|DI composition| Infra
    Infra --> DB[(PostgreSQL)]
    Adapter[Api event adapter / IHubContext] -->|implements publisher interface| App
    Adapter --> Hub
```

Mũi tên giữa project thể hiện dependency; đường tới database/client thể hiện tương tác runtime. Không tạo generic repository hoặc abstraction chỉ để đủ pattern. Controller/Hub chỉ bind dữ liệu, gọi use case, map kết quả; quyền và business logic nằm trong Application/Domain.

## Mô hình dữ liệu

| Entity | Thuộc tính chính và constraint |
| --- | --- |
| ApplicationUser (Infrastructure) | `Id` UUID, `UserName`, `NormalizedUserName` unique, `PasswordHash`, các trường Identity chuẩn |
| ChatRoom | `Id`, `Name`, `Description?`, `Visibility` public/private, `OwnerId`, `CreatedAtUtc`, `LastMessageSequence` bigint mặc định 0 |
| RoomMember | PK `(RoomId, UserId)`, `JoinedAtUtc`; owner luôn có membership |
| Message | `Id`, `RoomId`, `SenderId`, `Content`, `CreatedAtUtc`, `ClientMessageId` UUID, `Sequence` bigint |
| Notification | `Id`, `RecipientId`, `RoomId`, `MessageId`, `Type` = mention, `CreatedAtUtc`, `ReadAtUtc?` |

FK nối room, user và message tương ứng. Không có chức năng xóa user/room/message, không cần cascade xóa nội dung trong bản đầu. Message tham chiếu sender user, không FK tới RoomMember để lịch sử vẫn tồn tại khi sender rời phòng. Notifications giữ lại sau khi người nhận rời phòng nhưng không cấp quyền đọc message.

Unique index: Message `(RoomId, Sequence)`; Message `(SenderId, ClientMessageId)`; Notification `(RecipientId, MessageId, Type)`. Index phục vụ truy vấn: RoomMember `(UserId, RoomId)`, Notification `(RecipientId, CreatedAtUtc DESC, Id DESC)`. Unique index sequence cũng phục vụ lịch sử phòng. ClientMessageId có phạm vi toàn bộ các phòng của một sender; đổi phòng với cùng khóa là conflict, không phải message mới.

```mermaid
erDiagram
    ApplicationUser ||--o{ ChatRoom : owns
    ApplicationUser ||--o{ RoomMember : joins
    ChatRoom ||--|{ RoomMember : contains
    ChatRoom ||--o{ Message : stores
    ApplicationUser ||--o{ Message : sends
    ApplicationUser ||--o{ Notification : receives
    Message ||--o{ Notification : mentions
    ChatRoom ||--o{ Notification : scopes
```

Không lưu entity Connection trong database. Connection/group/subscription chỉ là trạng thái tạm của một backend process.

## Transaction gửi tin và cấp sequence

1. Api xác thực JWT, Application validate request.
2. Infrastructure mở transaction PostgreSQL ở mức Read Committed và khóa hàng ChatRoom theo ID bằng `SELECT ... FOR UPDATE` có parameter. Nếu không có phòng hoặc caller không là thành viên thì trả lỗi theo [quyền](permissions.md).
3. Sau khi giữ khóa, kiểm tra membership hiện tại và tìm message theo `(SenderId, ClientMessageId)`. Nếu đã có, RoomId và content đều giống chính xác: trả message cũ, không tăng counter, không tạo notification, không broadcast lại. RoomId hoặc content khác trả `409 idempotency_conflict`. Hai request đồng thời ở hai phòng khác nhau vẫn bị unique index này phân xử: transaction thua phải rollback cả counter và dữ liệu, rồi dùng context/transaction mới để tra cứu khóa; không trả nội dung của phòng caller không còn quyền.
4. Cấp số bằng `UPDATE ChatRooms SET LastMessageSequence = LastMessageSequence + 1 ... RETURNING LastMessageSequence` trong cùng transaction. Không dùng `MAX(sequence) + 1`. Counter overflow làm thất bại toàn transaction.
5. Lưu Message và các Notification cho người được mention đang là thành viên; lấy timestamp UTC phía server. Unique constraints là lớp bảo vệ cuối.
6. Commit trước khi gọi publisher. Phát `MessageCreated`, sau đó `NotificationCreated` cho từng người nhận. Gửi lỗi trước commit không phát event.

Mọi thay đổi membership (join/add/leave) cũng khóa hàng phòng trước khi đọc/sửa membership; thứ tự khóa luôn room trước, các row phụ sau. Nhờ đó leave và send có thứ tự rõ ràng, mention dùng snapshot membership trong transaction. Khóa giữ ngắn, không gọi SignalR hoặc dịch vụ ngoài khi đang giữ transaction database.

Nếu transaction rollback, cả counter/message/notification rollback. Request song song cùng phòng được tuần tự hóa tại counter; phòng khác có thể ghi độc lập. Retry xử lý deadlock/lỗi tạm thời phải retry toàn transaction với cùng `clientMessageId`, có giới hạn. Index unique vẫn bắt buộc.

```mermaid
sequenceDiagram
    participant C as Client
    participant A as REST Controller
    participant U as Application use case
    participant D as PostgreSQL
    participant P as Api publisher / IHubContext
    C->>A: POST message + clientMessageId
    A->>U: SendMessage(caller, request)
    U->>D: BEGIN; lock room; check member/idempotency
    U->>D: increment counter; insert message + notifications
    D-->>U: COMMIT
    U->>P: Publish DTOs after commit
    P-->>C: MessageCreated / NotificationCreated
    U-->>A: MessageDto
    A-->>C: 201 (or 200 for retry)
```

Post-commit publish thất bại không rollback dữ liệu và không đổi kết quả lưu thành lỗi. Adapter ghi lỗi vận hành đã loại dữ liệu nhạy cảm; REST vẫn trả DTO đã commit nếu connection còn sống. Crash/timeout có thể khiến client không biết kết quả: retry cùng khóa hoặc đồng bộ REST. Không có atomic commit chung giữa PostgreSQL và SignalR, không bảo đảm exactly-once event.

## Subscription và rời phòng

Api giữ registry thread-safe trong memory: user → connections, room → subscriptions. Server tự xây group `room:{roomId:D}` và `user:{userId:D}`; không nhận group name từ client. Group user được đăng ký khi JWT hợp lệ. Registry không thay thế membership database.

Để tránh race subscribe/leave trên một instance, Api có gate ngắn theo `(roomId, userId)` dùng chung cho SubscribeRoom và leave: subscribe giữ gate khi kiểm tra membership và thêm connection; leave giữ gate khi xóa membership trong transaction, rồi gỡ mọi connection của user khỏi group phòng. Không giữ transaction database trong lúc gọi SignalR. Unsubscribe/disconnect cũng cập nhật registry nhất quán và thao tác idempotent.

Nếu không thể gỡ subscription sau leave, ngắt các connection liên quan trước khi trả thành công; cleanup được hoàn tất hoặc request báo lỗi vận hành (membership có thể đã xóa, retry leave để cleanup). Không giữ subscription đã biết là không hợp lệ. Event đã gửi/in-flight trước khi leave hoàn tất có thể tới sau; client loại event phòng đã rời. Gate và registry là chi tiết Api, không đưa SignalR vào Application.

## Bảo mật và vận hành

- JWT kiểm tra signature, issuer, audience, expiration; toàn bộ REST nghiệp vụ và Hub yêu cầu authentication. Đóng Hub khi token hết hạn, đăng nhập lại mới kết nối lại.
- Secret lấy từ environment/user secrets, không commit password/JWT key/connection string có secret. Dùng HTTPS ngoài local; cấu hình CORS origin cụ thể.
- Không ghi token/password/content vào log, kể cả query string `access_token` trên Hub, request body, EF sensitive-data logging và proxy access log. Log correlation ID, entity ID, error code là đủ.
- Frontend không render raw HTML; token chỉ giữ memory trong bản đầu, reload cần đăng nhập lại.

## Giới hạn một instance và kiểm thử cần có

Restart mất group/registry; client phải subscribe và đồng bộ lại. Chạy thêm replica sẽ làm registry/gate và broadcast không còn bao quát tất cả connection; cấu hình nhiều replica không được hỗ trợ, kể cả sticky session. Database vẫn bảo vệ sequence/idempotency nhưng không giải quyết phân phối event giữa instance. Không có Redis/backplane/broker/outbox ở bản đầu.

Ghi tin trong cùng phòng bị tuần tự hóa tại khóa row: phù hợp portfolio, có thể thành điểm nghẽn cho phòng rất đông. Notification delivery không bền vững qua SignalR; REST là đường phục hồi. Không cam kết tổng thứ tự event, delivery đúng một lần, presence hay uptime liên tục. Chưa có chính sách retention; dữ liệu tăng theo sử dụng.

Khi triển khai cần test PostgreSQL concurrent sends/retries, rollback, send-vs-leave, mention uniqueness; test Hub subscribe-vs-leave, JWT expiry, group cleanup, cross-user access; E2E reconnect/catch-up và dedup REST-event. Đây là kế hoạch kiểm thử, chưa phải kết quả đã chạy.
