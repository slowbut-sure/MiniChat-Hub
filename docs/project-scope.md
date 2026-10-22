# MiniChat Hub — phạm vi phiên bản đầu

Trạng thái: thiết kế để triển khai trong các prompt sau. Tài liệu này không xác nhận rằng ứng dụng đã được xây dựng.

## Mục tiêu

Ứng dụng chat nhóm phục vụ portfolio GitHub: lưu lịch sử bằng PostgreSQL, cập nhật tin nhắn và thông báo bằng SignalR. Một repository gồm `/backend`, `/frontend`, `/docs`, `/.github/workflows`.

## Stack cố định

| Thành phần | Lựa chọn |
| --- | --- |
| Backend | ASP.NET Core Web API, .NET 10, Clean Architecture |
| Persistence | PostgreSQL + EF Core |
| Authentication | ASP.NET Core Identity + JWT access token |
| Frontend | React + TypeScript + Vite + Tailwind CSS |
| Backend tests | xUnit + PostgreSQL Testcontainers; không thay bằng EF Core InMemory |
| Frontend tests | Vitest + React Testing Library |
| End-to-end | Playwright |
| CI / local | GitHub Actions / Docker Compose |

## Trong phạm vi

1. Đăng ký bằng username và password, đăng nhập, xem tài khoản hiện tại.
2. Tạo phòng public/private; creator là owner và thành viên ngay trong transaction tạo phòng.
3. User đã đăng nhập xem danh sách/metadata phòng public và tự tham gia.
4. Owner thêm user vào phòng private bằng username; user đã tồn tại trong Identity.
5. Liệt kê phòng mình tham gia; thành viên rời phòng, trừ owner.
6. Gửi plain text qua REST, lưu database và nhận sự kiện SignalR sau commit.
7. Lịch sử bằng cursor sequence; đồng bộ các tin bị bỏ lỡ sau reconnect.
8. Mention `@username` tạo thông báo cho thành viên khác trong cùng phòng.
9. Xem thông báo của mình và đánh dấu đã đọc.

## Ngoài phạm vi

Voice/video, upload file, direct message, server/category/channel nhiều tầng, bot, payment, OAuth, microservices, Redis, message broker, refresh token. Không có API remove member, chuyển owner, sửa/xóa tin, sửa/xóa phòng hoặc đổi username trong phiên bản đầu. Owner không được rời phòng.

Access token hết hạn thì đăng nhập lại. Không có cơ chế thu hồi token tức thời hoặc logout phía server; logout client xóa token và ngắt Hub.

## Quy ước sản phẩm

- Username gồm 3–32 ký tự ASCII `A-Z`, `a-z`, `0-9`, `_`; duy nhất không phân biệt hoa thường. Username hiển thị giữ cách viết lúc đăng ký; chuẩn hóa uppercase bất biến để lookup và tạo unique index.
- Password dài 12–128 ký tự, có chữ và số; xác thực bằng Identity, chỉ lưu password hash. Không có email/recovery trong bản đầu.
- Tên phòng trim trước khi lưu, dài 1–100 ký tự; mô tả tùy chọn tối đa 500 ký tự. Tên phòng không cần duy nhất; visibility cố định sau khi tạo.
- Message chỉ plain text, 1–2.000 UTF-16 code units (khớp `string.Length` C# và `length` JavaScript); từ chối chuỗi chỉ có whitespace. Giữ nguyên nội dung và xuống dòng, không render HTML/Markdown.
- Mention dùng token `@username` theo tập ký tự username, tối đa 32 ký tự và có biên token; không nhận đoạn nằm trong email hoặc chuỗi username dài hơn. Lookup không phân biệt hoa thường. Một người nhận tối đa một notification trên một message; bỏ qua bản thân, username không tồn tại và người không là thành viên tại lúc gửi. Không tự thêm thành viên qua mention.
- Mọi ID nghiệp vụ là UUID; sequence là số nguyên 64 bit dương trong database và chuỗi thập phân trong JSON để tránh mất độ chính xác trên JavaScript. Timestamp trả ISO 8601 UTC có hậu tố `Z`.

## Tiêu chí nghiệm thu khi triển khai

- Quyền được kiểm tra ở backend cho REST và Hub; private room không bị lộ metadata cho người ngoài.
- Gửi đồng thời trong một phòng có sequence duy nhất, tăng dần theo các lần ghi đã commit. Retry cùng khóa không tạo thêm message hoặc notification.
- Reconnect vẫn khôi phục tin đã lưu kể cả khi phát SignalR thất bại. UI khử trùng lặp và sắp xếp theo sequence.
- Transaction rollback không để lại message/notification hoặc phát event tương ứng.
- Integration test chạy trên PostgreSQL thật qua Testcontainers; CI chạy build và kiểm thử phù hợp. Không báo pass khi thiếu môi trường.
- Không hardcode secret; không log password, token, nội dung chat hoặc request/event body chứa các dữ liệu này.

## Giới hạn triển khai

Bản hiện tại chỉ một backend instance. PostgreSQL là nguồn dữ liệu chuẩn; [transactional outbox](transactional-outbox.md) lưu ý định phát message/notification cùng transaction và retry bằng worker. SignalR không bảo đảm user đã nhận, không là hàng đợi offline hoặc exactly-once. Client vẫn cần REST catch-up sau reconnect/mở lại phòng; không cam kết độ trễ real-time khi mất kết nối. Presence/typing không lưu outbox.

Chi tiết: [kiến trúc](architecture.md), [quyền](permissions.md), [REST](api-contracts.md), [SignalR](realtime-contracts.md).
