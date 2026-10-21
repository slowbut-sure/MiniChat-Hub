# Persistence hiện tại

Đã triển khai EF Core 10 + Npgsql + PostgreSQL, một DbContext chung cho Identity và
chat, migration `InitialPersistence`, mapping entity và bộ cấp sequence.
Auth endpoints đã có theo [auth.md](auth.md). Chưa có endpoint gửi tin, kiểm tra
membership, retry use case hoặc publisher SignalR. Không tự migrate khi API khởi động.

## Ranh giới

- Domain chứa ChatRoom, RoomMember, Message, MessageContent, Notification và enum.
- Application chỉ chứa interface `IRoomSequenceAllocator`, không tham chiếu EF,
  Identity, ASP.NET Core hoặc SignalR.
- Infrastructure chứa ApplicationUser kế thừa `IdentityUser<Guid>`, DbContext,
  entity configurations, migrations, design-time factory và allocator PostgreSQL.
- Api đăng ký Infrastructure tại composition root; không có logic persistence
  trong endpoint health.

Không tạo GenericRepository/UnitOfWork. Allocator là primitive persistence có
điều kiện bắt buộc: transaction của cùng DbContext đã được mở. Nó không tự commit,
không xác thực quyền và không tự tạo message. Transaction orchestration cho use
case gửi tin sẽ được bổ sung ở bước tương ứng, không đưa EF vào Application.

## Constraints và xóa dữ liệu

| Dữ liệu | Ràng buộc |
| --- | --- |
| RoomMember | PK kép RoomId + UserId; index UserId + RoomId |
| Message | Unique RoomId + Sequence (cũng là index lịch sử); unique SenderId + ClientMessageId |
| Notification | RecipientId là user nhận; index RecipientId + CreatedAtUtc DESC + Id DESC; unique RecipientId + MessageId + Type |
| ApplicationUser | UserName/NormalizedUserName bắt buộc; unique NormalizedUserName |
| Sequence | Counter bigint >= 0, sequence message > 0 |

Mọi FK nghiệp vụ dùng `Restrict`: owner → user; membership → room/user;
message → room/sender; notification → recipient/room/message. Notification dùng
FK kép MessageId + RoomId tới alternate key Id + RoomId của Message, chặn tham
chiếu message thuộc phòng khác. Các bảng phụ Identity (claim/login/token/role
link) dùng Cascade theo quan hệ sở hữu Identity; user có dữ liệu chat liên quan
vẫn không xóa được. Không có API xóa user, room hoặc message ở bước này.

Không FK Message tới RoomMember: xóa membership không xóa lịch sử. Invariant owner
phải là member và kiểm tra quyền sẽ do use case tạo/join/leave bảo đảm trong
transaction; schema không dùng FK vòng owner-membership. Không có Connection table.

## Username và thời gian

Tạo/đổi username qua `UserManager<ApplicationUser>`, dùng normalizer mặc định
`UpperInvariantLookupNormalizer` của Identity. Không tự uppercase username tại
Controller. Database kiểm tra username ASCII 3–32 ký tự và normalized name tương
ứng, unique index ngăn trùng kể cả khác hoa thường. Authentication/password policy
và JWT được mô tả trong [auth.md](auth.md).

DateTime nghiệp vụ phải có Kind=Utc; constructor từ chối Local/Unspecified.
Mapping là `timestamp with time zone`; Npgsql từ chối ghi DateTime không UTC.
PostgreSQL có độ chính xác microsecond, không lưu timezone gốc.
MessageContent vẫn kiểm tra tối đa 2.000 UTF-16 code units ở Domain; varchar/check
database là lớp giới hạn thêm theo số ký tự PostgreSQL, không thay validation Domain.
EF sensitive-data logging không được bật; connection configuration vô hiệu
`Include Error Detail` và `Log Parameters` để không lộ nội dung khi vi phạm constraint.

## Sequence và transaction

Trong transaction Read Committed, flow ghi tin dự kiến:

1. Khóa room bằng SELECT FOR UPDATE trước khi đọc membership/idempotency.
2. Kiểm tra quyền và lookup theo SenderId + ClientMessageId. Chỉ replay khi cùng
   room và cùng content; nếu khác thì conflict.
3. Gọi allocator, chạy UPDATE tăng LastMessageSequence và RETURNING giá trị mới.
4. Insert message cùng các notification, SaveChanges rồi commit.
5. Chỉ phát event sau commit.

UPDATE tự lấy row lock; nếu flow chưa SELECT FOR UPDATE, allocator vẫn cấp số an
toàn nhưng không thay thế kiểm tra quyền/membership. Request khác cùng phòng phải
đợi transaction trước commit hoặc rollback mới tăng counter. Khi nhận N, các
transaction thành công 1..N-1 của phòng đã commit; phòng khác không bị khóa theo.
Thứ tự này là thứ tự commit database, không phải thứ tự HTTP response/SignalR.
Không dùng MAX+1 hoặc PostgreSQL sequence toàn cục.

Rollback phục hồi cả counter/message/notification. Overflow bigint làm lỗi
transaction, không wrap hoặc quay lại 0. Nếu SaveChanges thất bại (kể cả trùng
SenderId + ClientMessageId giữa hai phòng), phải rollback/dispose transaction và
DbContext; không commit counter riêng. Retry dùng context/transaction mới, cùng
clientMessageId. Không cấu hình automatic retry quanh một lệnh đơn lẻ.

Counter do database quản lý; EF bỏ qua thay đổi counter từ entity khi SaveChanges,
tránh ghi đè giá trị cũ của tracked room. Sau cấp số, dùng giá trị trả về hoặc reload
room nếu cần counter mới. Tất cả writer phải tuân thủ protocol này; direct SQL
insert message tùy ý có thể làm counter lệch dù unique index vẫn bảo vệ trùng số.

## PostgreSQL local (PowerShell 7)

Tại root, lần đầu tạo file local và password ngẫu nhiên, không in password:

```powershell
if (Test-Path .env) { throw '.env already exists; keep your local configuration.' }
$localPassword = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$localKey = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
(Get-Content .env.example) -replace '^POSTGRES_PASSWORD=$', "POSTGRES_PASSWORD=$localPassword" `
    -replace '^JWT_SIGNING_KEY_BASE64=$', "JWT_SIGNING_KEY_BASE64=$localKey" |
    Set-Content -Encoding utf8 .env
Remove-Variable localPassword, localKey
docker compose -f compose.yaml -f compose.dev.yaml up -d --wait postgres
```

`.env.example` không chứa secret. `.env` bị gitignore; không commit hoặc in
`docker compose config` đầy đủ vì nó có thể chứa password (dùng `config --quiet`).
Compose chính không publish database. File compose.dev.yaml mở cổng localhost
cho backend/EF chạy trên host, có volume và healthcheck. Image PostgreSQL 18.3 dùng
volume tại `/var/lib/postgresql`. Nếu cổng 5432 bận, sửa POSTGRES_PORT trong .env.
POSTGRES_USER/PASSWORD chỉ khởi tạo cluster mới; đổi .env không đổi password trong
volume đã tồn tại.

API cần thêm JWT key theo [auth.md](auth.md); EF migration tools không cần JWT.
API và EF tools không tự đọc .env. Nạp các biến từ file mẫu dạng key=value vào
terminal PowerShell hiện tại (không thêm quote hoặc dòng nhiều dòng vào file):

```powershell
Get-Content .env | ForEach-Object {
    if ($_ -match '^([A-Z_][A-Z0-9_]*)=(.*)$') {
        [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
    }
}
dotnet tool restore
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet ef database update --project backend/src/MiniChat.Infrastructure --startup-project backend/src/MiniChat.Infrastructure
dotnet run --project backend/src/MiniChat.Api --launch-profile http
```

Thay thế cho POSTGRES_*: cấu hình `ConnectionStrings__MiniChat` từ secret manager
hoặc biến môi trường; giá trị này được ưu tiên. Không truyền secret trên command
line, không commit connection string chứa password. `/health/live` chỉ là liveness,
không chứng minh database đã có migration.

Dừng local bằng `docker compose -f compose.yaml -f compose.dev.yaml down`, dữ liệu trong volume được giữ. Không dùng
`down --volumes` với dữ liệu muốn giữ. Production áp dụng migration bằng bước vận
hành có kiểm soát sau review/backup; startup API không gọi Migrate/EnsureCreated.

## Kiểm chứng lặp lại

```sh
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet build backend/MiniChat.slnx --configuration Release --no-restore
dotnet test backend/MiniChat.slnx --configuration Release --no-build --no-restore --logger trx --results-directory backend/TestResults
```

Docker phải chạy Linux containers. Integration tests tự tạo PostgreSQL riêng với
password ngẫu nhiên, cổng động, áp dụng migration thật và dispose container sau test;
không dùng database local trong .env, không dùng EnsureCreated/EF InMemory.
CI chạy cùng solution trên Docker có sẵn của Ubuntu runner; không cần PostgreSQL
service khai báo riêng. Thiếu Docker là lỗi test, không skip hoặc báo pass giả.

Các case bao gồm apply/reapply migration, model snapshot, unique constraints, FK
và Restrict, Identity normalization, UTC, 12 writer đồng thời trong một phòng,
rollback cả message/notification/counter và hai phòng độc lập.

Tham khảo: [PostgreSQL row locks](https://www.postgresql.org/docs/18/explicit-locking.html),
[Npgsql UTC mapping](https://www.npgsql.org/doc/types/datetime.html),
[PostgreSQL Docker image](https://hub.docker.com/_/postgres).
