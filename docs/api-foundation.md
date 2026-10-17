# Nền tảng API

Đã triển khai hạ tầng HTTP và [Identity/JWT authentication](auth.md); chưa triển khai chat.
Các endpoint hiện tại:

| Endpoint | Kết quả | Môi trường |
| --- | --- | --- |
| GET /health/live | 200, text/plain, Healthy; không truy cập DB | Tất cả |
| GET /health/ready | 200 Healthy khi kết nối DB được; 503 ProblemDetails khi không sẵn sàng | Tất cả |
| GET /openapi/v1.json | OpenAPI JSON sinh từ Controller, mô tả hai health endpoint | Development, OpenApi:Enabled=true |

Readiness có timeout 5 giây, chỉ kiểm tra kết nối PostgreSQL; không chứng minh
schema đã được migrate hoặc mọi nghiệp vụ hoạt động. API không tự migrate.
Liveness vẫn hoạt động khi thiếu config DB hoặc DB dừng. Không trả exception từ health report.

## Errors và validation

Pipeline: request context/log scope → exception handler → routing → CORS →
status-code pages → Controllers. Không có business logic hoặc quyết định quyền
phòng trong middleware.

Controllers dùng `[ApiController]`, DTO dùng DataAnnotations. Model binding,
JSON sai định dạng và validation thất bại trả 400 ValidationProblemDetails.
Thông báo theo field cố định để không echo giá trị đầu vào, parser exception
hoặc password. Test probes chỉ ở assembly test, không tồn tại trong API deploy.

| HTTP | Code mặc định | Nguồn |
| --- | --- | --- |
| 400 | validation_failed | Request validation / malformed input |
| 401 | unauthorized | Status từ tầng authentication khi được triển khai |
| 403 | forbidden | Status từ policy/use case |
| 404 | not_found | Route không tồn tại hoặc policy/use case che tài nguyên |
| 409 | data_conflict | EF concurrency hoặc PostgreSQL unique violation |
| 500 | internal_error | Exception không dự kiến |
| 503 | service_unavailable | Readiness thất bại |

405 và 415 cũng có ProblemDetails. JWT bảo vệ /api/auth/me; test 403 bằng probe
kiểm tra format HTTP, không thay cho kiểm thử quyền tài nguyên chat sau này.
Middleware không biến mọi lỗi quyền thành 404; quyết định 403/404 thuộc use case
theo [permissions](permissions.md). Mapping exception chỉ xử lý lỗi kỹ thuật,
không đoán entity, membership hay nghiệp vụ từ nội dung exception.

Response dùng application/problem+json kể cả request Accept: text/html, có
type=about:blank, title, status, detail an toàn, instance không chứa query string,
code, traceId, correlationId; validation có errors. Không trả raw exception, SQL,
connection string hoặc stack trace trong cả Development lẫn Production.
Các code nghiệp vụ chi tiết trong api-contracts.md sẽ được bổ sung cùng tính năng.

## Correlation và logging

Header X-Correlation-ID: chấp nhận một giá trị 1–64 ký tự ASCII chữ/số hoặc
`-`, `_`, `.`; giá trị thiếu/không hợp lệ được thay bằng GUID mới. ID này được
trả trong header và ProblemDetails, đồng thời đưa vào log scope. Đây là metadata,
không dùng làm identity, permission hoặc khóa idempotency.

traceId lấy từ Activity/W3C tracing nếu có; khác với correlationId do client gửi.
JSON console logs có Method, route template, StatusCode, ElapsedMs, CorrelationId,
TraceId. Exception log chỉ có status và tên loại exception. Không log request/
response body, raw URL/query, Authorization hoặc raw exception object/message.
Tắt SQL/provider logging và framework request Info logs theo config; không bật
EF sensitive-data logging. Không bật HttpLogging middleware.

.NET 10 exception-handler diagnostics được suppress vì handler đã tự log metadata
an toàn; tránh framework ghi lại exception chứa dữ liệu nhạy cảm. Không hạ các
filter log này trong Production. Log của reverse proxy/hosting bên ngoài ứng dụng
cũng cần tránh query chứa token khi triển khai.

## Cancellation

CancellationToken trên controller bind từ HttpContext.RequestAborted, được truyền
qua HealthCheckService → DatabaseReadinessCheck → EF CanConnectAsync. Kiểm tra
trước/sau truy vấn giúp cancellation không bị coi là Healthy. Scope DB được dispose.
Allocator sequence hiện có truyền token tới ExecuteScalarAsync. Các use case DB
sau này phải tiếp tục truyền token tới query, SaveChanges và transaction async.

Request đã bị client hủy không được biến thành lỗi 500; pipeline dùng trạng thái
499 nếu còn có thể ghi status, không cố gửi ProblemDetails tới kết nối đã hủy.
Không có API ghi dữ liệu nghiệp vụ mới trong bước này.

## Cấu hình môi trường

| Setting | Development | Production |
| --- | --- | --- |
| CORS | http://localhost:5173 | Mặc định không cho origin nào |
| OpenAPI | Bật | Tắt, route không được map kể cả override Enabled=true |
| Error detail | Thông báo an toàn | Thông báo an toàn |
| Logs | JSON metadata, không SQL/provider/body | Giống Development |
| Database secret | Biến môi trường / user secrets | Secret manager / biến môi trường |

appsettings.json chứa mặc định không có secret; appsettings.Development.json và
appsettings.Production.json ghi rõ khác biệt. CORS chỉ nhận exact HTTP(S) origin,
không wildcard/path/trailing slash; cấu hình sai làm startup thất bại. Không bật
credentials; cho phép Authorization, Content-Type, X-Correlation-ID và expose
X-Correlation-ID. CORS không phải authentication và không chặn HTTP client ngoài browser.

Cấu hình Production bằng environment, ví dụ các giá trị không chứa secret:

```text
ASPNETCORE_ENVIRONMENT=Production
Cors__AllowedOrigins__0=https://your-frontend.example
AllowedHosts=your-api.example
```

ConnectionStrings__MiniChat hoặc POSTGRES_* theo [persistence](persistence.md).
Launch profile http đặt Development; khi chạy Production dùng `--no-launch-profile`
để profile không ghi đè environment. HTTPS/TLS và cấu hình reverse proxy thuộc
bước triển khai; local hiện dùng HTTP. Không tự tin cậy forwarded headers từ mọi proxy.

## Chạy và kiểm thử

Thiết lập PostgreSQL/migration theo persistence.md và cấp JWT key theo [auth.md](auth.md), chạy API:

```sh
dotnet run --project backend/src/MiniChat.Api --launch-profile http
```

Mở /health/live, /health/ready và /openapi/v1.json tại localhost:5080. Trong
PowerShell có thể xem response headers bằng:

```powershell
Invoke-WebRequest http://localhost:5080/health/ready -Headers @{ 'X-Correlation-ID' = 'local-check-001' }
```

WebApplicationFactory dùng config connection tới container riêng của suite test;
PostgresFixture áp dụng migration trước khi factory khởi động. API tests và
persistence tests dùng container riêng, không dùng .env hoặc database local.
Test host là ASP.NET TestServer, database là PostgreSQL thật. Factory/container
được dispose sau test; không cần port cố định hoặc secret cố định.

```sh
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet build backend/MiniChat.slnx --configuration Release --no-restore
dotnet test backend/tests/MiniChat.UnitTests --configuration Release --no-build --no-restore --logger trx --results-directory backend/TestResults/unit
docker info
dotnet test backend/tests/MiniChat.IntegrationTests --configuration Release --no-build --no-restore --logger trx --results-directory backend/TestResults/integration
```

CI chạy các bước trên Ubuntu GitHub-hosted runner có Docker, không skip khi thiếu
Docker, không thêm PostgreSQL service hoặc deploy job. TRX hai suite được upload
chung artifact backend-test-results kể cả test thất bại.

Tham khảo: [ASP.NET Core error handling](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/error-handling?view=aspnetcore-10.0),
[OpenAPI](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/openapi?view=aspnetcore-10.0),
[WebApplicationFactory](https://learn.microsoft.com/en-us/aspnet/core/testing/integration-testing).
