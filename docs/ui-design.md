# Interface design and verification

The interface uses Vietnamese throughout. The blue/purple dark theme is implemented
in the existing React application; rooms, messages, notifications and presence still
come from the existing REST API and SignalR connection.

## Components and layout

- `frontend/src/index.css`: shared color, spacing, radius and shadow tokens;
  responsive layout, independent scroll regions and reduced-motion rules.
- `frontend/src/components/ui.tsx`: Button, Input, Avatar, Badge, Brand, Skeleton
  and ConnectionStatus. Initials are derived from usernames, not profile uploads.
- `Icon.tsx`: one small outline SVG family, with decorative icons hidden from
  assistive technology. Interactive controls retain accessible text names.
- `Modal.tsx`: native modal dialog, explicit Tab wrapping, Escape dismissal and
  focus restoration. Mobile navigation and member drawers reuse this component.
- `MessageText.tsx`: plain React text with highlighted ASCII `@username` tokens;
  no HTML interpretation. Highlighting indicates syntax, not recipient membership.
- ChatLayout retains one connection manager per authenticated session. Opening a
  panel, changing viewport or updating presence does not recreate the manager.

Above 1100px, the room can display a member panel beside the conversation. On
tablets it opens as a drawer; at 760px and below, room navigation also becomes a
drawer. Chat uses `100dvh`, independent scrolling and bottom safe-area padding.
Auth and public-room browsing remain scrollable when their content needs space.

Messages display initials, sender, local time, date separators and a subtle own
message accent. Consecutive messages by the same sender on the same day within
five minutes share a visual group; sender/time remain available to screen readers.
The existing server-ID merge, retry IDs, cursor loading, scroll anchors, new-message
indicator, IME handling and reconnect/catch-up logic remain in place.

Member status means **subscribed to this room**, not globally online. The member
panel uses the same live RoomPresence snapshot as the conversation. Unknown
presence stays unknown until a snapshot arrives; it is not fabricated as offline.

## Contrast

Measured using WCAG relative sRGB luminance (normal state):

| Foreground / background | Ratio |
| --- | --- |
| Main text / panel | 14.79:1 |
| Secondary text / hover surface | 6.55:1 |
| Disabled primary button | 6.09:1 |
| White / primary gradient blue endpoint | 5.68:1 |
| White / primary gradient purple endpoint | 5.94:1 |
| Mention text / highlight | 8.62:1 |
| Error text / error surface | 9.59:1 |

The primary button uses darker blue/purple shades than the decorative accents to
keep small white labels legible. Focus has an explicit outline; connection and
member states include text instead of depending on color alone.

## Local verification

From `frontend`, with the real Docker application running:

```powershell
npm run lint
npm run typecheck
npm run build
npm test
$env:E2E_BASE_URL = 'http://localhost:18082' # use your Compose frontend port
npx playwright test
```

`interface.spec.ts` checks desktop 1440×900, mobile 390×844 and 320×568, and a reduced-height
390×500 viewport; no horizontal page overflow, visible composer, modal/drawer
Escape and focus, empty rooms, long URLs, literal HTML text, retry after a failed
network request and a single transport while toggling panels. It creates isolated
accounts and rooms through the real backend. Network failure is injected only in
the test; the application has no mock-data path.

The other browser tests cover two authenticated contexts, public/private rooms,
real-time messages, multi-page reconnect catch-up, notifications, read-state sync,
presence, typing and access revocation. Unit tests additionally check mention
boundaries and literal HTML rendering. jsdom's dialog shim only supplies open/close
state; actual keyboard behavior is checked in Chromium.

To refresh screenshots from the real application:

```powershell
$env:UI_SCREENSHOTS = '1'
npx playwright test interface.spec.ts
Remove-Item Env:UI_SCREENSHOTS
```

Screenshots in `docs/images` include login, welcome, creation/invitation dialogs,
empty room, desktop/mobile conversation, notifications and mobile drawers. They
contain only dedicated test accounts and messages created for this check.

## Limits of verification

Browser checks use desktop Chromium with resized viewports. A smaller viewport
approximates available keyboard space; it does not verify real iOS/Android virtual
keyboard behavior, device safe areas, Safari/Firefox or a physical screen reader.
No accessibility certification or load/latency claim is implied. Backend code and
contracts are unchanged by this visual update; backend test suites are not rerun
for it. The existing single-instance and session/outbox limitations still apply.

Verification on 2026-10-22: ESLint, TypeScript and production build passed;
47 unit/component tests and all 5 Playwright scenarios passed against the local
Docker backend and PostgreSQL. Screenshots were inspected at desktop and mobile
sizes. The final narrow-header CSS adjustment was followed by another production
build and the responsive-interface browser scenario.
