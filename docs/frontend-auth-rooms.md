# Frontend auth và phòng

Frontend dùng React Router 8.4.0 (pin exact), API client tập trung và session trong memory. Không có mock API hoặc dữ liệu phòng mẫu trong runtime. Chỉ test Vitest mock fetch để mô phỏng lỗi/response xác định được.

## Chạy local

1. Chuẩn bị PostgreSQL, migrations và JWT theo [auth](auth.md) và [persistence](persistence.md).
2. Chạy backend `dotnet run --project backend/src/MiniChat.Api --launch-profile http` (localhost:5080).
3. Tại thư mục frontend:

```powershell
npm ci
npm run dev
```

Mở http://localhost:5173. Vite proxy `/api` tới localhost:5080. Đăng ký, đăng nhập, tạo phòng; mở tài khoản khác trong tab khác để khám phá/join phòng public. Owner phòng private thêm user bằng username. Sidebar và danh sách thành viên dùng cursor từ API, có nút tải thêm.

Nếu cần API origin khác, đặt `VITE_API_BASE_URL` trước khi chạy/build (ví dụ https://api.example.com), cấu hình CORS backend cho exact origin frontend. Biến VITE là public, không đặt JWT signing key/password/secret ở đó. Production cần reverse proxy `/api` tới backend hoặc dùng API base URL; route frontend như `/chat/rooms/...` phải fallback index.html. Vite dev proxy không được đóng gói vào production build.

## Route và chức năng

- `/register`: đăng ký, validate username/password, xử lý duplicate, thành công chuyển login.
- `/login`: đăng nhập bằng backend thật; username/user ID dùng từ response server.
- `/chat`: cần authentication, sidebar các phòng đã tham gia, tài khoản, đăng xuất.
- `/chat/explore`: phòng công khai, join/mở phòng.
- `/chat/new`: tạo public/private.
- `/chat/rooms/:roomId`: metadata và members thật, leave (có xác nhận), owner thêm member private.

Có loading, empty, error và retry tách biệt. Lỗi ProblemDetails được map sang tiếng Việt, không render raw exception/detail. API 503 khi leave được giải thích là membership có thể đã xóa nhưng cleanup/event chưa xong; người dùng có thể retry. Danh sách được refresh sau thao tác membership. Lỗi room bị giới hạn quyền được hiển thị an toàn.

## Session và giới hạn

Access token và expiresAtUtc chỉ nằm trong memory module; không localStorage, sessionStorage, cookie, URL hoặc log. Mỗi tab có session riêng. Reload/đóng tab yêu cầu đăng nhập lại. Không có refresh token. API client gửi Bearer và credentials: omit.

Timer theo expiresAtUtc dọn session; kiểm tra lại khi focus/visibility trở lại và trước/sau API request để xử lý tab bị ngủ. API trả 401 dọn session và redirect login. Response 401 cũ không được xóa một session mới đã thay thế nó. Lỗi mạng/5xx không tự logout. Request đọc bị hủy khi unmount/đổi phòng; response của session cũ không được đưa vào session mới.

Bố cục desktop sidebar/content; mobile xếp dọc, danh sách sidebar cuộn được. Input có label, autocomplete và focus outline; button/link dùng bàn phím, skip link tới nội dung phòng. Tên/mô tả room render text, không raw HTML.

**Chưa triển khai frontend SignalR, gửi/đọc message, notification hoặc catch-up.** Status ghi rõ real-time chưa kết nối, chuông chỉ là vị trí thông báo chưa bật. Không hiển thị message/unread count giả. Việc thu hồi quyền ở tab khác được backend kiểm tra khi gọi API; frontend chưa nhận RoomAccessRevoked. Refresh danh sách/đổi phòng để đối soát; token vẫn hết hạn như bình thường.

## Kiểm tra

Trong frontend, chạy:

```powershell
npm ci
npm run lint
npm run typecheck
npm run build
npm test
```

Test React Testing Library/Vitest bao gồm login success/failure, protected deep-link, token expiry, API 401, giữ session khi lỗi mạng và retry, registration validation/duplicate và cursor pagination. Các test này không thay thế E2E trình duyệt với PostgreSQL; Playwright flow sẽ thuộc bước sau. Backend không thay đổi trong bước này.
