# Connection lifecycle — một backend instance

Registry singleton trong Api có hai chỉ mục: `UserId → HashSet<ConnectionId>` và `ConnectionId → {UserId, Rooms, Abort}`. Mọi đọc/ghi đều nằm trong một gate `SemaphoreSlim` dùng chung; Hub chỉ chuyển tiếp lời gọi, không lưu trạng thái connection trong thuộc tính. UserId là UUID từ JWT sub; ConnectionId chỉ tồn tại trong một lần kết nối, không phải định danh user lâu dài. Không lưu Connection entity trong PostgreSQL.

## Đồng bộ

Gate bảo vệ connect/disconnect, subscribe/unsubscribe, REST join/add/leave. Một gate toàn instance đủ đơn giản cho portfolio và không tích lũy semaphore theo user/room. Chi phí: thao tác membership/subscription ở các phòng khác nhau có thể chờ nhau; cleanup timeout tối đa 5 giây mỗi connection và phát sự kiện tối đa 5 giây. Gửi/đọc message không lấy gate này; quyền và transaction vẫn dựa trên database. Không giữ transaction database khi gọi SignalR.

Subscribe giữ gate từ lúc kiểm tra RoomMember trong database đến khi AddToGroup hoàn tất. Leave giữ cùng gate xuyên suốt xóa membership, cleanup và phát RoomAccessRevoked:

- Subscribe thắng trước: connection được thêm group rồi leave gỡ nó.
- Leave thắng trước: subscribe kiểm tra membership mới và bị từ chối.
- Join/add lại sau leave là cấp membership mới hợp lệ; connection vẫn phải subscribe lại. Gate cũng tuần tự hóa những thao tác này, tránh join lại giữa delete và event.

```mermaid
sequenceDiagram
    participant Tab as Tab A/B
    participant API as REST leave
    participant Gate as Shared gate / registry
    participant DB as PostgreSQL
    participant Hub as SignalR
    API->>Gate: Acquire
    API->>DB: Delete RoomMember
    DB-->>API: Completed
    API->>Gate: Lookup every connection of user
    Gate->>Hub: Remove each subscribed connection from room group
    Gate->>Hub: RoomAccessRevoked({roomId}) to all user connections
    API->>Gate: Release
    API-->>Tab: 204 or explicit 503 partial failure
    Tab->>Gate: SubscribeRoom waits for gate
    Gate->>DB: Check current membership
    DB-->>Tab: Access denied after leave
```

## Lifecycle

| Tình huống | Kết quả |
| --- | --- |
| Nhiều tab cùng user | Mỗi tab có entry/Rooms riêng; cùng nằm trong chỉ mục user |
| Một tab disconnect | Xóa riêng entry đó, gỡ khỏi user index; chỉ xóa user index khi không còn connection |
| UnsubscribeRoom | Chỉ gỡ phòng khỏi connection gọi; không thay membership/tab khác |
| REST leave | Delete membership; gỡ mọi subscription phòng của user; gửi event tới mọi connection user, kể cả tab chưa subscribe |
| Reconnect | Connection mới có tập Rooms rỗng; phải subscribe và REST catch-up lại |
| Callback disconnect lặp | No-op an toàn, không xóa connection mới hoặc tab khác |

Các request đọc/gửi/retry mới sau leave bị từ chối bởi membership database, độc lập với việc client có nhận sự kiện hay không. Request đọc/event đang in-flight trước leave có thể hoàn tất muộn. UI phải bỏ trạng thái phòng đã rời; dữ liệu đã tải về thiết bị không thể thu hồi.

## RoomAccessRevoked

Event chính xác: `RoomAccessRevoked`, payload `{roomId}`; không mang tên/nội dung phòng private. Đích là snapshot tất cả ConnectionId của user đang được registry theo dõi, không gửi sang user khác. Chỉ phát khi lệnh delete hoàn tất (bao gồm retry leave no-op). Nếu delete lỗi/hủy với kết quả commit không chắc chắn, vẫn cleanup để đóng quyền nhận event nhưng không phát thông báo khẳng định membership đã xóa.

Retry leave có thể phát lại RoomAccessRevoked: client phải xử lý idempotent theo roomId. Không có client acknowledgment; SignalR send thành công không chứng minh mọi tab đã nhận/xử lý. Disconnect/restart có thể làm mất event; khi reconnect phải tải lại `/api/rooms/mine` và subscribe theo membership hiện tại. Khi nhận event sau một lần rejoin mới, client nên đối soát membership thay vì suy luận thứ tự network là thứ tự nghiệp vụ.

```typescript
connection.on('RoomAccessRevoked', ({ roomId }) => {
  stopRoomSynchronization(roomId)
  removeRoomFromLocalState(roomId)
  // Refresh membership để đối soát nếu có leave/rejoin ở tab khác.
})
```

Đây là hướng dẫn tích hợp, chưa triển khai frontend.

## Lỗi và ý nghĩa response

| Kết quả | HTTP leave | Điều đã biết |
| --- | --- | --- |
| Delete, group cleanup, event send hoàn tất | 204 | Backend đã xử lý; không cam kết delivery/ack tại client |
| Remove group lỗi/timeout | 503 `subscription_cleanup_failed` | Membership có thể đã xóa; cleanup chưa hoàn tất; đã thử abort connection |
| Cleanup xong nhưng event send lỗi | 503 `revocation_event_failed` | Membership đã xóa, quyền group đã gỡ; thông báo UI chưa gửi được |
| Delete lỗi/hủy | Lỗi REST tương ứng nếu connection còn sống | Không khẳng định rollback hay commit; cleanup vẫn được thử |

Khi một connection cleanup lỗi, tiếp tục các connection khác và vẫn thử gửi event. Abort là yêu cầu ngắt, không phải xác nhận đã ngắt: registry giữ entry/Rooms đến khi OnDisconnected hoặc retry cleanup thành công. Nếu Abort cũng lỗi, log chỉ exception type và trả 503; **không khẳng định thu hồi hoàn toàn**. Connection đó có thể còn trong group cho tới khi cleanup/retry/disconnect thành công. Client nên dừng dùng phòng ngay, retry DELETE với backoff và đối soát danh sách; lỗi lặp cần kiểm tra vận hành/đóng connection bị kẹt. Không tự cấp lại membership để che lỗi.

Cleanup/event sau delete không dùng request-aborted token, nên HTTP caller đóng tab không hủy cleanup. Lỗi chứa mã an toàn, không log exception message, token hoặc chat content. Nếu cả cleanup và event lỗi thì ưu tiên mã cleanup; cả hai được ghi log an toàn.

## Giới hạn nhiều instance

Registry/gate chỉ bao quát connection của **một process**. Chạy nhiều replica khiến leave ở instance A không gỡ được group của user tại B và không đồng bộ subscribe/leave giữa A/B. Sticky session, outbox hoặc chỉ thêm backplane không tự giải quyết race phân quyền này. Cần điều phối thu hồi xuyên instance và ownership connection trước khi scale-out; chưa có Redis, broker hoặc distributed lock. Outbox message vẫn phát qua gate để loại các connection đã bị thu hồi.

Restart làm mất registry; client phải kết nối lại, tải membership từ database và catch-up. Không có durable RoomAccessRevoked; process chết sau delete trước cleanup/event có thể làm mất thông báo. Không hỗ trợ sửa membership trực tiếp bằng SQL ngoài use case API.

## Kiểm thử và chạy thử

```powershell
dotnet run --project backend/src/MiniChat.Api --launch-profile http
dotnet test backend/MiniChat.slnx -c Release --logger trx
```

Chuẩn bị PostgreSQL/JWT theo [auth](auth.md), kết nối theo [SignalR](signalr.md). Mở hai client dùng cùng token, subscribe cùng phòng public đã join; disconnect một client rồi xác minh client còn lại vẫn nhận MessageCreated. Mở thêm tab không subscribe; REST DELETE membership và kiểm tra cả các tab còn hoạt động nhận RoomAccessRevoked, đọc/gửi/subscribe tiếp bị từ chối.

Integration tests dùng PostgreSQL và WebSocket, gồm multi-tab/idle tab, disconnect, reconnect, barrier subscribe-vs-leave, event failure/retry, remove-group failure và fault injection Abort lỗi. Không thay schema/package, không thêm frontend hoặc đa instance.
