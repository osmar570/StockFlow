# StockFlow — Event-Driven E-Commerce, Inventory & Orders Platform

> **EN** — A full-stack event-driven platform combining a public customer storefront, shopping cart with guest-to-user transfer, checkout stock reservation holds, placeholder payment gateway (PIX, Boleto, Bank Deposit, Credit Card), admin inventory & role management, Health Check observability dashboard, ASP.NET Core 8 (Clean Architecture + EF Core Migrations + Transactional Outbox), RabbitMQ messaging, SignalR WebSockets real-time push, PostgreSQL 16, JWT + Refresh Tokens, React 19 + TypeScript, and Docker Compose.
>
> **PT** — Uma plataforma full-stack orientada a eventos combinando loja pública para clientes, carrinho de compras com transferência automática do visitante para o usuário ao logar, reserva temporária de estoque no pagamento, gateway de pagamento placeholder (PIX, Boleto, Depósito Bancário e Cartão de Crédito), gestão administrativa de estoque e perfis, dashboard de observabilidade Health Check, ASP.NET Core 8 (Clean Architecture + EF Core Migrations + Transactional Outbox), mensageria RabbitMQ, push em tempo real via SignalR WebSockets, PostgreSQL 16, JWT + Refresh Tokens, React 19 + TypeScript e Docker Compose.

---

## Key Features / Principais Funcionalidades

### 1. Public Storefront, Guest Cart & Checkout Stock Hold / Loja Pública, Carrinho e Reserva de Estoque
- **Storefront as Default Home (`http://localhost:3000`):** Visitors land directly on the customer store without needing to log in (`GET /api/products`, `GET /api/products/{id}`, `GET /api/categories`, `GET /api/checkout/config` are publicly accessible).
- **Guest Cart with Zero Stock Allocation → Automatic Transfer on Login:** Visitors can browse products, inspect individual product detail pages, and build a shopping cart (`stockflow-cart:guest`) **without logging in and without allocating or locking stock**. When they click to purchase and sign in (or register), their guest cart is automatically merged into their account's cart (`stockflow-cart:user:<username>`) and ready for checkout.
- **Parameterizable Stock Reservation During Payment (Default: 60 min / 1 hour):** Starting checkout (`POST /api/checkout/initiate`) temporarily holds `ReservedQuantity` on each product until the payment deadline expires — preventing overselling while keeping physical `StockQuantity` intact until payment is confirmed. The duration (`Checkout:ReservationTimeoutMinutes`, default `60`, range `1–1440`) is configurable via environment variable or at runtime by an Admin in **Users & Settings** (`PUT /api/settings/checkout`).
- **Payment Gateway Placeholder (4 Methods):** Supports **PIX** (Copia e Cola), **Boleto Bancário** (linha digitável), **Depósito Bancário (`BankDeposit`)**, and **Cartão de Crédito (`CreditCard`)**, displaying generated payment instructions and a live countdown timer.
  - **Confirm Payment (`POST /api/checkout/{orderId}/confirm-payment`):** Permanently deducts reserved stock, marks the order `Paid`, and dispatches all completion domain events (`payment.confirmed`, `stock.deducted`, `order.created`, `order.completed`, plus `stock.low` when applicable) through Outbox → RabbitMQ → SignalR.
  - **Cancel or Automatic Expiration (`ReservationExpirationWorker`):** Cancelling checkout or letting the payment timer expire automatically releases the held stock (`stock.reservation_released`, `checkout.expired` / `order.cancelled`).

### 2. Optional Product Images & Per-Page Frontend Cache / Imagens Opcionais e Cache no Frontend
- **Optional Product Images:** Admins can register or edit products with an optional image via file upload (`POST /api/products/upload-image`, JPG/PNG/WEBP/GIF up to 5 MB, served from `/uploads/...` and persisted in Docker volume `stockflow-uploads`) or by pasting an external image URL.
- **Per-Page & Per-Product Frontend Cache (`frontend/src/api/productCache.ts`):** Every paginated product page (`search`, `categoryId`, `lowStockOnly`, `page`, `pageSize`) and every individual product detail page is cached in memory + `sessionStorage` (60s TTL) with a visible `HIT / API` cache indicator, manual refresh button, and automatic invalidation on product mutations, checkout actions, and live SignalR events.

### 3. Separate Customer vs Admin Views & RBAC / Visões Separadas e Controle de Perfis
- **Distinct User Profiles:**
  - **Customer (`Customer`):** Sees **Store**, **Cart**, and **My Orders** (`GET /api/checkout/my-orders`). Blocked (`403 Forbidden`) from all administrative endpoints.
  - **Administrator (`Admin`):** Sees **Dashboard**, **Products** (CRUD + image upload + categories), **Orders**, **Users & Settings**, **Events**, **Health Check**, and **Store**.
- **Protected Role Changes:** Public registration (`POST /api/auth/register`) always creates a `Customer` account. Promoting or demoting a user (`Customer` ↔ `Admin`) is restricted exclusively to an existing **Admin** (`PUT /api/users/{id}/role`, protecting the last remaining Admin) or direct PostgreSQL updates, emitting `user.role_changed`.
- **Real User Store + Refresh Token Rotation:** Users are persisted in PostgreSQL (`Users` & `RefreshTokens`) with salted **PBKDF2-SHA256** password hashes, 60-minute JWT access tokens, 7-day rotating refresh tokens (`POST /api/auth/refresh`), silent frontend token refresh on `401`, and logout revocation (`POST /api/auth/revoke`).

### 4. Health Check Observability Dashboard / Tela de Health Check (Dashboard)
- Accessible to Admins via the **Health Check** tab (`GET /api/health/details` + live browser probes):
  - **PostgreSQL Diagnostics:** Validates connectivity, latency (ms), server version, applied EF Core migrations, pending Outbox count, and live connection pool telemetry from `pg_stat_activity` vs `max_connections` (**active**, **running**, **idle**, **max supported**, **available slots**, and `%` capacity gauge).
  - **RabbitMQ Messaging & Queue Saturation:** Validates broker connectivity, latency, and inspects all 5 queues via AMQP (`QueueDeclarePassive`), displaying message counts, active consumers, fill progress bars, and full/DLQ alerts (`Empty (OK)`, `Normal`, `High`, `Full`, `Has Failed Messages`).
  - **Live API Endpoints Probe & SignalR Status:** Probes 9 live backend endpoints from the browser in parallel, displaying HTTP status and response latency (ms) alongside live SignalR WebSocket state.

---

## Tech Stack / Stack

| Layer | Tech |
|---|---|
| Backend | ASP.NET Core 8, Clean Architecture (`Api` / `Application` / `Domain` / `Infrastructure`) |
| Messaging | RabbitMQ 3.13 (`RabbitMQ.Client`), Topic Exchange, Dead-Letter Exchange/Queue, Transactional Outbox |
| Real-time | ASP.NET Core SignalR (`/hubs/stockflow`) + `@microsoft/signalr` WebSockets |
| Data | Entity Framework Core 8 (versioned Migrations) + PostgreSQL 16 (`Npgsql`) |
| Auth & Security | PostgreSQL User Store (`Users` + `RefreshTokens`), PBKDF2-SHA256, JWT Bearer + Refresh Token Rotation, Role-Based Authorization (`Admin` / `Customer`) |
| Docs | Swagger / OpenAPI |
| Tests | xUnit (68 unit tests) |
| Frontend | React 19 + TypeScript + Vite 8 + Nginx + Per-page/Per-product Cache |
| Infra | Docker Compose (Frontend, Backend, PostgreSQL, RabbitMQ + persistent volumes), GitHub Actions CI |

---

## Event-Driven Architecture / Arquitetura Orientada a Eventos

### System Architecture Diagram / Desenho Arquitetural do Sistema

```mermaid
flowchart TB
    subgraph Client["Frontend — React 19 + TypeScript + Vite 8 (Nginx :3000)"]
        direction LR
        StoreUI["Public Storefront & Product Detail\n(Guest + Customer Portal)"]
        CartStore["Cart Storage\n(Guest Cart → Merged on Login;\nZero Stock Allocation)"]
        ProdCache["Frontend Product Cache\n(Per-Page & Per-Product,\n60s TTL + sessionStorage)"]
        AdminUI["Admin Portal\n(Dashboard, Products/Images,\nOrders, Users & Settings,\nEvents, Health Check)"]
        SignalRClient["SignalR Client\n(@microsoft/signalr WS)"]
    end

    subgraph Api["Backend — ASP.NET Core 8 Clean Architecture (:5000)"]
        direction TB
        Controllers["StockFlow.Api\nControllers + RBAC (Public / Auth / Admin)\nJWT + Refresh Token Rotation\nStatic /uploads + Health Diagnostics"]
        Hub["SignalR Hub\n(/hubs/stockflow)"]
        AppLayer["StockFlow.Application\nProduct, Category, Order, Checkout,\nUserManagement, Dashboard, EventProcessing"]
        DomainLayer["StockFlow.Domain\nAggregates: Product, Category, Order,\nUser, RefreshToken, SystemSetting\n19 Strongly-Typed Domain Events"]
        subgraph Workers["StockFlow.Infrastructure — Background Workers"]
            OutboxWorker["OutboxPublisherWorker\n(OutboxSignal + Publisher Confirms)"]
            ConsumerWorker["RabbitMqConsumerWorker\n(4 Durable Queues, Ack/Nack)"]
            ExpiryWorker["ReservationExpirationWorker\n(Releases Expired Payment Holds)"]
        end
    end

    subgraph Storage["Data & File Persistence"]
        Postgres[("PostgreSQL 16 (:5432)\nEF Core Migrations (v1 + v2)\nUsers, RefreshTokens, Categories,\nProducts (ImageUrl, ReservedQty),\nOrders, SystemSettings, OutboxMessages,\nEventLogs, StockAlerts, DashboardSnapshots")]
        Uploads[("Docker Volume\nstockflow-uploads\n(/app/uploads)")]
    end

    subgraph Broker["Messaging — RabbitMQ 3.13 (:5672 / UI :15672)"]
        Exchange["Topic Exchange\nstockflow.events"]
        QAudit["stockflow.audit.queue (#)"]
        QAlerts["stockflow.alerts.queue\n(stock.low, restored, released, product.*)"]
        QOrders["stockflow.orders.queue\n(order.#, checkout.#, payment.#)"]
        QDash["stockflow.dashboard.queue\n(product.#, stock.#, order.#, checkout.#, payment.#)"]
        DLX["Dead-Letter Exchange\nstockflow.dlx → stockflow.dlq"]
    end

    StoreUI --> ProdCache
    StoreUI --> CartStore
    StoreUI -->|"Public HTTP/JSON"| Controllers
    AdminUI -->|"Authenticated Admin HTTP/JSON"| Controllers
    Controllers --> AppLayer --> DomainLayer
    Controllers -->|"Image Upload / Static"| Uploads
    AppLayer -->|"Atomic Tx (Entities + Outbox)"| Postgres
    Controllers -.->|"pg_stat_activity & max_connections"| Postgres
    Controllers -.->|"AMQP QueueDeclarePassive"| Broker

    OutboxWorker -->|"Poll / Signal"| Postgres
    OutboxWorker -->|"Publish (Confirm)"| Exchange
    ExpiryWorker -->|"Sweep Expired Holds"| Postgres

    Exchange --> QAudit
    Exchange --> QAlerts
    Exchange --> QOrders
    Exchange --> QDash
    QAudit -.->|"BasicNack"| DLX
    QAlerts -.->|"BasicNack"| DLX
    QOrders -.->|"BasicNack"| DLX
    QDash -.->|"BasicNack"| DLX

    QAudit --> ConsumerWorker
    QAlerts --> ConsumerWorker
    QOrders --> ConsumerWorker
    QDash --> ConsumerWorker

    ConsumerWorker -->|"Audit Logs, Alerts, Snapshot"| Postgres
    ConsumerWorker -->|"EventReceived, AlertUpdated,\nDashboardUpdated"| Hub
    Hub -->|"WebSockets Push"| SignalRClient
    SignalRClient -.->|"Auto-Invalidate Cache\n& Live UI Refresh"| ProdCache
    SignalRClient -.->|"Live Dashboard / Events"| AdminUI
```

### Checkout, Stock Hold & Event Flow / Fluxo de Compra, Reserva de Estoque e Eventos

```mermaid
sequenceDiagram
    actor Visitor as Visitor / Customer
    participant FE as React Storefront + Cache
    participant API as StockFlow.Api + CheckoutService
    participant DB as PostgreSQL (Entities + Outbox)
    participant RMQ as RabbitMQ (stockflow.events)
    participant Exp as ReservationExpirationWorker
    participant WS as SignalR Hub (/hubs/stockflow)

    Visitor->>FE: Browse products (per-page cache) & add to Guest Cart
    Note over FE: Zero stock allocated while items are in cart
    Visitor->>FE: Click "Log in to Complete Purchase"
    FE->>API: POST /api/auth/login (or /register)
    API-->>FE: JWT + Refresh Token
    Note over FE: Guest cart automatically merged into user's cart
    Visitor->>FE: Select PIX / Boleto / BankDeposit / CreditCard & start payment
    FE->>API: POST /api/checkout/initiate
    API->>DB: ReserveStock (+ReservedQuantity) + Order (AwaitingPayment, +60m) + Outbox
    DB-->>RMQ: OutboxPublisherWorker publishes stock.reserved & checkout.initiated
    RMQ-->>WS: Consumers log audit, update projection & push SignalR update
    API-->>FE: Payment reference + live countdown timer

    alt Customer confirms payment before timeout
        Visitor->>FE: Click "Confirm Payment" (Gateway Placeholder)
        FE->>API: POST /api/checkout/{id}/confirm-payment
        API->>DB: Deduct physical stock, clear ReservedQuantity, Order=Paid + Outbox
        DB-->>RMQ: Publish payment.confirmed, stock.deducted, order.created, order.completed, stock.low
        RMQ-->>WS: Audit + Low-Stock Alerts + Dashboard Projection + Live SignalR push
    else Payment window expires (default 60 min)
        Exp->>DB: ReleaseReservedStock, Order=Expired + Outbox
        DB-->>RMQ: Publish stock.reservation_released & checkout.expired
        RMQ-->>WS: Audit + Alerts + Dashboard Projection + Cache invalidation
    end
```

### How the Event Flow Works / Como o Fluxo de Eventos Funciona

1. **Domain Events (`StockFlow.Domain/Events`):** Business methods on `Product`, `Category`, `Order`, and `User` enforce invariants and raise strongly-typed domain events.
2. **Transactional Outbox (`OutboxMessages`):** On `IUnitOfWork.SaveChangesAsync()`, domain events are serialized and saved to `OutboxMessages` in the **same PostgreSQL transaction** as entity changes — preventing lost events if the broker restarts or is briefly unavailable.
3. **Outbox Publisher (`OutboxPublisherWorker`):** Woken immediately via an in-process `OutboxSignal` after commits (with polling fallback), publishing each event to RabbitMQ with **publisher confirms** (`ConfirmSelect` + `WaitForConfirmsOrDie`) and persistent delivery mode.
4. **Dedicated RabbitMQ Consumers (`RabbitMqConsumerWorker`) + SignalR Push:** Four durable queues consume events independently with manual `BasicAck` / `BasicNack` (failed messages route automatically to `stockflow.dlq`), persisting audit logs, managing stock alerts, updating dashboard projections, and pushing live updates (`EventReceived`, `AlertUpdated`, `DashboardUpdated`) over SignalR WebSockets.
5. **Reservation Expiration Worker (`ReservationExpirationWorker`):** Periodically sweeps overdue `AwaitingPayment` orders whose payment window has expired, releasing `ReservedQuantity` and publishing expiration events.

### RabbitMQ Topology / Topologia RabbitMQ

| Resource | Type | Routing Keys / Bindings | Purpose / Finalidade |
|---|---|---|---|
| `stockflow.events` | Topic Exchange (durable) | — | Main domain event exchange |
| `stockflow.dlx` | Fanout Exchange (durable) | — | Dead-letter exchange for failed messages |
| `stockflow.dlq` | Queue (durable) | Bound to `stockflow.dlx` | Stores messages rejected with `BasicNack` |
| `stockflow.audit.queue` | Queue (durable) | `#` | Idempotent audit trail persisted to `EventLogs` + SignalR `EventReceived` push |
| `stockflow.alerts.queue` | Queue (durable) | `stock.low`, `stock.restored`, `stock.reservation_released`, `product.updated`, `product.deleted` | Opens/updates/resolves `StockAlerts` + SignalR `AlertUpdated` push |
| `stockflow.orders.queue` | Queue (durable) | `order.#`, `checkout.#`, `payment.#` | Tracks checkout, payment, and order lifecycle events |
| `stockflow.dashboard.queue` | Queue (durable) | `product.#`, `stock.#`, `order.#`, `checkout.#`, `payment.#` | Updates materialized `DashboardSnapshot` + SignalR `DashboardUpdated` push |

### Event Catalog / Catálogo de Eventos (19 eventos)

| Event | Routing Key | Trigger / Gatilho |
|---|---|---|
| `ProductCreatedEvent` | `product.created` | New product registered |
| `ProductUpdatedEvent` | `product.updated` | Product details, image, or stock updated |
| `ProductDeletedEvent` | `product.deleted` | Product deleted |
| `CategoryCreatedEvent` | `category.created` | New category created |
| `CategoryUpdatedEvent` | `category.updated` | Category updated |
| `CategoryDeletedEvent` | `category.deleted` | Category deleted |
| `StockDeductedEvent` | `stock.deducted` | Physical stock permanently deducted |
| `StockRestoredEvent` | `stock.restored` | Physical stock restored upon order cancellation |
| `StockReservedEvent` | `stock.reserved` | Stock temporarily held when checkout payment starts |
| `StockReservationReleasedEvent` | `stock.reservation_released` | Held stock released on checkout cancel or timeout expiry |
| `LowStockAlertEvent` | `stock.low` | Available stock at or below `MinimumStock` |
| `CheckoutInitiatedEvent` | `checkout.initiated` | Customer starts payment (PIX / Boleto / BankDeposit / CreditCard) |
| `PaymentConfirmedEvent` | `payment.confirmed` | Payment confirmed in placeholder gateway |
| `CheckoutExpiredEvent` | `checkout.expired` | Payment hold window expired without confirmation |
| `OrderCreatedEvent` | `order.created` | Order placed / confirmed |
| `OrderCompletedEvent` | `order.completed` | Order completed |
| `OrderCancelledEvent` | `order.cancelled` | Order cancelled |
| `UserRegisteredEvent` | `user.registered` | New user registered |
| `UserRoleChangedEvent` | `user.role_changed` | User profile promoted/demoted by an Admin |

---

## Database Migrations / Migrations EF Core

Schema changes are managed via versioned Entity Framework Core 8 migrations applied automatically on startup via `Database.MigrateAsync()`:

1. `20261204205906_InitialCreate` — Initial schema (`Categories`, `Products`, `Orders`, `OrderItems`, `Users`, `RefreshTokens`, `OutboxMessages`, `EventLogs`, `StockAlerts`, `DashboardSnapshots`).
2. `20261204221350_AddEcommerceCheckoutImagesAndSettings` — Adds `Products.ImageUrl`, `Products.ReservedQuantity`, checkout payment fields on `Orders` (`UserId`, `PaymentMethod`, `PaymentExpiresAt`, `PaidAt`, `PaymentReference`), and the `SystemSettings` table for runtime checkout timeout configuration.
3. `20261205021213_AddConcurrencySequenceAndIdempotency` — Adds `Products.ConcurrencyStamp` optimistic concurrency token, PostgreSQL `order_number_seq` sequence for collision-free `OrderNumber` generation, and `IdempotencyRecords` table for `Idempotency-Key` replay protection.
4. `20261205030000_AddRefreshTokenFamily` — Adds `RefreshTokens.FamilyId` (indexed, backfilled for existing rows) and `RefreshTokens.RevocationReason` to support refresh token reuse detection and full token-family revocation.
5. `20261205040000_AddOutboxTracingColumns` — Adds `OutboxMessages.CorrelationId` and `OutboxMessages.TraceParent` for distributed W3C trace/correlation propagation across HTTP → Outbox → RabbitMQ → Consumers.

> **Multi-replica safety:** Startup migrations are serialized via a PostgreSQL session advisory lock (`pg_advisory_lock(782654321)`) and can also be run as an isolated Kubernetes init container / job via `dotnet StockFlow.Api.dll --migrate-only` (with `Database__RunMigrationsOnStartup=false` on API replicas).

---

## How to Run / Como Rodar

### With Docker Compose (recommended / recomendado)

Everything (Frontend, Backend API + SignalR + Image Uploads, PostgreSQL 16 with EF Core Migrations, RabbitMQ 3.13 + Management UI) is pre-configured with persistent volumes, healthchecks, and startup ordering:

```bash
docker compose up --build
```

Services available as soon as the stack is healthy:

- **Frontend (Storefront + Admin Portal):** http://localhost:3000
- **Backend API & SignalR Hub (with Redis Backplane):** http://localhost:5000 — Swagger at http://localhost:5000/swagger — Hub at `ws://localhost:5000/hubs/stockflow`
- **Dedicated Background Worker (`StockFlow.Worker`):** Runs `OutboxPublisherWorker`, `RabbitMqConsumerWorker` (with exponential-backoff retry queues), and `ReservationExpirationWorker` independently of the HTTP API
- **Health Check:** http://localhost:5000/api/health
- **Redis 7 (SignalR Backplane & Outbox Wakeup):** `localhost:6379`
- **S3 Object Storage (RustFS):** API at http://localhost:9000 — Console at http://localhost:9001 (`stockflow` / `stockflow123`)
- **RabbitMQ Management UI:** http://localhost:15672 (`stockflow` / `stockflow`)
- **PostgreSQL 16:** `localhost:5432` (`stockflow` / `stockflow` / db `stockflow`)

Docker volumes configured in `docker-compose.yml`:
- `stockflow-postgres-data` — PostgreSQL data persistence
- `stockflow-rabbitmq-data` — RabbitMQ queues & metadata persistence
- `stockflow-s3-data` — S3-compatible object storage bucket (`stockflow-images`) for product images

### Demo Accounts / Contas de Demonstração

Seeded automatically on first run (sample data only; no real company data):

| Profile | Username | Password | Email | View / Acesso |
|---|---|---|---|---|
| **Customer** | `cliente` | `cliente123` | `cliente@stockflow.local` | Store, Cart, Checkout & My Orders |
| **Admin** | `admin` | `admin123` | `admin@stockflow.local` | Full Admin Portal (Dashboard, Products, Orders, Users & Settings, Events, Health Check, Store) |

> **Note / Nota:** Change `Jwt:Secret` and default passwords before any production deployment.

### Locally / Local

Prerequisites: .NET SDK 8, Node.js 20+, PostgreSQL 16, RabbitMQ 3.13 (or set `UseInMemoryDatabase=true` and `RabbitMq__Enabled=false` for in-memory local testing).

```bash
# API (applies EF Core migrations automatically on startup)
cd src/StockFlow.Api
dotnet run

# Frontend (another terminal)
cd frontend
npm install
npm run dev
```

---

## API Endpoints / Endpoints

| Method | Endpoint | Access | Description |
|---|---|---|---|
| GET | `/health/live` | Public | Kubernetes liveness probe (process alive, zero external dependency calls) |
| GET | `/health/ready` | Public | Kubernetes readiness probe verifying PostgreSQL, RabbitMQ, and Redis via ASP.NET Core `AddHealthChecks()` |
| GET | `/api/health` | Public | Lightweight summary check (API, PostgreSQL, RabbitMQ) |
| GET | `/api/health/details` | Admin | Full health dashboard diagnostics (PostgreSQL active/max connections, RabbitMQ queues fill/DLQ, migrations & runtime) |
| POST | `/api/auth/login` | Public | Login with username or email, returns JWT + Refresh Token |
| POST | `/api/auth/register` | Public | Register a new `Customer` account, returns JWT + Refresh Token |
| POST | `/api/auth/refresh` | Public | Rotate refresh token and issue a new JWT + Refresh Token pair |
| POST | `/api/auth/revoke` | Auth | Revoke refresh token (logout) |
| GET | `/api/auth/me` | Auth | Current authenticated user profile |
| GET | `/api/categories` | Public | List categories with product counts |
| GET | `/api/categories/{id}` | Public | Get one category |
| POST / PUT / DELETE | `/api/categories[/{id}]` | Admin | Manage categories (emits `category.*`, blocks delete if in use) |
| GET | `/api/products` | Public | Paginated product catalog (`?search&category&categoryId&lowStockOnly&page&pageSize`) |
| GET | `/api/products/{id}` | Public | Get product details (including `imageUrl`, `reservedQuantity`, `availableStock`) |
| POST | `/api/products/upload-image` | Admin | Upload optional product image validated via binary magic bytes (JPG/PNG/WEBP/GIF, max 5 MB) to S3/MinIO object storage |
| POST / PUT / DELETE | `/api/products[/{id}]` | Admin | Manage products & images (emits `product.*` + `stock.low`) |
| GET | `/api/checkout/config` | Public | Get available payment methods & current stock hold duration (minutes) |
| POST | `/api/checkout/initiate` | Auth | Start checkout, hold stock until timer expires (`stock.reserved`, `checkout.initiated`) |
| POST | `/api/checkout/{orderId}/confirm-payment` | Auth | Confirm payment in placeholder gateway (`payment.confirmed`, `stock.deducted`, `order.created`, `order.completed`) |
| POST | `/api/checkout/{orderId}/cancel` | Auth | Cancel pending checkout and release held stock (`stock.reservation_released`, `order.cancelled`) |
| GET | `/api/checkout/my-orders` | Auth | Authenticated customer's own paginated orders |
| GET | `/api/dashboard` | Admin | Totals, low-stock products, active alerts, processed events & broker status |
| GET / POST | `/api/orders[/{id}/cancel\|complete]` | Admin | Manage all orders (paginated, status & date filters) |
| GET | `/api/users` | Admin | List all users and their profiles |
| PUT | `/api/users/{id}/role` | Admin | Change user profile (`Admin` ↔ `Customer`, protects last Admin, emits `user.role_changed`) |
| GET / PUT | `/api/settings/checkout` | Admin | View or update checkout stock hold timeout (`1–1440` minutes) |
| GET | `/api/events` | Admin | Paginated RabbitMQ event audit stream (`?eventType&page&pageSize`) |
| GET | `/api/alerts` | Admin | Stock alerts managed asynchronously via RabbitMQ (`?activeOnly=true\|false`) |
| WS | `/hubs/stockflow` | Auth | Segmented SignalR hub (`Admins` group: `EventReceived`, `AlertUpdated`, `DashboardUpdated`; `User:{userId}` group: `OrderUpdated`) |

---

## Tests & Linters / Testes e Linters

```bash
# Backend linter (Roslyn analyzers + dotnet format), unit tests & Testcontainers integration tests
dotnet format StockFlow.sln --verify-no-changes --severity warn
dotnet build StockFlow.sln -c Release -warnaserror
dotnet test tests/StockFlow.Tests/StockFlow.Tests.csproj -c Release --no-build
dotnet test tests/StockFlow.IntegrationTests/StockFlow.IntegrationTests.csproj -c Release --no-build

# Frontend linter (oxlint --deny-warnings) & TypeScript typecheck
cd frontend
npm run lint
npm run typecheck
```

- **Backend Linter:** Configured via `.editorconfig` and `Directory.Build.props` (`EnableNETAnalyzers`, `AnalysisLevel=8.0-recommended`, `EnforceCodeStyleInBuild`) and enforced in GitHub Actions CI (`dotnet format --verify-no-changes` + `dotnet build -warnaserror`).
- **Frontend Linter:** Configured via `frontend/.oxlintrc.json` (157 rules across `react`, `typescript`, `oxc`, `import` including React 19 `rules-of-hooks` & `set-state-in-effect`) and enforced in CI (`npm run lint` with `--deny-warnings` + `npm run typecheck`).

**102 xUnit tests** (**91 unit tests** across 12 suites + **11 Testcontainers integration & concurrency tests** across 4 suites; **0 warnings, 0 errors**):
- **`StockFlow.IntegrationTests` (11 — real PostgreSQL 16 + RabbitMQ 3.13 via Testcontainers & `WebApplicationFactory<Program>`):**
  - **`ObservabilityIntegrationTests` (3):** Kubernetes `/health/live` (zero external checks) vs `/health/ready` (PostgreSQL + RabbitMQ + Redis), end-to-end `X-Correlation-Id` & W3C `X-Trace-Id`/`traceparent` propagation from HTTP requests into PostgreSQL `OutboxMessages`, and RFC 7807 `ProblemDetails` responses for FluentValidation (`400`) and `KeyNotFoundException` (`404`).
  - **`PostgresAndRabbitMqIntegrationTests` (3):** EF Core versioned migrations (5 versions) on real PostgreSQL 16, UNIQUE (`23505`) & FK `Restrict` (`23503`) constraints, `order_number_seq` monotonicity, live `pg_stat_activity` / `max_connections` & RabbitMQ queue diagnostics, real AMQP publish/consume into `EventLogs`, and real `BasicNack` → `stockflow.dlq` routing.
  - **`HttpPipelineIntegrationTests` (3):** end-to-end HTTP pipeline JWT auth & `[Authorize(Roles = "Admin")]` (`401`/`403`/`200`), multipart image upload magic-bytes validation & static serving, and full checkout lifecycle with `Idempotency-Key` replay (`X-Idempotent-Replayed: true`), `409 Conflict` detection, and payment confirmation.
  - **`ConcurrencyStressIntegrationTests` (2):** 12 parallel checkouts competing for the last single unit in stock (exact 1 × `201` + 11 × `409`, zero oversell) and 15 parallel checkouts competing for 5 units (exact 5 × `201` with unique `order_number_seq` order numbers + 10 × `409`).
- **`ObservabilityAndValidationTests` (5):** `CorrelationContext` ambient scope & `Activity` `traceparent` capture into `OutboxMessages`, FluentValidation rules across Product/Checkout/Auth/Role/Settings DTOs, advisory lock key determinism, and `EventEnvelope` trace metadata.
- **`ArchitectureAndScaleTests` (6):** reflection-verified DDD encapsulation (`private set;` on `Product.StockQuantity`/`ReservedQuantity`, `Order.Status`, `User.Role` + invariant factories), `DashboardService` reading directly from `DashboardSnapshot` read model (and SQL aggregates on date filters), `ProductRepository.GetInventoryMetricsAsync`, `RabbitMqRetryPolicy` exponential backoff & header preservation, companion retry queue naming, and resilient cross-process `OutboxSignal` wakeups.
- **`SecurityHardeningTests` (7):** fail-fast `JwtSecretValidator` (empty, short < 32 bytes, dev placeholder rejected outside `Development`), removal of hardcoded `JwtTokenService` fallback, refresh token reuse detection revoking the full token family without affecting other user sessions, `ImageUploadValidator` binary magic-bytes validation & extension mismatch rejection, `S3ImageStorageService` public URL builder, and idempotent per-user SignalR order lifecycle notifications.
- **`ConcurrencyAndIdempotencyTests` (5):** `Product.ConcurrencyStamp` token refresh on every mutation, optimistic `ConcurrencyConflictException` on stale stamp, `IdempotencyService` checkout replay without double stock hold, `409 Conflict` on key reuse with different payload, and per-user/endpoint isolation.
- **`ProductTests` (7)** & **`DomainEventsAndEntitiesTests` (8):** stock deduction/restoration, reservation holds, low-stock flags, order totals and transitions, `Category`/`User`/`RefreshToken` invariants, and all domain events.
- **`OrderServiceTests` (6)** & **`CategoryAndPaginationTests` (4):** order creation/cancellation stock integrity, duplicate SKU/category validation, category entity auto-creation/linking/delete guard, pagination & filtering across products/orders/events, and dashboard metrics aggregation.
- **`AuthServiceTests` (9)** & **`TodoFeaturesTests` (6):** PBKDF2-SHA256 random-salt hashing & invalid-hash rejection, JWT claim issuance, register/login by username or email, inactive-user rejection, refresh token rotation, reuse rejection, revocation, and user profile lookup.
- **`CheckoutAndRolesTests` (8):** optional product images, stock reservation hold without permanent deduction while awaiting payment across PIX/Boleto/BankDeposit/CreditCard, payment confirmation firing all completion events, cancellation and automatic timeout expiration releasing held stock, parameterizable reservation timeout, ownership guards, and Admin-only role promotion/demotion protecting the last admin.
- **`EventDrivenTests` (6)** & **`EventPipelineAndOutboxTests` (5):** Transactional Outbox staging, `OutboxSignal` wakeup & burst safety, event audit summaries + malformed payload fallback, per-queue idempotency, complete `StockAlert` open/update/partial-restore/resolve lifecycle, dashboard snapshot projection, SignalR real-time broadcast hooks, and `DbSeeder` idempotency.
- **`HealthDiagnosticsTests` (9):** PostgreSQL active/max connection thresholds, RabbitMQ queue fill classification (`Empty`, `Normal`, `High`, `Full`, DLQ alerts), and overall system status aggregation.

---

## Summary of Modifications / Histórico de Modificações

- [x] **Event-Driven Architecture with RabbitMQ & Transactional Outbox:** Refactored all domain mutations to emit domain events persisted atomically in `OutboxMessages`, published with confirms to `stockflow.events`, consumed across 4 durable queues + DLQ (`stockflow.dlq`), and audited idempotently.
- [x] **EF Core Versioned Migrations:** Replaced `EnsureCreated` with versioned EF Core 8 migrations (`InitialCreate` and `AddEcommerceCheckoutImagesAndSettings`) applied via `Database.MigrateAsync()` on startup.
- [x] **Real User Store, Refresh Tokens & RBAC:** Added PostgreSQL `Users` & `RefreshTokens` tables with PBKDF2-SHA256 password hashing, JWT + rotating refresh tokens, public `Customer` registration, separate Customer vs Admin UI portals, and Admin-only role management (`PUT /api/users/{id}/role`).
- [x] **Product Categories Entity & Pagination:** Normalized `Category` as a first-class entity with CRUD/domain events and added `PagedResult<T>` pagination across Products, Orders, and Events.
- [x] **SignalR WebSockets Push:** Added authenticated `/hubs/stockflow` pushing live RabbitMQ consumer updates (`EventReceived`, `AlertUpdated`, `DashboardUpdated`) to connected browsers.
- [x] **Health Check Observability Dashboard:** Built `/api/health/details` and the frontend **Health Check** dashboard displaying live PostgreSQL active vs max connections (`pg_stat_activity` / `max_connections`), RabbitMQ queue saturation, live API endpoint latency probes, SignalR state, and migration status.
- [x] **Public Storefront, Guest Cart Transfer, Optional Product Images & Payment Gateway Placeholder:** Made the customer storefront the default home screen without login, added optional product image uploads + per-page/per-product frontend caching, guest shopping cart with automatic transfer to the user account upon login (zero stock allocation while in cart), checkout stock hold with parameterizable 1-hour timeout (`ReservationExpirationWorker`), and a placeholder payment gateway supporting **PIX**, **Boleto**, **Bank Deposit**, and **Credit Card**.
- [x] **Full Docker Compose Stack & 68 Unit Tests Verified:** All 4 containers (`postgres`, `rabbitmq`, `api`, `frontend`) built from scratch, running healthy with persistent volumes, and verified live end-to-end.

---

## TODO — Production-Readiness & Senior Architecture Roadmap

### 1. Concurrency & Consistency / Concorrência e Consistência
- [x] **Optimistic/pessimistic concurrency control on stock:** Added `Product.ConcurrencyStamp` optimistic concurrency token (`ConcurrencyConflictException` → `409 Conflict`) + transactional ordered row-level locking (`SELECT ... FOR UPDATE` sorted by `ProductId` to prevent deadlocks and overselling).
- [x] **PostgreSQL Sequence for `OrderNumber`:** Replaced `CountAsync() + 1` with PostgreSQL `order_number_seq` (`SELECT nextval('order_number_seq')::int`) synchronized on startup.
- [x] **Multi-replica safe background workers:** Upgraded `OutboxPublisherWorker` and `ReservationExpirationWorker` (`ListExpiredAwaitingPaymentForUpdateAsync`) to use `FOR UPDATE SKIP LOCKED` inside transactions.
- [x] **API Idempotency (`Idempotency-Key`):** Added `IdempotencyRecords` + `IdempotencyService` supporting `Idempotency-Key` headers (with SHA-256 payload hash validation and `X-Idempotent-Replayed: true`) on `POST /api/checkout/initiate` and `POST /api/checkout/{orderId}/confirm-payment`, integrated end-to-end in the frontend.

### 2. Production Security / Segurança em Produção
- [x] **Segment SignalR broadcasts by role/user groups:** `StockFlowHub` assigns connections to `Admins` and `User:{userId}` groups on connect; `SignalRRealtimeNotifier` routes `EventReceived`/`AlertUpdated`/`DashboardUpdated` exclusively to `Admins` and scoped `OrderUpdated` notifications to `User:{userId}`.
- [x] **Rate Limiting & brute-force protection:** Enabled ASP.NET Core `AddRateLimiter` with a strict per-IP `"auth"` policy (`10 req/min`, HTTP `429` + `Retry-After`) on `/api/auth/login`, `/api/auth/register`, and `/api/auth/refresh`, plus a global per-IP API limiter (`200 req/min`, `/api/health` exempt).
- [x] **Fail-fast secret validation on startup:** Removed hardcoded `Jwt:Secret` fallbacks from `appsettings.json`, `Program.cs`, and `JwtTokenService`; `JwtSecretValidator` fails startup immediately if missing, shorter than 32 UTF-8 bytes, or using a development placeholder outside `Development`.
- [x] **Hardened image uploads & Object Storage:** Added `ImageUploadValidator` verifying binary *magic bytes* (JPEG/PNG/GIF/WEBP) and extension parity, plus `IImageStorageService` backed by S3-compatible object storage (`AWSSDK.S3` + RustFS container in `docker-compose.yml`, compatible with AWS S3 / MinIO / R2, with local fallback).
- [x] **Refresh Token Reuse Detection (Token Family Revocation):** Added `RefreshToken.FamilyId` + `RevocationReason` (EF Core Migration #4); presenting any already-revoked refresh token immediately revokes all active tokens in that session's family without impacting other logged-in devices.

### 3. Architecture, Messaging & Scale / Arquitetura, Mensageria e Escala
- [x] **Extract dedicated `StockFlow.Worker` host:** Decoupled `OutboxPublisherWorker`, `RabbitMqConsumerWorker`, and `ReservationExpirationWorker` into a standalone `StockFlow.Worker` .NET Generic Host (`src/StockFlow.Worker/` + `docker-compose.yml` `worker` service), added Redis 7 + SignalR Redis Backplane (`AddStackExchangeRedis`) for horizontal API scaling, cross-process Redis outbox wakeups, and atomic worker-to-API realtime relay (`RedisRealtimeNotifier` → `RedisRealtimeRelayService`).
- [x] **RabbitMQ retry with backoff & channel pooling:** Added `stockflow.retry.exchange` + per-queue companion delayed retry queues (`*.retry`) with bounded exponential backoff (`2s → 4s → 8s`, preserving original routing keys) before routing exhausted messages to `stockflow.dlq`, and replaced per-message `IModel` creation in `RabbitMqEventBus` with a bounded confirm-enabled publisher channel pool.
- [x] **Serve Dashboard from `DashboardSnapshot` read model / SQL aggregation:** Updated `DashboardService.GetAsync` to serve unfiltered metrics directly from the materialized `DashboardSnapshots` projection and use database-side SQL aggregations (`GetInventoryMetricsAsync`) for date-filtered queries and `HandleDashboardProjectionAsync` (zero full-table product loads).
- [x] **Stricter DDD encapsulation:** Changed `Product.StockQuantity`, `Product.ReservedQuantity`, `Order.Status`, and `User.Role` to `private set;` and added invariant-enforcing domain factories (`Product.Create`, `User.Create`) so all state transitions go strictly through domain methods.

### 4. Integration & Concurrency Testing / Testes de Integração e Concorrência
- [x] **Testcontainers (PostgreSQL + RabbitMQ):** Added `tests/StockFlow.IntegrationTests` with a shared `IntegrationTestFixture` running ephemeral `postgres:16-alpine` and `rabbitmq:3.13-management-alpine` containers (`PostgresAndRabbitMqIntegrationTests`), validating all 4 EF Core migrations, UNIQUE/FK constraints, `order_number_seq`, `pg_stat_activity` queries, real AMQP publish/consume, and `stockflow.dlq` dead-letter routing (wired into GitHub Actions CI).
- [x] **HTTP pipeline tests (`WebApplicationFactory<Program>`):** Added `HttpPipelineIntegrationTests` verifying JWT authentication, `[Authorize(Roles = "Admin")]` (`401`/`403`/`200`), multipart image upload magic-bytes enforcement, and end-to-end checkout + `Idempotency-Key` replay/conflict handling.
- [x] **Concurrency stress tests:** Added `ConcurrencyStressIntegrationTests` firing 12 parallel checkouts against the last unit in stock and 15 parallel checkouts against 5 units in real PostgreSQL (`FOR UPDATE`), asserting zero overselling and unique sequential order numbers.

### 5. Observability & Operational Excellence / Observabilidade e Qualidade Operacional
- [x] **Distributed tracing & `CorrelationId` (OpenTelemetry + Serilog):** Configured OpenTelemetry tracing (`StockFlowTelemetry.ActivitySourceName`, ASP.NET Core + HttpClient instrumentation, optional OTLP exporter) and Serilog compact JSON logging in both `StockFlow.Api` and `StockFlow.Worker`; `CorrelationIdMiddleware` propagates `X-Correlation-Id` and W3C `traceparent`/`X-Trace-Id` from HTTP → `OutboxMessages` (Migration #5) → RabbitMQ AMQP headers → consumers → structured JSON logs.
- [x] **Global exception handling (`IExceptionHandler` + RFC 7807 `ProblemDetails`) & FluentValidation:** Added `GlobalExceptionHandler` (`application/problem+json` with `traceId`, `correlationId`, and `errors`) + declarative FluentValidation validators + `ValidationActionFilter`, eliminating repetitive `try/catch` blocks across all API controllers.
- [x] **Dedicated migration job / advisory lock for multi-replica deploys:** Serialized `DbSeeder.SeedAsync` with a PostgreSQL session advisory lock (`pg_advisory_lock(782654321)`) and added `Database:RunMigrationsOnStartup` + `--migrate-only` CLI mode for isolated Kubernetes init containers / migration jobs.
- [x] **Kubernetes-style Liveness vs Readiness probes:** Exposed `GET /health/live` (process alive, zero external calls) and `GET /health/ready` (PostgreSQL + RabbitMQ + Redis readiness via ASP.NET Core `AddHealthChecks()`, exempt from rate limiting, wired into `docker-compose.yml`).
