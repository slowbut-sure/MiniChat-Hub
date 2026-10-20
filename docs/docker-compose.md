# Chạy toàn bộ MiniChat Hub bằng Docker Compose

Yêu cầu Docker Engine/Desktop chạy Linux containers và Docker Compose v2 hỗ trợ
`--wait`, `service_healthy`, `service_completed_successfully`. Không cần cài SDK
.NET hoặc Node trên host để chạy ứng dụng. Lần build đầu cần mạng tải image,
NuGet và npm. Các phiên bản SDK/Node/npm giữ nguyên của repository.

## 1. Clone

```sh
git clone https://github.com/slowbut-sure/MiniChat-Hub.git
cd MiniChat-Hub
```

## 2. Tạo cấu hình local

PowerShell 7, từ root (không ghi đè `.env` đang có):

```powershell
if (Test-Path .env) { throw 'Keep your existing .env; add missing settings manually.' }
$password = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$key = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
(Get-Content .env.example) -replace '^POSTGRES_PASSWORD=$', "POSTGRES_PASSWORD=$password" `
    -replace '^JWT_SIGNING_KEY_BASE64=$', "JWT_SIGNING_KEY_BASE64=$key" |
    Set-Content -Encoding utf8 .env
Remove-Variable password, key
docker compose config --quiet
```

Hoặc copy `.env.example` thành `.env` và điền hai secret ngẫu nhiên riêng biệt.
JWT key là Base64 của ít nhất 32 byte ngẫu nhiên. Không commit `.env`, không in
`docker compose config` đầy đủ vì output có secret. Secret chỉ được truyền vào
container lúc chạy; `.dockerignore` loại `.env*`, local config, chứng chỉ khỏi
build context. Người có quyền Docker vẫn đọc được environment container.

Mặc định browser truy cập `http://localhost:8080`. Nếu đổi cổng, sửa cả APP_PORT
và APP_ORIGIN; origin phải đúng scheme/hostname/port, không có dấu `/` cuối.
`127.0.0.1` và `localhost` là hai origin khác nhau. Với `.env` cũ, bổ sung JWT key,
APP_ORIGIN và các giá trị APP_* từ file mẫu, giữ nguyên password/database.

## 3. Khởi động database

```sh
docker compose up -d --wait postgres
docker compose build
```

PostgreSQL có volume `postgres-data` thuộc Compose project, lưu ở
`/var/lib/postgresql` theo PostgreSQL 18. Không publish cổng PostgreSQL hoặc backend
ra host. Healthcheck pg_isready là điều kiện trước khi chạy migration.
Đổi POSTGRES_PASSWORD không đổi password trong volume đã khởi tạo.

## 4. Áp dụng migrations

```sh
docker compose up --no-deps --abort-on-container-exit --exit-code-from migrations migrations
```

Chỉ tiếp tục khi exit code bằng 0. Job dùng EF Core tools đã pin, design-time
factory đọc cấu hình runtime và áp dụng migrations thật, không EnsureCreated.
Job tách biệt, không chạy trong entrypoint API. Image migration chứa SDK/tools;
image backend chỉ chứa runtime và output publish. Một operator chạy job này cho
mỗi đợt cập nhật schema; không chạy nhiều lệnh migration đồng thời.

## 5. Khởi động ứng dụng

```sh
docker compose up -d --wait backend frontend
docker compose ps -a
```

Compose yêu cầu migration kết thúc thành công trước backend, backend readiness
trước frontend. Nếu Compose khởi chạy lại job đã kết thúc, EF chỉ kiểm tra lịch sử
và không áp dụng lại migration đã có. Không migrate production trong API startup.
Healthcheck backend gọi `/health/ready`, frontend gọi `/health/web`; frontend
health chỉ kiểm tra web server, không thay thế backend readiness. Dependency chỉ
điều phối lúc khởi động, không tự hồi phục mọi lỗi database lúc chạy.

Mở [MiniChat Hub](http://localhost:8080). Backend chạy Production và non-root
(`APP_UID` của image Microsoft); không bật OpenAPI công khai.

## 6. Thử với hai tài khoản

1. Mở hai browser profile hoặc cửa sổ thường và incognito.
2. Đăng ký hai username khác nhau, đăng nhập ở từng cửa sổ.
3. A tạo phòng public; B tìm phòng public và tham gia.
4. A/B mở cùng phòng, gửi tin; phía kia nhận ngay không reload.
5. A gửi `@username_của_B`, kiểm tra chuông notification của B.
6. B tắt mạng tạm thời, A gửi thêm tin; bật mạng B và kiểm tra catch-up.

Token chỉ giữ trong memory: reload phải đăng nhập lại. Lịch sử lưu trong PostgreSQL.
`docker compose down` giữ volume. Không dùng `down --volumes` với dữ liệu muốn giữ.
Sau `down`, chạy lại bước 3–5; migration là idempotent.

## Proxy và giới hạn triển khai

Frontend build dùng URL tương đối (VITE_API_BASE_URL rỗng), nên cùng một image chạy
ở origin khác mà không cần bake địa chỉ API/secret. Nginx proxy nguyên path/query
`/api/*` và `/hubs/*` sang `backend:8080`; `/hubs/chat/negotiate` cũng được proxy.
HTTP/1.1, Upgrade/Connection, tắt buffering và timeout 90s hỗ trợ WebSocket.
Docker DNS được resolve lại để backend được recreate không giữ IP cũ.
SPA fallback hỗ trợ truy cập trực tiếp URL phòng.

Nginx access log chỉ có IP/method/status/duration, không URL/query/body. Error log
bị tắt vì thông điệp Nginx có thể chứa URL với access_token; đổi lại giảm thông tin
debug proxy. Backend giữ logging an toàn hiện có. Không bật debug/raw URL logging.

Compose mặc định bind frontend ở loopback cho local demo. Để public cần TLS ở
reverse proxy ngoài, APP_ORIGIN chính xác và quản lý secret/backup phù hợp.
Chưa tự cấu hình TLS/domain. Không thêm file compose.dev.yaml khi triển khai.
Backend vẫn một instance; HTTP quota theo IP hiện nhìn thấy IP Nginx nên các user
chia sẻ quota IP (login/register/global). Quota gửi tin theo user và Hub theo
connection vẫn riêng. Không tin header X-Forwarded-For từ client; triển khai public
cần cấu hình trusted proxy theo mạng thực tế trước khi dùng quota IP cho từng user.

Khi cập nhật schema trên dữ liệu thật: backup, review migration và dừng backend/
frontend nếu migration không tương thích phiên bản đang chạy, rồi thực hiện bước
build/migrate/start. Không xóa volume để giải quyết lỗi migration.

Tham khảo cấu hình [WebSocket Nginx](https://nginx.org/en/docs/http/websocket.html)
và [non-root .NET images](https://learn.microsoft.com/dotnet/core/docker/introduction).

## Kiểm thử trên Compose riêng

Dùng file env test với COMPOSE_PROJECT_NAME và APP_PORT riêng để tạo volume mới,
không dùng tên project mặc định hoặc volume sẵn có. Thực hiện bước 3–5 với
`docker compose --env-file .env.compose-test ...`.

Để chạy bộ browser test thật qua Nginx (cần Node/npm đúng phiên bản trên host):

```powershell
cd frontend
npm ci
npm exec playwright -- install chromium
$env:E2E_BASE_URL = 'http://localhost:18080' # origin của Compose test
npm exec playwright -- test
Remove-Item Env:E2E_BASE_URL
```

E2E_BASE_URL bỏ qua Vite dev server và dùng bản frontend production của Compose.
Tests tạo username/phòng riêng mỗi lần chạy. Dừng project test bằng `down` với đúng
`--env-file`; volume test được giữ để kiểm tra persistence, không xóa volume người dùng.

### Kết quả xác minh ngày 2026-10-20

- Build thành công cả backend runtime, migration image và frontend production.
- Compose chính và override development qua `config --quiet`; Nginx qua `nginx -t`.
- Volume mới riêng biệt: cả hai migrations áp dụng thành công, tất cả service
  dài hạn healthy; backend UID 1654, chỉ frontend publish cổng loopback.
- Frontend lint/typecheck đạt; 4 Playwright E2E đạt qua Nginx, gồm hai tài khoản,
  WebSocket/negotiate, chat, mention, reconnect/catch-up, revoke, typing/presence.
- Sau `down` rồi `up` (không xóa volume), giữ nguyên 8 users, 168 messages và
  2 migration records; migration chạy lại thành công, không áp dụng trùng.
- SPA deep link trả index.html; không thấy secret test trong image config/history.
  Build context loại `.env*`. Không dùng volume hiện có của người dùng để test.
