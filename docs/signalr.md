# SignalR hiện tại

Hub `/hubs/chat` yêu cầu JWT. Application định nghĩa `IMessageEvents`; Api triển khai `SignalRMessageEvents` bằng `IHubContext<ChatHub>`. Domain/Application không tham chiếu SignalR hoặc ASP.NET Core. Gửi tin vẫn qua POST `/api/rooms/{roomId}/messages`; Hub không có SendMessage.

| Method/event | Đối số / payload | Tác động |
| --- | --- | --- |
| SubscribeRoom | Một UUID roomId | Kiểm tra RoomMember trong database, rồi thêm connection vào group server tạo |
| UnsubscribeRoom | Một UUID roomId | Gỡ chính connection; không xóa membership |
| RoomAccessRevoked | `{roomId}` | Thông báo thu hồi tới mọi tab của user; xem [lifecycle](connection-lifecycle.md) |
| MessageCreated | MessageDto | Phát tới group phòng sau khi lưu tin mới đã commit |

Client invoke `SubscribeRoom`, `roomId` (UUID string), không truyền object chứa roomId hoặc tên group. Group được server tạo `room:{roomId:D}`. Response method là `{success, data: {roomId} hoặc null, error: {code, message, traceId} hoặc null}`. Public non-member trả membership_required; private non-member/missing trả cùng room_not_found; UUID empty trả validation_failed. Lỗi vận hành trả service_unavailable với thông báo chung. Sai kiểu argument/không có method được SignalR trả transport invocation error an toàn; detailed errors tắt.

## JWT và browser

`IUserIdProvider` lấy claim sub, xác thực UUID khác empty và chuẩn hóa dạng D. Nhiều connection cùng user có cùng SignalR UserIdentifier. Username không dùng làm định danh. Không thêm notification hoặc user-group ở bước này.

REST và negotiate dùng Authorization Bearer. WebSocket/SSE browser có thể dùng query access_token, chỉ khi path chính xác `/hubs/chat` và không có Authorization header. Query token bị bỏ qua tại `/hubs/chat/negotiate`, mọi REST endpoint và path khác. Không đọc token từ query theo prefix rộng. Cấu hình `CloseOnAuthenticationExpiration = true` tại MapHub đóng transport khi JWT hết hạn. Không có refresh token; đăng nhập lại để kết nối tiếp.

CORS giữ exact allowlist và không bật credentials/cookie. Browser SignalR client cần `withCredentials: false` vì bản này chỉ dùng JWT, chạy một instance, không có cookie sticky-session. Ví dụ sử dụng khi frontend được triển khai (chưa cài package/frontend ở bước này):

```typescript
import * as signalR from '@microsoft/signalr'

const connection = new signalR.HubConnectionBuilder()
  .withUrl(`${apiOrigin}/hubs/chat`, {
    accessTokenFactory: () => accessToken,
    withCredentials: false,
  })
  .withAutomaticReconnect()
  .build()

connection.on('MessageCreated', message => {
  // Upsert theo id/sequence, render content như text; không log content/token.
  receiveMessage(message)
})
await connection.start()
const result = await connection.invoke('SubscribeRoom', roomId)
if (result.success) {
  // REST catch-up sau ack; reconnect cũng phải subscribe rồi catch-up lại.
  await catchUp(roomId)
}
await connection.invoke('UnsubscribeRoom', roomId)
```

Không tự động reconnect vô hạn khi token hết hạn. Frontend phải yêu cầu đăng nhập lại và lấy token mới; đoạn ví dụ không phải UI hoàn chỉnh.

## Commit và lỗi phát

MessageService chờ IMessageStore hoàn tất commit. Chỉ result.Created=true mới gọi publisher; retry idempotent không phát lại. Publisher dùng timeout 5 giây độc lập với request-aborted token, bắt lỗi vận chuyển và chỉ ghi message ID, room ID, exception type. Không log exception object/message, query, token hoặc content. REST vẫn trả 201/200 và DTO đúng với dữ liệu đã lưu nếu HTTP connection còn sống. Gửi thất bại trước commit không phát event.

SignalR send thành công không phải xác nhận client đã xử lý. Không bảo đảm mọi event được phát: process có thể chết sau commit trước publish; lỗi publish có thể làm mất event; nhiều publisher có thể đến khác thứ tự sequence. Không có outbox, broker hoặc retry event nền. Database là nguồn dữ liệu chuẩn; REST afterSequence/catch-up khôi phục event bị mất. Nếu mất HTTP response, retry cùng clientMessageId để biết kết quả lưu; retry không sửa việc mất event cho các client khác.

## Subscription và leave

Registry chỉ nằm trong memory và giữ connection → user/rooms/abort. Một gate dùng chung cho subscribe, unsubscribe, disconnect và REST leave, ngăn subscribe kiểm tra quyền cũ rồi thêm group sau leave. Gate toàn instance là lựa chọn đơn giản, có giới hạn throughput khi nhiều subscription/leave đồng thời; không giữ transaction DB khi gọi SignalR.

REST leave giữ gate, xóa membership rồi gỡ tất cả connection của user khỏi group phòng. Cleanup sau delete không phụ thuộc request cancellation. Nếu remove group lỗi/timeout, yêu cầu abort connection bị ảnh hưởng, giữ entry đến disconnect/cleanup và trả 503 subscription_cleanup_failed. Không coi yêu cầu abort là cleanup đã hoàn tất. Lỗi phát RoomAccessRevoked trả 503 revocation_event_failed sau khi membership/group đã thu hồi; xem [lifecycle](connection-lifecycle.md). Unsubscribe chỉ gỡ một connection. Event in-flight trước cleanup có thể đến muộn; UI phải bỏ qua phòng đã rời. Connection mới/reconnect không tự có room subscription.

Restart mất registry/group. Chỉ hỗ trợ **một backend instance**, không backplane/Redis/multi-replica. Thay đổi membership trực tiếp bằng SQL ngoài luồng API không được registry quan sát; mọi thao tác membership của ứng dụng phải đi qua use case. Không lưu Connection entity.

## Chạy và kiểm thử

Cấu hình PostgreSQL/JWT như [auth](auth.md), [messages](messages.md), rồi:

```powershell
dotnet run --project backend/src/MiniChat.Api --launch-profile http
dotnet test backend/MiniChat.slnx -c Release --logger trx
```

Test tích hợp dùng SignalR .NET client 10.0.13, WebSocket trên WebApplicationFactory/TestServer và PostgreSQL Testcontainers thật. Kiểm tra JWT header/query, đường dẫn query token, expiry đóng connection, quyền private/public, mapping sub, subscribe/unsubscribe, leave nhiều tab, reconnect/catch-up, event DTO sau commit, không phát retry và publisher lỗi vẫn trả kết quả đã lưu. Không kiểm thử browser UI trong bước này.

HTTP application log chỉ ghi route template. Production proxy/load balancer cũng phải bỏ query string hoặc redact access_token, không bật HTTP body/token logging. Cấu hình framework hiện tại không ghi request URL ở Information và không bật EF sensitive-data logging.

Tham chiếu: [SignalR authentication .NET 10](https://learn.microsoft.com/en-us/aspnet/core/signalr/authn-and-authz?view=aspnetcore-10.0), [SignalR configuration .NET 10](https://learn.microsoft.com/en-us/aspnet/core/signalr/configuration?view=aspnetcore-10.0).
