# Hợp đồng REST hiện tại

Auth tại `/api/auth`, xem [auth.md](auth.md); phòng tại `/api/rooms`, xem [rooms.md](rooms.md); tin nhắn xem [messages.md](messages.md); notification tại `/api/notifications`, xem [notifications.md](notifications.md). Tất cả đã triển khai. JSON camelCase, ID UUID, timestamp ISO 8601 UTC, sequence chuỗi thập phân. Endpoint cần xác thực dùng `Authorization: Bearer <accessToken>`.

## Endpoint

| Method | Path | Input | Thành công / output |
| --- | --- | --- | --- |
| POST | `/api/auth/register` (absolute) | `{username, password}` | `201 UserDto`; chưa cấp token |
| POST | `/api/auth/login` (absolute) | `{username, password}` | `200 {accessToken, tokenType: "Bearer", expiresAtUtc, user: UserDto}` |
| GET | `/api/auth/me` (absolute) | — | `200 UserDto` |
| POST | `/api/rooms` | `{name, description?, visibility: "public" hoặc "private"}` | `201 RoomDto`; Location `/api/rooms/{id}` |
| GET | `/api/rooms/public` | `cursor?, limit?` | `200 CursorPage<RoomDto>` |
| GET | `/api/rooms/mine` | `cursor?, limit?` | `200 CursorPage<RoomDto>` |
| GET | `/api/rooms/{roomId}` | — | `200 RoomDto`; chỉ member |
| POST | `/api/rooms/{roomId}/join` | Không body | `204`; chỉ public, idempotent |
| POST | `/api/rooms/{roomId}/members` | `{username}` | `204`; owner của private, idempotent |
| DELETE | `/api/rooms/{roomId}/membership` | — | `204`; owner bị chặn; partial failure `503`, xem [lifecycle](connection-lifecycle.md) |
| GET | `/api/rooms/{roomId}/members` | `cursor?, limit?` | `200 CursorPage<MemberDto>`; chỉ member |
| POST | `/api/rooms/{roomId}/messages` | `{content, clientMessageId}` | `201 MessageDto`; retry trả `200 MessageDto` cũ |
| GET | `/api/rooms/{roomId}/messages` | `beforeSequence?` hoặc `afterSequence?`, `throughSequence?`, `limit?` | `200 MessagePage` |
| GET | `/api/notifications` | `cursor?, limit?` | `200 CursorPage<NotificationDto>` |
| GET | `/api/notifications/unread-count` | — | `200 {count}` |
| PUT | `/api/notifications/{id}/read` | Không body | `204`; idempotent, giữ thời điểm đọc đầu tiên |
| PUT | `/api/notifications/read-all` | Không body | `204`; đánh dấu các notification hiện có đã đọc |

Không có REST endpoint gửi SignalR event trực tiếp. Không có Hub.SendMessage. Register trùng username đã chuẩn hóa trả `409 username_taken`. Login sai username/password trả cùng `401 invalid_credentials`, không cho biết username có tồn tại hay không. Server quyết định thời hạn JWT và trả `expiresAtUtc`; client không tự suy đoán thời hạn.

## DTO

| DTO | Fields |
| --- | --- |
| UserDto | `id`, `username` |
| RoomDto | `id`, `name`, `description` (string/null), `visibility`, `ownerId`, `createdAtUtc`, `isMember` (theo caller) |
| MessageDto | `id`, `roomId`, `sender: {id, username}`, `content`, `createdAtUtc`, `clientMessageId`, `sequence` |
| NotificationDto | `id`, `type: "mention"`, `roomId`, `messageId`, `createdAtUtc`, `readAtUtc` (string/null), `preview` (string/null) |
| CursorPage<T> | `items`, `nextCursor` (string/null), `hasMore` |
| MessagePage | `items: MessageDto[]`, `hasMore`, `nextBeforeSequence` (string/null), `nextAfterSequence` (string/null), `highWatermarkSequence` |

Không trả password hash, Identity internals, navigation property hoặc EF entity. REST notification chỉ trả preview khi caller còn membership; event NotificationCreated có preview=null. Hợp đồng validate độ dài/nội dung theo [phạm vi](project-scope.md). Unknown room/user/permission theo [quyền](permissions.md).

Ví dụ payload gửi tin (các UUID chỉ minh họa định dạng hợp đồng):

```json
{
  "content": "Chào @an_nguyen",
  "clientMessageId": "ecbdbebe-7095-42ba-b684-296ac4e23377"
}
```

Client tạo UUID mới cho một lần gửi mới và giữ cùng UUID/content khi retry do timeout, mất mạng hoặc kết quả chưa rõ. Khóa idempotency có phạm vi `(callerId, clientMessageId)` trên tất cả phòng, giữ suốt vòng đời message. Retry vẫn phải thỏa quyền membership hiện tại; khác roomId hoặc content trả `409 idempotency_conflict`. Notification và broadcast không được tạo lại trên retry đã lưu.

## Cursor danh sách

Danh sách public/mine và notification sắp xếp mới nhất trước theo `(CreatedAtUtc DESC, Id DESC)`; cursor opaque base64url chứa tuple cuối và loại query/filter, server validate, không dùng offset. Cursor không cấp quyền truy cập; mỗi request vẫn lọc theo caller. `limit` mặc định 20, tối đa 100; ngoài 1–100 trả `400`. Không có filter `unreadOnly` ở bản hiện tại. `nextCursor=null` nếu không còn trang.

Cursor không phải snapshot dài hạn: join/leave, phòng mới hoặc read-state mới có thể thay đổi tập kết quả; client refresh trang đầu khi cần. Cursor sai định dạng hoặc sai filter trả `400 invalid_cursor`.

## Lịch sử và đồng bộ message

`limit` mặc định 50, tối đa 100. Cursor sequence là số nguyên không âm biểu diễn bằng chuỗi thập phân (query string), không dùng timestamp để đồng bộ. `beforeSequence` nếu có phải dương; `afterSequence` có thể là `"0"`. Không truyền cả before và after. `throughSequence` chỉ được dùng với after, phải lớn hơn hoặc bằng after. Tham số sai trả `400 validation_failed`.

- Không truyền cursor: lấy N tin mới nhất, rồi trả `items` theo sequence tăng dần để UI hiển thị.
- `beforeSequence=S`: chọn tin có sequence `< S`, lấy N tin gần S nhất, trả tăng dần. `nextBeforeSequence` là sequence nhỏ nhất đã trả nếu còn tin cũ hơn; `nextAfterSequence=null`.
- `afterSequence=S`: chọn tin `> S` và `<= highWatermarkSequence`, lấy N tin đầu tiên tăng dần. `nextAfterSequence` là sequence lớn nhất đã trả nếu còn tin trong mốc trên; `nextBeforeSequence=null`.
- Request đầu chụp counter hiện tại đã commit làm `highWatermarkSequence`. Khi phân trang catch-up, client giữ mốc này bằng `throughSequence` để không đuổi theo dòng tin mới vô hạn; server từ chối mốc lớn hơn counter hiện tại. Room rỗng trả `"0"` và items rỗng.
- `hasMore` áp dụng theo hướng query trong giới hạn đã nêu, dùng truy vấn thêm một phần tử; cursor tiếp theo null khi hết. Khi trang rỗng không tự tăng cursor qua dữ liệu chưa đọc.

Mỗi request kiểm tra membership và đọc page trong một snapshot database nhất quán; có thể dùng read-only Repeatable Read để counter và page không lệch nhau. Thứ tự chuẩn là sequence, không phải thời gian nhận event hoặc `createdAtUtc`. Tải trang đầu là chế độ hiển thị lịch sử gần nhất, không tự động tải toàn bộ quá khứ.

## ProblemDetails

Lỗi REST trả `application/problem+json`, gồm `type`, `title`, `status`, `detail` (an toàn), `instance` (path không query), extension `code`, `traceId`, `correlationId`; validation thêm `errors` map tên field → mảng thông báo. `type` dùng `about:blank` ở bản đầu, client phân nhánh bằng `code`, không bằng nội dung title/detail. Nền tảng hiện có và code mặc định được mô tả trong [api-foundation.md](api-foundation.md); code nghiệp vụ bên dưới được bổ sung cùng từng tính năng.

```json
{
  "type": "about:blank",
  "title": "Membership required",
  "status": 403,
  "detail": "Join this public room before accessing messages.",
  "instance": "/api/rooms/7e441319-38d4-4e79-8d0d-2c233d912227/messages",
  "code": "membership_required",
  "traceId": "w3c-trace-id",
  "correlationId": "request-correlation-id"
}
```

| Status | Code dự kiến |
| --- | --- |
| 400 | `validation_failed`, `invalid_cursor` |
| 401 | `unauthorized`, `invalid_credentials` |
| 403 | `membership_required`, `owner_required` |
| 404 | `room_not_found`, `user_not_found`, `notification_not_found` |
| 409 | `username_taken`, `owner_cannot_leave`, `private_room_required`, `idempotency_conflict` |
| 413 / 429 | `request_too_large` / `rate_limited` |
| 500 / 503 | `internal_error` / `service_unavailable`, `subscription_cleanup_failed`, `revocation_event_failed` |

Không trả stack trace, SQL, connection string, token, password hoặc echo content vào error/log. Middleware chuẩn hóa cả auth/model-binding errors về ProblemDetails; response không body của Hub handshake không thuộc REST contract này.
