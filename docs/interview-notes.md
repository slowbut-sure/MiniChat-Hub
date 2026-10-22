# MiniChat Hub: technical interview notes

These notes describe the current implementation. Scaling suggestions are future
work, not existing capabilities.

## Why separate REST and SignalR?

There is one durable send path: `POST /api/rooms/{roomId}/messages`. It validates
input and membership, commits the write, and returns the saved DTO. HTTP provides
clear status codes and a retry contract. SignalR delivers live events and handles
transient actions such as subscribe and typing.

This avoids two competing write paths in a controller and `Hub.SendMessage`.
It is a design choice, not a claim that SignalR cannot accept commands.
Application defines the event interface; the API implements it with `IHubContext`.
Domain/Application remain independent of ASP.NET Core and SignalR.

## Why persist messages in a database?

A connection is neither history storage nor a delivery guarantee. Users can be
offline or disconnect during a send. PostgreSQL provides durable history,
transactional message/mention creation, unique constraints and a catch-up source.
The server response identifies what was actually saved.

Connections, subscriptions, presence and typing stay in memory. Persisting every
typing change would add writes without making that short-lived information useful.

## How is a SignalR group different from RoomMember?

`RoomMember` is a persistent authorization fact keyed by room and user.
A SignalR group is a delivery list of connection IDs. A member may be offline or
have several tabs; each connection subscribes separately. Unsubscribe does not
leave the room. A new connection must subscribe again.

Subscribe checks database membership. REST leave deletes membership and removes
all of the user's room subscriptions on this instance. A registry gate coordinates
subscribe/leave so a concurrent subscribe cannot restore revoked access. Cleanup
failures are reported; inactive subscriptions awaiting cleanup are excluded from
later message/typing broadcasts. Database checks still reject later reads/sends.
Previously downloaded data cannot be erased from a client.

## How are duplicate messages prevented?

The client creates a UUID `clientMessageId` for each new intent and keeps it for
retries. PostgreSQL enforces uniqueness on `(SenderId, ClientMessageId)` across rooms.
The server returns the original DTO for the same room/content and rejects a different
payload with `409 idempotency_conflict`. A lookup alone cannot protect concurrent
requests; the database constraint is essential.

A REST replay creates neither another notification nor another outbox record. The UI merges
by server message ID and reconciles pending messages through `clientMessageId`,
whether REST or SignalR arrives first. This is idempotent persistence, **not
exactly-once network delivery**.

## How is sequence allocated under concurrency?

A transaction updates the room counter under a PostgreSQL row lock. Competing
writers in the same room wait for the previous transaction to commit or roll back.
`(RoomId, Sequence)` is also unique. Counter, message and mention notifications
commit together; rollback undoes the counter increment. There is no unlocked
`MAX(sequence) + 1`.

This serializes allocation/commit per room, not HTTP or event arrival. Clients sort
sequences as integers using BigInt/decimal strings, not JavaScript Number.
The room lock is a throughput trade-off; no throughput benchmark is claimed.

## Why is reconnect alone insufficient?

Reconnect restores transport, potentially with a new connection ID. It does not
replay missed events or restore group subscriptions. The manager subscribes to the
current room again, then reads REST history after its **verified** watermark.

The first page provides a high watermark H. Later pages use `throughSequence=H`,
making each catch-up finite even while new messages arrive. Events are merged
during HTTP reads; only completing the snapshot advances the verified watermark.
Receiving sequence 105 does not prove 101–104 arrived. A failed page keeps the old
watermark, allowing safe re-reading and deduplication.

Initial room load subscribes before reading recent history. Switching rooms cancels
old reads and ignores late responses. Bounded startup retry, automatic reconnect
and manual retry are separate paths; token expiry stops them and requires login.

## How do multiple tabs affect presence?

Presence means at least one active connection subscribed to that room, not just
an open browser or valid token. The registry tracks several connections per user.
Closing a tab does not emit offline while another subscription remains. Snapshots
and changes go only to authorized room subscribers.

Typing aggregates per-connection leases so one tab stopping does not cancel another
tab's typing. Leases expire without database writes. Sudden network loss is detected
by timeout, not instantly. Restart clears memory; new connections rebuild presence.

## What is the gap between commit and broadcast?

PostgreSQL may commit and the process may fail before SignalR sends the event.
Rollback is no longer possible. Reporting “not saved” would mislead the client.
The API preserves the saved result; the worker logs safe publication-failure metadata.

A transactional outbox now stores each message/notification event in the same
transaction and retries publication from a background worker. No database transaction
is held during network calls. A crash after sending but before acknowledgement can
repeat the same eventId; consumers still deduplicate. This is not exactly-once.
SignalR success is not client receipt, especially when the user is offline.
History and notification catch-up remain necessary. See [outbox details](transactional-outbox.md).

## What changes are needed for multiple instances?

Adding replicas alone is incorrect. PostgreSQL still enforces message constraints,
but each process knows only its local connections and locks.

- Deliver events across instances through a backplane or managed SignalR service,
  with transport/session routing appropriate to that choice.
- Coordinate revocation and subscribe races across instances. A local semaphore
  cannot invalidate remote subscriptions; a backplane alone is not authorization.
- Define distributed presence/typing leases, expiry and aggregation.
- Decide which quotas are global and enforce them consistently.
- Share JWT configuration safely; coordinate migrations and deployment operations.
- Add durable publication if required, then measure load and failure recovery.

These components are not included in this repository.

## Why these tests and boundaries?

EF InMemory cannot exercise PostgreSQL constraints, locks, transactions or indexes.
Tests use PostgreSQL Testcontainers and real migrations. Real-time tests use
Kestrel and a real SignalR client; browser tests cover independent sessions through
real APIs. Unit/component tests isolate merge, retry and session-expiry edge cases.

Controllers/Hub handle transport concerns; use cases handle business rules.
Purpose-specific persistence interfaces expose needed operations without wrapping
every EF operation in a generic repository. A local registry gate fits the stated
single-instance scope, but can become a bottleneck and is not a distributed lock.

## Security and operational trade-offs

Identity hashes passwords. Claims identify callers. Membership gates message
reads/sends/subscriptions; notifications are recipient scoped and previews are
withheld after leave. Content renders as text. HTTP quotas and Hub invocation quotas
are separate because a WebSocket contains many invocations.

Access tokens stay in memory, so reload requires login. There are no refresh tokens
or immediate server-side logout revocation. Docker defaults to local HTTP; public
TLS and trusted-proxy setup remain deployment work. Users share IP-based quotas
behind the included proxy. Nginx error logging is disabled to avoid raw query tokens,
reducing proxy diagnostics. See [review findings](review-findings.md) and
[Docker notes](docker-compose.md) for details.
