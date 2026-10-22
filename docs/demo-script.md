# MiniChat Hub: a 3–5 minute demo

## Prepare before presenting

Start Docker using the [README](../README.md#run-with-docker-recommended).
Use two independent browser profiles, A and B. Register two fresh accounts and
keep their usernames visible. Do not record password entry, tokens, environment
files or browser network payloads.

The UI is Vietnamese: **Tạo phòng mới** = create room, **Khám phá phòng** = browse
public rooms, **Tham gia phòng** = join, **Gửi tin** = send, **Thông báo** =
notifications, **Rời phòng** = leave.

Have the repository open at `MessageContent`, the message transaction implementation
and `frontend/src/lib/messageSync.ts`. Use the [interview notes](interview-notes.md)
for deeper questions rather than reading code throughout the demo.

## Timed walkthrough

| Time | Action | What to explain |
| --- | --- | --- |
| 0:00–0:30 | Show the README diagram and two signed-in windows. | REST handles durable writes. SignalR delivers live changes. PostgreSQL is the recovery source. |
| 0:30–1:10 | A creates a public room. B browses and joins. Open it in both windows. | Metadata is discoverable, but messages require membership. Presence shows two distinct users. |
| 1:10–1:50 | Type in A, pause to show typing in B, then send. Reply from B. | Messages arrive without reload. The server sets sender and sequence; typing is temporary. |
| 1:50–2:20 | A sends `Hello @<B's actual username>`. Open B's notification bell. | The server selects recipients. Message and notification commit together. Open the notification to locate its message. |
| 2:20–3:30 | Set B's DevTools Network to Offline. Wait until its status leaves Connected. A sends two messages. Restore B's network; use **Kết nối lại** if offered. | Reconnect restores transport; resubscribe checks permission and REST catch-up restores missed messages. Detection/backoff can take tens of seconds. |
| 3:30–4:10 | B leaves and confirms. A stays. | B returns to room selection, loses access and disappears from presence. Database membership decides permission. |
| 4:10–4:40 | Show test commands and limitations. | PostgreSQL/SignalR tests and a transactional outbox with retries are included. One instance, duplicate events possible, no offline SignalR queue or refresh token; no unmeasured capacity claims. |

For a three-minute slot, shorten the introduction and skip typing. Keep reconnect
or explain it using the diagram if the timeout would exceed the slot. Do not
represent a diagram as a successful live recovery.

## Optional follow-ups

- Private room: A creates it and adds B by username; it does not appear in public discovery.
- Multi-tab: sign A into another tab explicitly and open the room, then close one
  tab. A stays online while the other tab remains subscribed.
- Persistence: reload and sign in again. History remains although the memory-only
  token is gone. Do not restart shared infrastructure during an interview.

## Screenshots

Captured from the running Docker application with dedicated demo accounts and
messages stored in PostgreSQL, showing the current Vietnamese UI.

![Desktop chat with two room members](images/chat-desktop.png)

![Mention notification in the recipient's account](images/notifications-desktop.png)

This is demonstration content, not seeded production data or a mocked API.
