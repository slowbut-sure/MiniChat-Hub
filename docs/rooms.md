# Phòng chat

Đã triển khai REST tại `/api/rooms`. Tất cả endpoint cần Bearer JWT; OpenAPI Development tự khai báo Bearer cho các operation này. SignalR đã tích hợp, xem [signalr.md](signalr.md). Endpoint message đã có, xem [messages.md](messages.md).

| Method | Path | Input / kết quả |
| --- | --- | --- |
| POST | `/api/rooms` | `{name, description?, visibility: "public" hoặc "private"}` → 201 RoomDto, Location |
| GET | `/api/rooms/public` | `cursor?, limit?` → CursorPage<RoomDto>, chỉ metadata public |
| GET | `/api/rooms/mine` | `cursor?, limit?` → CursorPage<RoomDto>, lọc membership caller |
| GET | `/api/rooms/{roomId}` | 200 RoomDto, chỉ member |
| POST | `/api/rooms/{roomId}/join` | Không body → 204, chỉ public |
| POST | `/api/rooms/{roomId}/members` | `{username}` → 204, chỉ owner private |
| DELETE | `/api/rooms/{roomId}/membership` | 204; owner nhận 409 |
| GET | `/api/rooms/{roomId}/members` | `cursor?, limit?` → CursorPage<MemberDto>, chỉ member |

RoomDto: `id`, `name`, `description`, `visibility`, `ownerId`, `createdAtUtc`, `isMember`. MemberDto: `userId`, `username`, `joinedAtUtc`. Không trả Identity internals hoặc bộ đếm sequence. Owner lấy từ JWT, không nhận từ body. Tên phòng trim, 1–100 ký tự không toàn whitespace; description tối đa 500. Body có field lạ bị từ chối.

Danh sách dùng keyset cursor base64url: public/mine theo `(createdAtUtc DESC, id DESC)`, members theo `(joinedAtUtc DESC, userId DESC)`. `limit` mặc định 20, phạm vi 1–100. Response `{items, nextCursor, hasMore}`; lấy thêm một hàng để xác định hasMore. Cursor gắn loại query, caller cho mine, room cho members. Cursor không cấp quyền, không phải snapshot: join/leave có thể đổi kết quả. Sai cursor → 400 `invalid_cursor`.

## Quyền và tính nhất quán

Application xử lý policy; Controller chỉ binding/HTTP. Infrastructure thực hiện query/ghi PostgreSQL với CancellationToken. Tạo room và owner membership bằng một SaveChanges transaction, cùng thành công hoặc rollback. Join/add dùng INSERT tham số hóa với ON CONFLICT trên `(RoomId, UserId)`; retry và nhiều request đồng thời trả 204 nhưng chỉ có một membership, giữ thời điểm join ban đầu. Không đổi owner, visibility hoặc xóa phòng ở bước này.

RoomMember trong database quyết định quyền mỗi request, không dùng claim membership/cache. Public non-member được xem metadata trong danh sách public; chi tiết và members trả 403 `membership_required`. Private non-member và room không tồn tại trả cùng 404 `room_not_found`, kể cả join/add. Thành viên private tự join trả 403 `private_join_forbidden`. Member không phải owner thêm user trả 403 `owner_required`. Owner public thêm user trả 409 `private_room_required`. Chỉ owner private hợp lệ mới được lookup username (chuẩn hóa bằng Identity); không thấy user trả 404 `user_not_found`.

Leave của owner trả 409 `owner_cannot_leave`. Leave của non-member/missing/private lạ là 204 no-op. Sau leave hoàn tất, request mới kiểm tra lại database và không còn quyền đọc. Request đọc đã được cấp quyền trước một leave đồng thời có thể hoàn tất; không thu hồi response đang bay. Gửi tin đã kiểm tra membership và giữ row lock trong transaction; leave và subscription được phối hợp bằng gate trong memory, cleanup mọi tab sau delete. Integration test message kiểm tra từ chối đọc/gửi/retry sau leave qua HTTP.

## Chạy thử

1. Chuẩn bị PostgreSQL, áp dụng migration và cấu hình JWT theo [persistence](persistence.md) và [auth](auth.md).
2. Chạy `dotnet run --project backend/src/MiniChat.Api --launch-profile http`.
3. Đăng ký/đăng nhập hai tài khoản, dùng token owner gọi POST `/api/rooms` với `{"name":"Portfolio","visibility":"private"}`.
4. Dùng token owner gọi POST `/api/rooms/{id}/members` với username tài khoản thứ hai. Tài khoản đó đọc detail/members được; DELETE membership rồi đọc lại nhận 404. Thử public với POST join.
5. Chạy `dotnet test backend/MiniChat.slnx --configuration Release` (Docker Linux containers phải hoạt động). Test dùng migrations và PostgreSQL Testcontainers thật, không dùng dữ liệu giả.

Chưa có UI phòng, remove member, chuyển owner hoặc xóa phòng. Không thay đổi package hay schema trong bước này.

Leave hiện phát RoomAccessRevoked tới mọi tab của user. Cleanup/event lỗi trả 503 dù membership có thể đã xóa; xem [connection lifecycle](connection-lifecycle.md).
