# MiniChat Hub

Ứng dụng chat nhóm phục vụ portfolio, thiết kế dùng ASP.NET Core .NET 10,
PostgreSQL và SignalR cùng React + TypeScript. Có authentication, phòng public/private,
chat real-time, catch-up, mention notifications, typing, presence và bộ kiểm thử
unit/integration/E2E. Docker Compose chạy frontend, backend và database cùng nhau.

## Chạy toàn bộ bằng Docker

Xem [hướng dẫn Docker Compose](docs/docker-compose.md): clone → tạo `.env` →
database → migrations → backend/frontend → thử chat hai tài khoản.
Compose chính chỉ mở web ở `http://localhost:8080`, không publish database/backend.
Không cần .NET/Node trên host cho cách chạy này.

## Yêu cầu môi trường phát triển trên host

- .NET SDK **10.0.402**, khóa chính xác bằng `global.json` (không roll forward).
- Node.js **24.21.0**, khóa bằng `.nvmrc`, `.node-version` và `frontend/package.json`.
- npm **11.19.0**. `frontend/.npmrc` bật `engine-strict` để từ chối môi trường sai phiên bản.
- Có kết nối tới NuGet và npm khi cài dependency lần đầu.

Nếu dùng nvm hỗ trợ `.nvmrc`, chạy `nvm install` rồi `nvm use` tại root.
Với nvm-windows, dùng `nvm install 24.21.0` và `nvm use 24.21.0`.
Kiểm tra bằng `dotnet --version`, `node --version`, `npm --version`.
Docker Desktop (Linux containers) cần cho PostgreSQL local và integration tests.
Thiết lập biến môi trường theo [hướng dẫn persistence](docs/persistence.md); không có secret trong repository.

## Cấu trúc

```text
backend/
  MiniChat.slnx
  Directory.Build.props
  Directory.Packages.props
  src/
    MiniChat.Domain/
    MiniChat.Application/
    MiniChat.Infrastructure/
    MiniChat.Api/
  tests/MiniChat.UnitTests/
  tests/MiniChat.IntegrationTests/
frontend/
docs/
.github/workflows/ci.yml
compose.yaml
.env.example
```

Project references: Application → Domain; Infrastructure → Application, Domain;
Api → Application, Infrastructure. Domain/Application không tham chiếu ASP.NET Core,
SignalR, EF Core hoặc Identity. Infrastructure triển khai DbContext/Identity/migrations;
Application có interface cấp sequence trong transaction, không có GenericRepository/UnitOfWork.

`MiniChat.UnitTests` là project xUnit chung cho Domain/Application. Hiện chỉ Domain
có logic để kiểm thử: `MessageContent`, bất biến và so sánh theo giá trị. Nó giữ nguyên
plain text, từ chối null/whitespace, tối đa 2.000 UTF-16 code units; emoji ngoài BMP
chiếm hai code units. Use case phòng được kiểm tra qua integration test PostgreSQL; xem [hướng dẫn phòng](docs/rooms.md).

## Chạy backend

Từ root repository:

Cấp JWT key theo [hướng dẫn auth](docs/auth.md) trước khi chạy API. Không có
signing key mặc định; thiếu key sẽ làm startup thất bại. Test tự tạo key ngẫu nhiên.

```sh
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet build backend/MiniChat.slnx --no-restore
dotnet test backend/MiniChat.slnx --no-build --no-restore
dotnet run --project backend/src/MiniChat.Api --no-build --launch-profile http
```

Mở [health endpoint](http://localhost:5080/health/live): `GET /health/live` trả
HTTP 200, `text/plain`, body `Healthy`. Đây là liveness không cần đăng nhập,
chỉ xác nhận process API đang chạy, không kiểm tra database/readiness. Dùng HTTP
localhost cho bước phát triển này; cấu hình HTTPS triển khai sẽ được bổ sung sau.

[Readiness](http://localhost:5080/health/ready) kiểm tra kết nối PostgreSQL, trả
200 khi sẵn sàng hoặc 503 ProblemDetails khi chưa sẵn sàng. Development cung cấp
[OpenAPI JSON](http://localhost:5080/openapi/v1.json). Xem [nền tảng API](docs/api-foundation.md)
cho error contract, CORS, correlation ID, logging và cấu hình Production.

Trước khi thao tác persistence, làm theo [PostgreSQL local và migration](docs/persistence.md).
API không tự migrate khi khởi động. Unit tests riêng (không cần Docker):

```sh
dotnet test backend/tests/MiniChat.UnitTests
```

## Chạy frontend

Mở terminal khác tại root:

```sh
cd frontend
npm ci
npm run lint
npm run typecheck
npm run build
npm test
npm run dev
```

Mở [frontend](http://localhost:5173). Đăng ký/đăng nhập và quản lý phòng dùng backend thật qua Vite proxy /api tới localhost:5080. Reload yêu cầu đăng nhập lại; token chỉ ở memory. `npm run preview` phục vụ bản build
tại `http://localhost:4173`; `npm run test:watch` chạy Vitest trong chế độ watch.
Vitest dùng jsdom + React Testing Library; đây không phải kiểm thử trình duyệt E2E.

## CI và kiểm tra tương đương ở local

[Workflow CI](.github/workflows/ci.yml) chạy trên mỗi `push` và `pull_request`,
gồm hai job độc lập trên Ubuntu 24.04. Workflow chỉ cấp `contents: read`, không lưu
Git credentials sau checkout; các action được pin bằng commit SHA của release.
Không có PostgreSQL service khai báo riêng hoặc deploy job; không bỏ qua lỗi build/test.
Integration tests dùng Testcontainers khởi chạy PostgreSQL trên Docker của runner.

Backend cài SDK từ `global.json`, restore locked dependencies, build Release,
chạy unit test, xác minh Docker rồi chạy persistence/HTTP integration tests ở bước riêng.
WebApplicationFactory dùng PostgreSQL Testcontainers cô lập và áp dụng migration thật.
Các bước test xuất TRX; workflow upload kết quả đã có kể cả
khi test thất bại; artifact `backend-test-results` được giữ 7 ngày, tải tại trang
run trong tab Actions. Nếu restore/build thất bại trước bước test thì không có
test results để upload. Thiếu file TRX sau khi chạy test cũng được báo lỗi.

Frontend cài Node từ `.nvmrc` và npm từ `packageManager` trong `frontend/package.json`,
rồi chạy `npm ci`, lint, typecheck, build và `npm test`. Repository đã có test
`frontend/src/App.test.tsx` kiểm tra auth, protected route, expiry và room pagination bằng Vitest/React Testing Library.
Không dùng `--passWithNoTests`: mất test hoặc test lỗi sẽ làm job thất bại.

Sau khi cài đúng SDK/Node/npm ở phần yêu cầu môi trường, chạy tại root:

```sh
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet build backend/MiniChat.slnx --configuration Release --no-restore
dotnet test backend/tests/MiniChat.UnitTests --configuration Release --no-build --no-restore --logger trx --results-directory backend/TestResults/unit
docker info
dotnet test backend/tests/MiniChat.IntegrationTests --configuration Release --no-build --no-restore --logger trx --results-directory backend/TestResults/integration
```

TRX local nằm trong `backend/TestResults/` và được `.gitignore` bỏ qua. Tiếp tục:

```sh
cd frontend
npm ci
npm run lint
npm run typecheck
npm run build
npm test
```

Kết quả chạy local không thay thế kết quả run thực tế trên GitHub Actions.

## Dependency và cấu hình

- Nullable reference types và implicit usings bật chung trong `backend/Directory.Build.props`.
- NuGet dùng Central Package Management trong `backend/Directory.Packages.props`;
  pin version và lưu `packages.lock.json` cho từng project. EF/Identity 10.0.13,
  Npgsql EF provider 10.0.3, Testcontainers 4.16.0; dotnet-ef 10.0.13 được khóa
  trong `.config/dotnet-tools.json`. API dùng health checks của shared framework.
- Frontend pin version chính xác, lưu `package-lock.json`; dùng `npm ci` để cài lại.
- TypeScript 6 được chọn vì tương thích với peer dependency của typescript-eslint
  đã pin; không tự nâng major khi cài lại. Node types theo major 24.
- Khi chủ động thay dependency: sửa version, chạy `dotnet restore backend/MiniChat.slnx`
  hoặc `npm install` trong frontend để cập nhật lock file, rồi chạy lại các kiểm tra.
- Tailwind dùng [Vite plugin chính thức](https://tailwindcss.com/docs/installation/using-vite).
  Phiên bản package được đối chiếu npm/NuGet; [Vite](https://vite.dev/guide/) và
  [xUnit 2.9.3](https://www.nuget.org/packages/xunit/2.9.3) cung cấp tài liệu công cụ.

Không commit secret. `.env` và biến thể local được bỏ qua; chỉ commit `.env.example`
chứa placeholder khi cần cấu hình ở bước sau. Không log token, password hoặc chat content.

## Tài liệu và phần chưa triển khai

- [Phạm vi](docs/project-scope.md)
- [Kiến trúc](docs/architecture.md)
- [Quyền](docs/permissions.md)
- [REST contracts](docs/api-contracts.md)
- [Realtime contracts](docs/realtime-contracts.md)
- [Persistence và PostgreSQL local](docs/persistence.md)
- [Nền tảng API và cấu hình môi trường](docs/api-foundation.md)
- [Identity/JWT authentication](docs/auth.md)

Các tài liệu mô tả đích thiết kế, không phải danh sách tính năng đã hoàn thành.
Persistence, Identity store, Docker Compose và PostgreSQL Testcontainers đã có.
Mention notification backend và Playwright kiểm thử chat đã có.
Giao diện notification: [chuông, badge, phân trang và đồng bộ nhiều tab](docs/frontend-notifications.md).

Tin nhắn REST: xem [hợp đồng, transaction và cách chạy thử](docs/messages.md).

SignalR: xem [Hub, JWT, lỗi publish và giới hạn một instance](docs/signalr.md).

Connection lifecycle: [multi-tab, disconnect, thu hồi quyền và partial failure](docs/connection-lifecycle.md).

Frontend auth/phòng: [chạy local, session memory, routing và giới hạn](docs/frontend-auth-rooms.md).

Frontend chat REST: [lịch sử, composer, retry và cuộn](docs/frontend-messages.md).

Mention notifications backend: [cú pháp, APIs, bảo mật preview và multi-tab events](docs/notifications.md).

Frontend SignalR: [session connection, reconnect và message synchronization](docs/frontend-signalr.md).
Kiểm tra bằng hai Chromium contexts: `./frontend/tests/run-live.ps1 -Browser`
(cài Chromium trước với `npm exec playwright -- install chromium` trong frontend).

Kiểm thử UI phòng với hai tài khoản và PostgreSQL thật (PowerShell, Docker đang chạy,
đã `npm ci` trong frontend): `./frontend/tests/run-live.ps1` từ repository root.
Script dùng database riêng và tự dọn sau kiểm thử. Các kiểm tra frontend thường ngày:
`npm run lint`, `npm run typecheck`, `npm run build`, `npm test` trong `frontend`.

Typing indicator qua SignalR: xem [thiết kế và cách kiểm tra](docs/typing.md). Không lưu database, tự hết hạn và tổng hợp nhiều tab theo user.

Presence theo phòng: xem [thiết kế, giới hạn timeout và cách thử](docs/presence.md).

Kiểm thử Kestrel/WebSocket thật và browser E2E, CI và failure artifacts: [hướng dẫn chạy](docs/end-to-end-tests.md).

Review bảo mật và hiệu năng: [findings, rate limits, Origin và migration index](docs/review-findings.md). Sau khi cập nhật, áp dụng migration `QueryIndexes` theo hướng dẫn persistence; cấu hình origin frontend chính xác cho SignalR.
