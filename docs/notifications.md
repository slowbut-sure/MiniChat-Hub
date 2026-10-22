# Mention notifications

## Cú pháp

Username hiện có `[A-Za-z0-9_]{3,32}`, Identity chuẩn hóa không phân biệt hoa thường.
Mention là `@username` hoàn chỉnh, với:

- Trước `@`: đầu chuỗi, whitespace hoặc một trong `(` `[` `{` `,` `;` `:` `!` `?`.
- Sau username: cuối chuỗi, whitespace hoặc một trong `)` `]` `}` `,` `;` `:` `!` `?` `.`.
- Không match `mail@alice`, `@@alice`, `@alice-more`, `@aliceé` hoặc username quá dài.
- `@alice_more` chỉ tìm `alice_more`, không tìm `alice`. `(@Alice), @ALICE` chỉ một recipient.
- Dấu chấm là dấu kết câu: `@alice.` là mention hợp lệ. Không hỗ trợ Markdown/code-block escape hoặc mention dựa trên display name.

Application parse text; Infrastructure dùng Identity ILookupNormalizer để so với
NormalizedUserName. Client chỉ gửi content/clientMessageId, field recipients lạ bị từ chối.
Không thông báo cho sender, user không tồn tại hoặc user không là member hiện tại.

## Transaction và quyền

Message mới, sequence và notification cùng transaction PostgreSQL. Sau khi cấp sequence,
khóa SHARE các membership recipient được match; leave đã commit thì không có recipient,
leave đến sau phải chờ transaction kết thúc. Retry idempotent không tạo notification,
không phát lại event; payload khác với cùng key vẫn 409.

Unique `(RecipientId, MessageId, Type)`, các FK và index recipient/thời gian/id đã có trong
migration đầu tiên; **không cần thay schema hoặc migration mới**. Test lỗi SaveChanges của
notification xác minh message, notification và counter đều rollback.

List/count/read/read-all luôn scope bằng JWT sub. ID không tồn tại và ID thuộc người khác
cùng trả 404 `notification_not_found` khi mark read. Không nhận recipient/userId từ client.
Preview plain text tối đa 200 UTF-16 code units chỉ truy vấn nếu vẫn có RoomMember, kể cả
phòng public. Sau leave preview=null; ID notification/room/message và read-state vẫn được
giữ để user quản lý lịch sử notification của mình. Không trả room name hoặc nội dung khác
khi mất quyền. Snapshot list kiểm tra membership và nội dung trong cùng REPEATABLE READ:
request được phép trước leave có thể hoàn tất; request bắt đầu sau leave không có preview.
Mở room hoặc đọc message từ notification vẫn phải qua API kiểm tra membership.

## REST

Tất cả cần Bearer, JSON camelCase, thời gian ISO UTC, lỗi ProblemDetails, Cache-Control no-store.

| Endpoint | Kết quả |
|---|---|
| GET `/api/notifications?cursor=...&limit=20` | `{items,nextCursor,hasMore}`; limit 1–100, mới nhất trước theo createdAtUtc rồi id giảm dần |
| GET `/api/notifications/unread-count` | `{count}`; tính cả notification không còn quyền mở phòng |
| PUT `/api/notifications/{id}/read` | 204; conditional UPDATE giữ readAtUtc đầu tiên khi retry/concurrent |
| PUT `/api/notifications/read-all` | 204; một UPDATE atomic cho notification chưa đọc của caller tại snapshot statement |

DTO: `{id,roomId,messageId,type:"mention",createdAtUtc,readAtUtc,preview}`.
Cursor gắn với caller; không thể dùng cursor user khác, không offset pagination.
Read-all không đánh dấu những notification được insert sau snapshot của UPDATE.

## Real-time và multi-tab

| Event | Payload | Đích |
|---|---|---|
| NotificationCreated | NotificationDto + eventId/version, **preview luôn null** | Clients.User(recipientId) |
| NotificationRead | `{notificationId,readAtUtc,eventId,version}` | Clients.User(callerId) |

Outbox ghi cùng transaction với tạo notification hoặc cập nhật trạng thái đọc.
Worker publish sau commit với timeout 5 giây và retry/backoff; payload thêm eventId/version.
Log chỉ eventId/attempt/exception type, không nội dung/token. Không cần SubscribeRoom để nhận.
Hai connection cùng JWT sub đều nhận; user khác không nhận. Mỗi read/read-all hợp lệ
vẫn tạo invalidation để đồng bộ tab, kể cả khi đã đọc. Worker có thể phát lại cùng eventId.

Với read-all, `notificationId=null` là **invalidation**: các tab phải refetch list/count,
không đánh dấu mọi item hiện có đã đọc vì item mới có thể đến đồng thời. Với read một item,
client merge read-state đơn điệu (đã đọc không quay về chưa đọc), rồi refetch count. Event
created có thể đến sau event read; không để readAtUtc=null ghi đè trạng thái đã đọc đã biết.
Khi login/reconnect, lấy list/count từ REST; database là nguồn chính thức cho user offline.
Event metadata không chứa preview nên không lộ chat khi leave xảy ra sau commit trước publish.

Backend hiện một instance, có [transactional outbox](transactional-outbox.md), không
exactly-once hoặc hàng đợi offline. REST vẫn phục hồi dữ liệu. Frontend có
[panel, badge và đồng bộ nhiều tab](frontend-notifications.md).

## Kiểm tra

Docker đang chạy, từ root:

```powershell
dotnet test backend/MiniChat.slnx -c Release --logger trx
```

Integration tests dùng PostgreSQL Testcontainers và migrations thật: mention/boundary/case,
self/outsider, retry đồng thời, rollback, cursor/ownership/read-all, preview sau leave,
offline persistence và hai SignalR connections nhận created/read mà không subscribe phòng.
Chạy API theo README, đăng nhập hai user, tạo phòng/thêm member; gửi `@username` qua REST,
sau đó dùng token recipient gọi list/count và hai PUT trên để chạy thử.
