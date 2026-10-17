# Authentication: Identity + JWT

| Method / path | Request | Response |
| --- | --- | --- |
| POST /api/auth/register | username, password | 201 {id, username}; chưa cấp token |
| POST /api/auth/login | username, password | 200 {accessToken, tokenType, expiresAtUtc, user: {id, username}} |
| GET /api/auth/me | Authorization: Bearer token | 200 {id, username} |

Đường dẫn auth không có prefix /api/v1. JSON camelCase; không nhận role/claims
hoặc field lạ (trả 400). Không trả password hash, security stamp hoặc Identity
internals. Auth responses có Cache-Control: no-store.

## Identity và lỗi

- Username 3–32 ký tự ASCII chữ/số/underscore, không trim ngầm; có thể mention
  bằng @username. Identity chuẩn hóa lookup; unique index ngăn trùng khác
  hoa/thường, kể cả request đăng ký đồng thời.
- Password 12–128 UTF-16 code units, có chữ và số. Identity validators và
  UserManager quản lý validation, hash và kiểm tra password; không tự hash.
- Register trùng username: 409 username_taken. Input/password không hợp lệ:
  400 validation_failed, không echo input.
- Username không tồn tại hoặc password sai: cùng 401 invalid_credentials và
  cùng thông báo. Username không tồn tại vẫn chạy Identity password hasher
  với dummy hash ngẫu nhiên, nhưng không cam kết thời gian phản hồi hoàn toàn bằng nhau.
- /me thiếu/invalid/expired token hoặc user không còn tồn tại: 401 unauthorized.
  Lỗi là ProblemDetails có traceId/correlationId, không chứa lỗi crypto chi tiết.

Application chứa AuthenticationService và các interface account/token, không
tham chiếu ASP.NET Core/Identity/JWT. Infrastructure triển khai UserManager và
token issuer. Controller nhận DTO, gọi service và map HTTP.

## JWT và cấu hình

JWT ký HS256, sub là UUID user ổn định; có jti, nbf, exp và không có role.
Middleware kiểm tra issuer, audience, signing key, chữ ký, thuật toán và expiration.
ClockSkew=0; server cần đồng bộ giờ. expiresAtUtc là ISO 8601 UTC, trùng exp với
độ chính xác một giây.

| Config | Ý nghĩa |
| --- | --- |
| Jwt:Issuer | Mặc định MiniChatHub; bắt buộc khác rỗng |
| Jwt:Audience | Mặc định MiniChatHub.Client; bắt buộc khác rỗng |
| Jwt:LifetimeMinutes | Mặc định 30; cho phép 1–1440 |
| Jwt:SigningKeyBase64 | Key ngẫu nhiên ít nhất 32 bytes mã hóa base64; không có mặc định |

API fail startup khi JWT config thiếu/không hợp lệ. Production cấp key qua secret
manager/environment Jwt__SigningKeyBase64. Development dùng environment hoặc user
secrets (UserSecretsId đã khai báo). Không commit key vào appsettings/.env.example.
Giữ key ổn định giữa lần khởi động nếu muốn giữ token đã cấp; đổi key vô hiệu
token cũ. Chưa hỗ trợ rotation nhiều key, refresh token, thu hồi tức thời hoặc
logout server. Token hết hạn thì đăng nhập lại. Frontend sau này giữ token trong memory.
Không log password/token/body; dùng HTTPS khi triển khai.

## Chạy local

Cấu hình PostgreSQL và migration theo [persistence](persistence.md). Trong cùng
terminal PowerShell, tạo key tạm không in ra:

```powershell
$env:Jwt__SigningKeyBase64 = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:Jwt__LifetimeMinutes = '30'
dotnet run --project backend/src/MiniChat.Api --launch-profile http
```

/openapi/v1.json ở localhost:5080 mô tả request/response, Bearer scheme và security
requirement riêng cho /api/auth/me. OpenAPI chỉ mở trong Development.

Terminal khác, nhập password thay vì lưu literal trong history:

```powershell
$credentials = Get-Credential -Message 'Nhập username mới và password'
$payload = @{ username = $credentials.UserName; password = $credentials.GetNetworkCredential().Password } | ConvertTo-Json
Invoke-RestMethod http://localhost:5080/api/auth/register -Method Post -ContentType 'application/json' -Body $payload
$login = Invoke-RestMethod http://localhost:5080/api/auth/login -Method Post -ContentType 'application/json' -Body $payload
Invoke-RestMethod http://localhost:5080/api/auth/me -Headers @{ Authorization = "Bearer $($login.accessToken)" }
Remove-Variable payload, credentials, login
```

Không in $login hoặc đưa token/password vào URL.

## Kiểm thử và giới hạn

WebApplicationFactory dùng key ngẫu nhiên riêng, PostgreSQL Testcontainers và
migrations thật. Test registration/duplicates/concurrency, invalid password/
username/role, login đúng/sai, token valid/expired/bad-signature/wrong-issuer/
wrong-audience/future, OpenAPI, startup thiếu key và log không chứa secret.

```sh
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet build backend/MiniChat.slnx --configuration Release --no-restore
dotnet test backend/MiniChat.slnx --configuration Release --no-build --no-restore
```

Query account truyền CancellationToken tới EF. UserManager.CreateAsync và
CheckPasswordAsync không nhận CancellationToken; kiểm tra token tại ranh giới,
không hứa rollback đăng ký đã commit khi client ngắt kết nối.
Chưa triển khai refresh token, rate limiting/lockout policy, UI auth hoặc chat.
