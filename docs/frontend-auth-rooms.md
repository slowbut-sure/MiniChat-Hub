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

**Đã có gửi/đọc message qua REST và frontend SignalR; chưa notification hoặc catch-up.** Xem [connection manager](frontend-signalr.md). Status hiển thị trạng thái transport, chuông chỉ là vị trí thông báo chưa bật. RoomAccessRevoked dọn phòng đang mở, điều hướng về chọn phòng và làm mới danh sách. Backend vẫn kiểm tra quyền mỗi request; token hết hạn yêu cầu đăng nhập lại.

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

### Phòng và kiểm thử với hai tài khoản thật

Các thao tác create/join/leave cập nhật sidebar; thêm member tải lại danh sách thành viên.
Nút làm mới cho phòng của tôi, phòng public và thành viên giúp nhận thay đổi từ tài khoản
khác khi chưa có SignalR frontend. Chỉ owner của private room thấy form thêm member;
backend vẫn kiểm tra quyền mỗi request. Rời phòng thành công chuyển về `/chat`.
URL `/chat/rooms/:roomId` mở lại được trong session còn hiệu lực; reload vẫn mất session.
Submit có khóa đồng bộ và trạng thái disabled trong khi request đang chạy.

API public hiện không có tham số tìm kiếm. Ô lọc tìm tên/mô tả không phân biệt hoa thường
trong **các trang đã tải**, không tìm toàn bộ database. Nhấn Tải thêm để mở rộng phạm vi;
giao diện ghi rõ giới hạn này. Dữ liệu chỉ lấy từ `/api/rooms/public`, không trộn danh sách mine.

Từ repository root, với PowerShell 7, Docker, .NET và Node đã cài, sau `npm ci` trong frontend:

```powershell
./frontend/tests/run-live.ps1
```

Script tạo PostgreSQL riêng trên cổng ngẫu nhiên, secret ngẫu nhiên trong environment,
áp dụng migrations, chạy backend ở cổng 5089 (`-ApiPort` để đổi), rồi chạy
`npm exec vitest -- run --config vitest.live.config.ts`. Cuối cùng dừng backend và xóa
container/volume kiểm thử do script tạo, khôi phục environment; không dùng database local của bạn.
Suite opt-in `tests/rooms.live.tsx` dùng React Testing Library/jsdom với fetch HTTP thật,
hai tài khoản owner/member mới: tạo hai loại phòng, join, thêm member, mở lại URL,
ẩn thao tác owner, private không lọt public, leave và backend từ chối đọc/gửi sau leave.
Không stub response; đây là kiểm thử UI/API, chưa phải E2E trong trình duyệt thật hay kiểm tra CORS.
`npm test` vẫn chạy unit tests thông thường, không đòi backend đang chạy.
