# Real-Time Chat

A full-stack real-time chat application: public and private rooms, direct messages, live presence, typing indicators and read receipts.

**Back end:** ASP.NET Core (.NET 10) Web API · SignalR · EF Core + Npgsql (PostgreSQL 16) · JWT auth
**Front end:** plain HTML, CSS and JavaScript (ES modules, no framework) with the `@microsoft/signalr` client, served from `wwwroot`
**Tooling:** xUnit + Moq · Docker Compose

---

## Features

- **Accounts:** register and sign in with JWT bearer tokens. Passwords are hashed with ASP.NET Core Identity's PBKDF2 `PasswordHasher`.
- **Conversations:**
  - Public rooms: anyone can discover and join them.
  - Private rooms: invite only.
  - 1:1 direct messages: created on demand and reused afterwards.
- **Room administration:** creators are admins. Admins can remove members and invite people to private rooms. When the last admin leaves, the longest-standing member is promoted.
- **Real-time messaging over SignalR:** send, edit and delete (soft delete) your own messages, and changes appear instantly in every open tab.
- **Presence:** online dots and "last seen" times. The in-memory connection tracker handles **multiple tabs per user**: you go offline only when your last tab closes.
- **Typing indicators:** sending is throttled on the client, and stale indicators expire automatically.
- **Read receipts and unread badges:** a per-member `LastReadMessageId` pointer drives unread counts in the sidebar and "Seen by…" under your latest message.
- **Infinite scroll:** history is cursor-paginated (`?before={messageId}&limit=30`) and the scroll position is preserved while older messages load.
- **Search:** find messages within a conversation and users by username.
- **Modern UI:** responsive layout (desktop three-pane, tablet drawer, mobile off-canvas), light and dark mode, toasts, keyboard shortcuts (Enter to send, Shift+Enter for a new line, ↑ to edit your last message, Esc to cancel).
- **Resilience:** automatic SignalR reconnect with a full state resync afterwards, plus an offline banner.

## Screenshots

| Light | Dark |
|---|---|
| ![Chat — light mode](docs/screenshots/chat-light.png) | ![Chat — dark mode](docs/screenshots/chat-dark.png) |

| Sign in | Mobile |
|---|---|
| ![Sign in](docs/screenshots/login.png) | ![Mobile layout](docs/screenshots/chat-mobile.png) |

---

## Quick start (Docker)

```bash
docker compose up --build
```

Open **http://localhost:8080** and sign in with a demo account:

| Username | Password       |
|----------|----------------|
| `alice`  | `Password123!` |
| `bob`    | `Password123!` |
| `carol`  | `Password123!` |

Open two browsers (or a normal and a private window) as different users to see real-time updates.

The image build also runs the unit tests, so a failing test fails the build. For anything beyond a demo, set your own secrets:

```bash
export JWT_KEY="$(openssl rand -base64 48)"
export POSTGRES_PASSWORD="something-strong"
docker compose up --build -d
```

## Running locally (without Docker)

Prerequisites: the [.NET 10 SDK](https://dotnet.microsoft.com/download) and PostgreSQL 16 on `localhost:5432` (user `postgres`, password `postgres`). You can change the connection string in `src/RealTimeChat.Api/appsettings.json`.

```bash
# start only the database from compose (optional)
docker compose up -d db

# run the API + front end (Development profile ships a dev JWT key)
dotnet run --project src/RealTimeChat.Api
```

The app applies EF Core migrations and seeds demo data on startup. Then open **http://localhost:5157**.

### Tests

```bash
dotnet test
```

There are 70 tests covering:

- **Services:** auth, conversations, messages, users, tokens and the presence tracker, using EF Core InMemory and a deterministic `TimeProvider`.
- **Hub authorization:** non-members cannot send, type, read or search; only authors can edit or delete; former members lose access; `[Authorize]` is enforced; app errors become `HubException` without leaking unexpected exceptions.

### Migrations

```bash
dotnet tool install -g dotnet-ef --version 10.0.15
dotnet ef migrations add <Name> --project src/RealTimeChat.Api -o Data/Migrations
```

---

## Architecture

```
┌──────────────────────── Browser ────────────────────────┐
│  index.html (auth)          chat.html (app)             │
│  js/api.js  ── REST (fetch + Bearer JWT) ──────────┐    │
│  js/hub.js  ── WebSocket (SignalR, ?access_token) ─┼─┐  │
└────────────────────────────────────────────────────┼─┼──┘
                                                     │ │
┌──────────────── ASP.NET Core (.NET 10) ────────────┼─┼──┐
│  Controllers (/api/*)  ◄───────────────────────────┘ │  │
│        │   ChatNotifier ──► IHubContext ──┐          │  │
│        ▼                                  ▼          │  │
│  Services  ◄──────────────────────  ChatHub (/hubs/chat)│
│  ├─ AuthService / TokenService          ├─ groups: conv:{id}
│  ├─ ConversationService                 ├─ AppExceptionHubFilter
│  ├─ MessageService                      └─ PresenceTracker (singleton,
│  └─ UserService                             multi-connection per user)
│        │                                                │
│        ▼  EF Core (Npgsql)                              │
└────────┼────────────────────────────────────────────────┘
         ▼
   PostgreSQL 16
```

**Layers:**

- **Controllers** are thin. They read the user id from the JWT, call a service and, for membership changes, call `IChatNotifier`.
- **Services** hold all business rules and authorization checks (`EnsureMemberAsync`, admin checks, author checks). Both REST and the hub go through them, so the rules are enforced in one place and can be unit-tested without HTTP or SignalR.
- **ChatHub** is a strongly typed `Hub<IChatClient>`. On connect it adds the connection to one group per conversation the user belongs to and registers it in the `PresenceTracker`. Every hub method re-validates membership through the services, so a stale group subscription never grants access.
- **ChatNotifier** turns REST-side changes (new room, DM, join, leave, invite, remove) into hub group changes for all of a user's live connections, plus `ConversationAdded`, `ConversationRemoved`, `MemberJoined` and `MemberLeft` events.
- **Errors:** services throw typed `AppException`s (`ValidationException`, `ForbiddenException`, `NotFoundException`, …). An `IExceptionHandler` maps them to RFC 7807 ProblemDetails for REST, and an `IHubFilter` maps them to `HubException` for SignalR.

### Data model

| Table                  | Columns                                                                 |
|------------------------|-------------------------------------------------------------------------|
| `users`                | Id, Username (unique), Email (unique), PasswordHash, AvatarUrl, LastSeenAt |
| `conversations`        | Id, Type (`PublicRoom`/`PrivateRoom`/`Direct`), Name, CreatedById, CreatedAt |
| `conversation_members` | (ConversationId, UserId) PK, Role (`Admin`/`Member`), LastReadMessageId, JoinedAt |
| `messages`             | Id (bigint identity), ConversationId, SenderId, Content, CreatedAt, EditedAt, IsDeleted |

The index `ix_messages_conversation_created_desc` on `(ConversationId, CreatedAt DESC)` serves history pages and "last message" lookups.

**Pagination** is keyset-based: `before` is a message id. The server resolves that message's `CreatedAt` and returns rows where `(CreatedAt, Id) < (cursor.CreatedAt, cursor.Id)`, so pages stay stable while new messages arrive and timestamp ties are handled.

**Unread count** is the number of non-deleted messages from other people with `Id > LastReadMessageId`. Sending a message advances your own pointer, and pointers only move forward.

### REST API

All endpoints except auth require `Authorization: Bearer <token>`.

| Method | Route | Description |
|---|---|---|
| POST | `/api/auth/register` | Create an account (auto-joins the oldest public room) |
| POST | `/api/auth/login` | Get a JWT |
| GET | `/api/users/me` | Current user |
| GET | `/api/users/search?q=` | Search users by username |
| GET | `/api/conversations` | My conversations with last message and unread count |
| GET | `/api/conversations/public` | Browse public rooms |
| GET | `/api/conversations/{id}` | Conversation details and members (with presence) |
| GET | `/api/conversations/{id}/summary` | One conversation's sidebar summary |
| POST | `/api/conversations` | Create a room `{ name, type: "PublicRoom" \| "PrivateRoom", memberIds? }` |
| POST | `/api/conversations/direct/{userId}` | Get or create a DM (201 when created, 200 when existing) |
| POST | `/api/conversations/{id}/join` | Join a public room |
| POST | `/api/conversations/{id}/leave` | Leave a room |
| POST | `/api/conversations/{id}/invite` | Invite `{ userIds: [...] }` (admins only for private rooms) |
| DELETE | `/api/conversations/{id}/members/{userId}` | Remove a member (**admin only**) |
| GET | `/api/conversations/{id}/messages?before={cursor}&limit=30` | Cursor-paginated history (oldest first, `nextCursor`) |
| GET | `/api/conversations/{id}/messages/search?q=` | Search messages in a conversation |
| GET | `/health` | Liveness probe |

### SignalR hub: `/hubs/chat`

Browsers authenticate with `?access_token=<jwt>`, because WebSocket requests can't carry headers.

| Client → server | Server → client events |
|---|---|
| `SendMessage(conversationId, content)` → `MessageDto` | `MessageReceived(message)` |
| `EditMessage(messageId, content)` → `MessageDto` | `MessageEdited(message)` |
| `DeleteMessage(messageId)` | `MessageDeleted({ conversationId, messageId })` |
| `StartTyping(conversationId)` / `StopTyping(conversationId)` | `UserTyping({ conversationId, userId, username, isTyping })` |
| `MarkAsRead(conversationId, messageId)` | `ReadReceipt({ conversationId, userId, messageId, readAt })` |
| | `UserOnline` / `UserOffline({ userId, lastSeenAt })`, sent to people who share a conversation |
| | `ConversationAdded(id)`, `ConversationRemoved(id)`, `MemberJoined`, `MemberLeft` |

### Project structure

```
RealTimeChat/
├─ src/RealTimeChat.Api/
│  ├─ Common/        exceptions, exception handler, JWT options, claims helpers
│  ├─ Contracts/     request/response DTOs
│  ├─ Controllers/   Auth, Conversations, Users
│  ├─ Data/          ChatDbContext, DbSeeder, design-time factory, Migrations/
│  ├─ Domain/        User, Conversation, ConversationMember, Message, enums
│  ├─ Hubs/          ChatHub, IChatClient, ChatNotifier, AppExceptionHubFilter
│  ├─ Services/      Auth, Token, Conversation, Message, User, PresenceTracker
│  ├─ wwwroot/       index.html, chat.html, css/, js/, lib/signalr/
│  └─ Program.cs
├─ tests/RealTimeChat.Tests/   xUnit tests (services + hub)
├─ docs/screenshots/
├─ Dockerfile
└─ docker-compose.yml
```

### Configuration

| Key | Default | Notes |
|---|---|---|
| `ConnectionStrings:Default` | `Host=localhost;…` | PostgreSQL connection string |
| `Jwt:Key` | *(empty, dev key in Development)* | **Required**, at least 32 characters. The app refuses to start without it |
| `Jwt:Issuer` / `Jwt:Audience` | `RealTimeChat` | |
| `Jwt:ExpiryMinutes` | `1440` | |
| `Database:MigrateOnStartup` | `true` | Apply EF migrations at boot |
| `Database:Seed` | `true` | Seed demo data when the database is empty |

Environment variables use `__` as the separator, for example `Jwt__Key`.

### Scaling note

Presence is tracked in-process, which is right for a single instance. To run several instances, add a SignalR backplane (Redis or Azure SignalR Service) and move `PresenceTracker` to a shared store such as Redis. Its interface (`IPresenceTracker`) is already abstracted for that swap.
