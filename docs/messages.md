# Tin nhắn REST

Đã triển khai POST/GET `/api/rooms/{roomId}/messages`, cần Bearer JWT và membership hiện tại trong database. SignalR MessageCreated đã được tích hợp sau commit, xem [signalr.md](signalr.md). Mention notification được lưu cùng transaction và phát sau commit, xem [notifications.md](notifications.md). OpenAPI Development có request/response và Bearer security cho hai operation.

## Gửi

Body chỉ gồm `content` và `clientMessageId` (UUID khác empty). Server lấy sender từ JWT, tự tạo id, thời gian UTC và sequence. Field ngoài contract (kể cả senderId, createdAtUtc, id, sequence) trả 400. Dùng MessageContent: giữ nguyên plain text, không trim hoặc render HTML; không null/whitespace; tối đa 2.000 UTF-16 code units. U+0000 bị từ chối vì PostgreSQL text không lưu được ký tự này. Frontend sau này phải render content như text, không dùng HTML injection.

- Thành công mới: 201 MessageDto.
- Retry cùng sender + clientMessageId + roomId + content chính xác (kể cả whitespace): 200 với bản ghi cũ, không tăng counter.
- Key cũ với room/content khác: 409 `idempotency_conflict`, không trả payload cũ trong lỗi.
- Key có phạm vi toàn bộ phòng của cùng sender. Hai sender có thể dùng cùng clientMessageId.
- Retry cũng phải còn membership; không được dùng key để đọc lại tin sau leave.

MessageDto gồm `id`, `roomId`, `sender: {id, username}`, `content`, `createdAtUtc`, `clientMessageId`, `sequence`. Sequence là chuỗi thập phân để tránh mất precision trong JavaScript. Thời gian ISO 8601 UTC được đọc lại từ database để retry giữ đúng độ chính xác timestamp đã lưu.

## Transaction và cạnh tranh

Infrastructure mở transaction READ COMMITTED; khóa dòng RoomMember bằng FOR SHARE rồi kiểm tra quyền bằng Application RoomService. Khóa giữ đến commit, nên DELETE membership phải chờ gửi đang thực hiện; nếu leave thắng trước thì gửi bị từ chối. Một join vừa xuất hiện sau truy vấn khóa không được dùng để cấp quyền gửi khi chưa giữ khóa; client có thể retry.

Tạo savepoint, gọi bộ cấp sequence UPDATE ChatRooms counter RETURNING hiện có, rồi INSERT Messages ON CONFLICT (SenderId, ClientMessageId) DO NOTHING. Unique constraint database quyết định bản ghi thắng, không dựa trên pre-check. Row lock counter giữ tới commit nên mỗi phòng có thứ tự commit theo sequence; không dùng MAX+1.

Nếu duplicate, rollback về savepoint để hoàn tác counter và đọc bản ghi thắng ở snapshot READ COMMITTED mới; so sánh payload bằng ordinal và roomId. Membership lock đã lấy trước savepoint vẫn được giữ. Nếu khác payload hoặc bất kỳ bước nào lỗi, transaction rollback. Tin mới ghi MessageCreated và NotificationCreated vào outbox cùng transaction; retry không tạo record mới. Worker phát sau commit và có thể phát lại cùng eventId khi retry/crash; lỗi phát không đổi kết quả lưu. Xem [outbox](transactional-outbox.md).

## Lịch sử và catch-up

GET nhận `beforeSequence` hoặc `afterSequence`, `limit` mặc định 50, từ 1 đến 100. Không dùng cả before/after. Before phải > 0, after >= 0; số phải nằm trong Int64. Sai input trả 400 ProblemDetails.

Response: `{items, hasMore, nextBeforeSequence, nextAfterSequence, highWatermarkSequence}`. Mọi trang trả items theo sequence **tăng dần**:

- Không cursor: chọn N tin mới nhất rồi đảo thứ tự để hiển thị.
- `beforeSequence=S`: chọn N tin gần nhất có sequence < S; nextBeforeSequence là sequence nhỏ nhất đã trả khi còn tin cũ.
- `afterSequence=S`: chọn N tin đầu có sequence > S và <= highWatermarkSequence; nextAfterSequence là sequence lớn nhất đã trả khi còn tin trong mốc đó.
- Cursor tiếp theo null khi hết trang; lấy thêm một hàng để xác định hasMore. Trang rỗng không tự đẩy cursor. Phòng rỗng có watermark `"0"`.
- Catch-up có thể giữ mốc từ trang đầu bằng `throughSequence`; chỉ dùng cùng after, phải >= after và <= counter hiện tại. Tin mới sau mốc sẽ được lấy ở đợt catch-up tiếp theo. Nếu không truyền through, mỗi request chụp counter hiện tại.

Đọc bằng transaction REPEATABLE READ: kiểm tra membership, counter và page trong cùng snapshot. Request được phép trước một leave đồng thời có thể hoàn tất; request bắt đầu sau leave sẽ bị từ chối. Public non-member nhận 403 membership_required; private non-member/missing room cùng 404 room_not_found. Thiếu/sai token nhận 401.

## Chạy thử

Chuẩn bị PostgreSQL/migrations và JWT theo [persistence](persistence.md), [auth](auth.md); tạo/join phòng theo [rooms](rooms.md). Chạy API:

```powershell
dotnet run --project backend/src/MiniChat.Api --launch-profile http
```

Với Bearer token của member:

```http
POST /api/rooms/{roomId}/messages
Content-Type: application/json
Authorization: Bearer <accessToken>

{"content":"Chào mọi người","clientMessageId":"604f8729-f821-4877-9347-4a7319ed73cd"}
```

Gửi lại nguyên body nhận 200; đổi content nhưng giữ key nhận 409. GET `/api/rooms/{roomId}/messages?limit=20` để xem trang mới nhất; dùng nextBeforeSequence để tải cũ. GET `?afterSequence=0&limit=20` để bắt đầu catch-up và giữ highWatermarkSequence bằng throughSequence ở các trang sau.

Kiểm thử local (Docker Linux containers phải hoạt động):

```powershell
dotnet build backend/MiniChat.slnx -c Release
dotnet test backend/MiniChat.slnx -c Release --no-build --logger trx
```

Tests dùng PostgreSQL Testcontainers và migrations thật; gồm authorization/leave, input, retry/concurrent duplicate, conflict xuyên phòng, nhiều tin đồng thời, phân trang ổn định và catch-up có tin mới. Không đổi package/schema, chưa thêm UI; real-time được mô tả tại [signalr.md](signalr.md).
