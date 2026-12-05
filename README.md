# StockFlow — Event-Driven E-Commerce, Inventory & Orders Platform

> **EN** — A production-ready, full-stack event-driven platform combining a public customer storefront, guest-to-user cart transfer, transactional stock reservation holds (`FOR UPDATE`, `Idempotency-Key`, PostgreSQL sequences), placeholder payment gateway (PIX, Boleto, Bank Deposit, Credit Card), S3-compatible object storage (RustFS / AWS S3 / MinIO) with binary magic-bytes validation, admin inventory & RBAC management, decoupled `StockFlow.Api` + `StockFlow.Worker` hosts, RabbitMQ 3.13 (Transactional Outbox, publisher channel pooling, exponential-backoff retry queues & DLQ), SignalR WebSockets with Redis 7 horizontal backplane and role/user group segmentation, OpenTelemetry + Serilog JSON observability, RFC 7807 `ProblemDetails` + FluentValidation, Kubernetes `/health/live` & `/health/ready` probes, PostgreSQL 16 (5 EF Core Migrations + advisory lock), React 19 + TypeScript, 102 xUnit tests (including Testcontainers), and Docker Compose.
>
> **PT** — Uma plataforma full-stack orientada a eventos pronta para produção combinando loja pública para clientes, carrinho de compras com transferência automática do visitante ao logar, reserva transacional de estoque (`FOR UPDATE`, `Idempotency-Key`, sequence PostgreSQL), gateway de pagamento placeholder (PIX, Boleto, Depósito Bancário e Cartão de Crédito), object storage compatível com S3 (RustFS / AWS S3 / MinIO) com validação por *magic bytes*, gestão administrativa e RBAC, hosts desacoplados `StockFlow.Api` + `StockFlow.Worker`, RabbitMQ 3.13 (Transactional Outbox, pool de canais, filas de retry com backoff exponencial e DLQ), SignalR WebSockets com backplane horizontal Redis 7 e segmentação por grupos (`Admins` / `User:{userId}`), observabilidade OpenTelemetry + Serilog JSON, RFC 7807 `ProblemDetails` + FluentValidation, probes Kubernetes `/health/live` e `/health/ready`, PostgreSQL 16 (5 migrations EF Core + advisory lock), React 19 + TypeScript, 102 testes xUnit (incluindo Testcontainers) e Docker Compose.

---

## Key Features / Principais Funcionalidades

### 1. Public Storefront, Guest Cart & Checkout Stock Hold / Loja Pública, Carrinho e Reserva de Estoque
- **Storefront as Default Home (`http://localhost:3000`):** Visitors land directly on the customer store without needing to log in (`GET /api/products`, `GET /api/products/{id}`, `GET /api/categories`, `GET /api/checkout/config` are publicly accessible).
- **Guest Cart with Zero Stock Allocation → Automatic Transfer on Login:** Visitors can browse products, inspect individual product detail pages, and build a shopping cart (`stockflow-cart:guest`) **without logging in and without allocating or locking stock**. When they click to purchase and sign in (or register), their guest cart is automatically merged into their account's cart (`stockflow-cart:user:<username>`) and ready for checkout.
- **Parameterizable Stock Reservation During Payment (Default: 60 min / 1 hour):** Starting checkout (`POST /api/checkout/initiate` with `Idempotency-Key`) locks product rows in deterministic `ProductId` order (`SELECT ... FOR UPDATE`), generates collision-free order numbers via PostgreSQL `order_number_seq`, and temporarily holds `ReservedQuantity` until the payment deadline expires — preventing overselling and deadlocks while keeping physical `StockQuantity` intact until payment is confirmed. The duration (`Checkout:ReservationTimeoutMinutes`, default `60`, range `1–1440`) is configurable via environment variable or at runtime by an Admin in **Users & Settings** (`PUT /api/settings/checkout`).
- **Payment Gateway Placeholder (4 Methods):** Supports **PIX** (Copia e Cola), **Boleto Bancário** (linha digitável), **Depósito Bancário (`BankDeposit`)**, and **Cartão de Crédito (`CreditCard`)**, displaying generated payment instructions and a live countdown timer.
  - **Confirm Payment (`POST /api/checkout/{orderId}/confirm-payment` with `Idempotency-Key`):** Permanently deducts reserved stock, marks the order `Paid`, and dispatches all completion domain events (`payment.confirmed`, `stock.deducted`, `order.created`, `order.completed`, plus `stock.low` when applicable) through Outbox → Redis wakeup → `StockFlow.Worker` → RabbitMQ → SignalR (`Admins` & `User:{userId}`).
  - **Cancel or Automatic Expiration (`ReservationExpirationWorker` in `StockFlow.Worker`):** Cancelling checkout or letting the payment timer expire automatically sweeps overdue rows with `FOR UPDATE SKIP LOCKED`, releasing held stock (`stock.reservation_released`, `checkout.expired` / `order.cancelled`).

### 2. Hardened S3 Product Images & Per-Page Frontend Cache / Imagens em Object Storage S3 e Cache no Frontend
- **Hardened Optional Product Images (Magic Bytes + S3 Object Storage):** Admins can upload optional product images (`POST /api/products/upload-image`, JPG/PNG/WEBP/GIF up to 5 MB) validated by both file extension and **binary magic-byte signatures** (`ImageUploadValidator`), persisted to S3-compatible object storage (**RustFS** in Docker Compose, compatible with AWS S3 / MinIO / Cloudflare R2 via `AWSSDK.S3`, with local disk fallback), or linked via external URL.
- **Per-Page & Per-Product Frontend Cache (`frontend/src/api/productCache.ts`):** Every paginated product page (`search`, `categoryId`, `lowStockOnly`, `page`, `pageSize`) and every individual product detail page is cached in memory + `sessionStorage` (60s TTL) with a visible `HIT / API` cache indicator, manual refresh button, and automatic invalidation on product mutations, checkout actions, and live SignalR events.

### 3. Production Security, Separate Customer vs Admin Views & RBAC / Segurança, Visões Separadas e Perfis
- **Distinct User Profiles & Segmented SignalR Groups:**
  - **Customer (`Customer`):** Sees **Store**, **Cart**, and **My Orders** (`GET /api/checkout/my-orders`). Blocked (`403 Forbidden`) from all administrative endpoints and receives only scoped `OrderUpdated` SignalR pushes on their `User:{userId}` group.
  - **Administrator (`Admin`):** Sees **Dashboard** (served from the materialized `DashboardSnapshot` read model + SQL aggregates), **Products** (CRUD + S3 image upload + categories), **Orders**, **Users & Settings**, **Events**, **Health Check**, and **Store**, receiving `EventReceived`, `AlertUpdated`, and `DashboardUpdated` pushes exclusively on the `Admins` SignalR group.
- **Protected Role Changes & Hardened Auth:** Public registration (`POST /api/auth/register`) always creates a `Customer` account. Auth endpoints are protected by per-IP **Rate Limiting** (`10 req/min`, HTTP `429` + `Retry-After`), **fail-fast JWT secret validation** (`>= 32` bytes, no dev placeholders outside `Development`), salted **PBKDF2-SHA256** hashes, 60-minute JWTs, and 7-day rotating refresh tokens with **Reuse Detection / Token Family Revocation** (`RefreshToken.FamilyId`).

### 4. Observability, Health Probes & Diagnostics Dashboard / Observabilidade, Probes e Tela de Health Check
- **Distributed Tracing & Structured Logs:** OpenTelemetry W3C `traceparent` + `X-Correlation-Id` propagated across HTTP → `OutboxMessages` → RabbitMQ AMQP headers → consumers → Serilog compact JSON logs in both `StockFlow.Api` and `StockFlow.Worker`.
- **RFC 7807 `ProblemDetails` & Declarative Validation:** Centralized `GlobalExceptionHandler` (`application/problem+json` with `traceId`, `correlationId`, and `errors`) + `FluentValidation` across all request DTOs.
- **Kubernetes Probes & Admin Health Dashboard:** Dedicated `GET /health/live` (zero external calls) and `GET /health/ready` (PostgreSQL, RabbitMQ, Redis via `AddHealthChecks()`), plus the Admin **Health Check** tab (`GET /api/health/details`) inspecting `pg_stat_activity` vs `max_connections`, RabbitMQ queue saturation/DLQ, live API latency probes, and SignalR WebSocket state.

---

## Tech Stack / Stack

| Layer | Tech |
|---|---|
| Backend API | ASP.NET Core 8 (`StockFlow.Api`), Clean Architecture (`Domain` / `Application` / `Infrastructure`), `IExceptionHandler` (RFC 7807 `ProblemDetails`), `FluentValidation` |
| Background Host | Dedicated .NET 8 Generic Host (`StockFlow.Worker`) running `OutboxPublisherWorker`, `RabbitMqConsumerWorker`, `ReservationExpirationWorker`, and Redis outbox wakeup listener |
| Messaging | RabbitMQ 3.13 (`RabbitMQ.Client`), Topic Exchange, Transactional Outbox (`FOR UPDATE SKIP LOCKED`), bounded publisher channel pool with confirms, delayed exponential-backoff retry exchange/queues (`*.retry`), and Dead-Letter Queue (`stockflow.dlq`) |
| Real-time & Scale | ASP.NET Core SignalR (`/hubs/stockflow`) with **Redis 7 Backplane** (`AddStackExchangeRedis`), role/user group segmentation (`Admins` & `User:{userId}`), and atomic worker-to-API Redis relay |
| Data & Concurrency | Entity Framework Core 8 (5 versioned Migrations serialized via `pg_advisory_lock` + `--migrate-only` CLI), PostgreSQL 16 (`Npgsql`), `ConcurrencyStamp` optimistic locking, ordered `FOR UPDATE` row locking, `order_number_seq`, `IdempotencyRecords`, `DashboardSnapshots` read model |
| Object Storage | S3-compatible storage (`AWSSDK.S3`) backed by **RustFS** in Docker Compose (compatible with AWS S3 / MinIO / R2) + binary magic-bytes validation (`ImageUploadValidator`) |
| Auth & Security | PostgreSQL User Store (`Users` + `RefreshTokens` with `FamilyId` reuse detection), PBKDF2-SHA256, fail-fast JWT secret validation, ASP.NET Core `AddRateLimiter`, RBAC (`Admin` / `Customer`) |
| Observability | OpenTelemetry distributed tracing (`StockFlow` `ActivitySource`, ASP.NET Core + HttpClient + optional OTLP exporter), Serilog compact JSON logs, `CorrelationIdMiddleware`, Kubernetes `/health/live` & `/health/ready` |
| Docs | Swagger / OpenAPI |
| Tests & Linters | xUnit (**102 tests**: 91 unit + 11 Testcontainers PostgreSQL 16 / RabbitMQ 3.13 integration & concurrency stress tests), Roslyn Analyzers (`-warnaserror`), `dotnet format`, `oxlint` (`--deny-warnings`), `tsc` |
| Frontend | React 19 + TypeScript + Vite 8 + Nginx + Per-page/Per-product Cache |
| Infra | Docker Compose (7 services: Frontend, API, Worker, PostgreSQL 16, RabbitMQ 3.13, Redis 7, RustFS S3 + persistent volumes), GitHub Actions CI |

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

    subgraph Api["StockFlow.Api — Stateless HTTP & SignalR Host (:5000)"]
        direction TB
        Pipeline["HTTP Middleware & Probes\nCorrelationId + OpenTelemetry + Serilog JSON\nGlobalExceptionHandler (RFC 7807) + RateLimiter\n/health/live & /health/ready"]
        Controllers["Controllers + FluentValidation + RBAC\nFail-Fast JWT + Refresh Family Revocation\nIdempotencyService + ImageUploadValidator"]
        Hub["SignalR Hub (/hubs/stockflow)\nSegmented Groups: Admins & User:{userId}\n+ RedisRealtimeRelayService (atomic RPOP)"]
        AppLayer["StockFlow.Application\nProduct, Category, Order, Checkout,\nDashboard (Snapshot + SQL), UserManagement"]
        DomainLayer["StockFlow.Domain\nEncapsulated Aggregates (private set; + Factories)\nConcurrencyStamp + 19 Domain Events"]
    end

    subgraph Worker["StockFlow.Worker — Dedicated .NET 8 Background Host"]
        direction TB
        OutboxWorker["OutboxPublisherWorker\n(FOR UPDATE SKIP LOCKED +\nPooled Publisher Channels + Confirms)"]
        ConsumerWorker["RabbitMqConsumerWorker\n(4 Durable Queues + Trace Propagation +\nExponential Retry 2s→4s→8s → DLQ)"]
        ExpiryWorker["ReservationExpirationWorker\n(FOR UPDATE SKIP LOCKED Sweep)"]
        WorkerRedis["RedisOutboxSignalListener &\nRedisRealtimeNotifier (LPUSH)"]
    end

    subgraph Infra["Persistence, Cache & Object Storage"]
        Postgres[("PostgreSQL 16 (:5432)\n5 EF Core Migrations + pg_advisory_lock\norder_number_seq + FOR UPDATE / SKIP LOCKED\nUsers, RefreshTokens (FamilyId), Categories,\nProducts (ConcurrencyStamp), Orders,\nIdempotencyRecords, OutboxMessages (Trace),\nEventLogs, StockAlerts, DashboardSnapshots")]
        Redis[("Redis 7 (:6379)\nSignalR Horizontal Backplane\nPub/Sub: stockflow:outbox:notify\nList: stockflow:realtime:queue")]
        S3[("S3 Object Storage — RustFS (:9000 / :9001)\nBucket: stockflow-images (stockflow-s3-data)\nCompatible with AWS S3 / MinIO / R2")]
    end

    subgraph Broker["Messaging — RabbitMQ 3.13 (:5672 / UI :15672)"]
        Exchange["Topic Exchange\nstockflow.events"]
        QAudit["stockflow.audit.queue (#)"]
        QAlerts["stockflow.alerts.queue\n(stock.low, restored, released, product.*)"]
        QOrders["stockflow.orders.queue\n(order.#, checkout.#, payment.#)"]
        QDash["stockflow.dashboard.queue\n(product.#, stock.#, order.#, checkout.#, payment.#)"]
        RetryEx["Direct Retry Exchange\nstockflow.retry.exchange\n→ 4 Companion *.retry Queues (TTL)"]
        DLX["Dead-Letter Exchange\nstockflow.dlx → stockflow.dlq"]
    end

    StoreUI --> ProdCache
    StoreUI --> CartStore
    StoreUI -->|"Public / Customer HTTP + X-Correlation-Id"| Pipeline
    AdminUI -->|"Admin HTTP + X-Correlation-Id"| Pipeline
    Pipeline --> Controllers --> AppLayer --> DomainLayer
    Controllers -->|"Validated Magic Bytes (AWSSDK.S3)"| S3
    StoreUI -.->|"Direct Image Load (HTTP)"| S3
    AppLayer -->|"Atomic Tx (FOR UPDATE + Outbox + Trace)"| Postgres
    AppLayer -.->|"Outbox Wakeup Ping"| Redis
    Controllers -.->|"Readiness / pg_stat_activity"| Postgres
    Controllers -.->|"Readiness / QueueDeclarePassive"| Broker

    Redis -.->|"Sub-5ms Outbox Wakeup"| WorkerRedis
    WorkerRedis --> OutboxWorker
    OutboxWorker -->|"SKIP LOCKED Batch"| Postgres
    OutboxWorker -->|"Pooled Channel + Confirms\n(traceparent + CorrelationId)"| Exchange
    ExpiryWorker -->|"SKIP LOCKED Expired Holds"| Postgres

    Exchange --> QAudit
    Exchange --> QAlerts
    Exchange --> QOrders
    Exchange --> QDash

    QAudit --> ConsumerWorker
    QAlerts --> ConsumerWorker
    QOrders --> ConsumerWorker
    QDash --> ConsumerWorker

    ConsumerWorker -.->|"Transient Failure (Attempt 1..3)"| RetryEx
    RetryEx -.->|"TTL Expired (Per-Queue Re-route)"| QAudit
    RetryEx -.->|"TTL Expired (Per-Queue Re-route)"| QOrders
    ConsumerWorker -.->|"Retries Exhausted (BasicNack)"| DLX

    ConsumerWorker -->|"Audit Logs, Alerts,\nSQL DashboardSnapshot"| Postgres
    ConsumerWorker -->|"LPUSH Scoped Events"| WorkerRedis
    WorkerRedis --> Redis
    Redis -->|"Atomic RPOP + SignalR Backplane"| Hub
    Hub -->|"Admins Group:\nEventReceived, AlertUpdated, DashboardUpdated"| SignalRClient
    Hub -->|"User:{userId} Group:\nOrderUpdated"| SignalRClient
    SignalRClient -.->|"Auto-Invalidate Cache\n& Live UI Refresh"| ProdCache
    SignalRClient -.->|"Live Admin Updates"| AdminUI
```

### Checkout, Stock Hold & Event Flow / Fluxo de Compra, Reserva de Estoque e Eventos

```mermaid
sequenceDiagram
    actor Visitor as Visitor / Customer
    participant FE as React Storefront + Cache
    participant API as StockFlow.Api (HTTP + SignalR)
    participant DB as PostgreSQL 16 (FOR UPDATE + Outbox)
    participant Redis as Redis 7 (Wakeup + Backplane)
    participant Worker as StockFlow.Worker
    participant RMQ as RabbitMQ 3.13 (Events + Retry + DLQ)

    Visitor->>FE: Browse products (per-page cache) & add to Guest Cart
    Note over FE: Zero stock allocated while items are in cart
    Visitor->>FE: Click "Log in to Complete Purchase"
    FE->>API: POST /api/auth/login (Rate-Limited, X-Correlation-Id)
    API-->>FE: JWT + Rotating Refresh Token (FamilyId)
    Note over FE: Guest cart automatically merged into user's cart
    Visitor->>FE: Select PIX / Boleto / BankDeposit / CreditCard & start payment
    FE->>API: POST /api/checkout/initiate (Idempotency-Key + X-Correlation-Id)
    API->>DB: Tx: Idempotency check → FOR UPDATE (sorted ProductId) → nextval(order_number_seq) → ReserveStock + Outbox (TraceParent)
    API-->>Redis: Publish stockflow:outbox:notify wakeup
    API-->>FE: 201 Created (Payment reference + countdown + X-Trace-Id)
    Redis-->>Worker: Wake OutboxPublisherWorker immediately
    Worker->>DB: SELECT ... FOR UPDATE SKIP LOCKED (OutboxMessages)
    Worker->>RMQ: Pooled channel publishes stock.reserved & checkout.initiated (with traceparent)
    RMQ->>Worker: Consumers log audit, update SQL DashboardSnapshot & LPUSH realtime event
    Worker-->>Redis: LPUSH stockflow:realtime:queue
    Redis-->>API: Atomic RPOP → SignalR Backplane pushes Admins + User:{userId} (OrderUpdated)

    alt Customer confirms payment before timeout
        Visitor->>FE: Click "Confirm Payment" (Gateway Placeholder)
        FE->>API: POST /api/checkout/{id}/confirm-payment (Idempotency-Key)
        API->>DB: Tx: FOR UPDATE → Deduct StockQuantity, clear ReservedQuantity, Order=Paid + Outbox
        API-->>Redis: Outbox wakeup ping
        Worker->>RMQ: Publish payment.confirmed, stock.deducted, order.created, order.completed, stock.low
        RMQ->>Worker: Audit + Low-Stock Alerts + DashboardSnapshot → Redis → Segmented SignalR push
    else Payment window expires (default 60 min)
        Worker->>DB: ReservationExpirationWorker (FOR UPDATE SKIP LOCKED) → ReleaseReservedStock, Order=Expired + Outbox
        Worker->>RMQ: Publish stock.reservation_released & checkout.expired
        RMQ->>Worker: Audit + Alerts + DashboardSnapshot → Redis → SignalR push & cache invalidation
    end
```

### How the Event Flow Works / Como o Fluxo de Eventos Funciona

1. **Encapsulated Domain Events (`StockFlow.Domain/Events`):** Domain factories (`Product.Create`, `User.Create`) and aggregate methods enforce invariants (`private set;` on `StockQuantity`, `ReservedQuantity`, `Order.Status`, `User.Role`), refresh `ConcurrencyStamp`, and raise strongly-typed domain events.
2. **Transactional Outbox with Trace Propagation (`OutboxMessages`):** On `IUnitOfWork.SaveChangesAsync()`, domain events are serialized alongside the active `CorrelationId` and W3C `TraceParent` and saved to `OutboxMessages` in the **same PostgreSQL transaction** as entity changes — followed by a cross-process Redis wakeup ping (`stockflow:outbox:notify`).
3. **Decoupled Outbox Publisher (`StockFlow.Worker` / `OutboxPublisherWorker`):** Woken in milliseconds via Redis pub/sub (with polling fallback), locks batches safely across worker replicas with `FOR UPDATE SKIP LOCKED`, and publishes via a **bounded pool of confirm-enabled RabbitMQ channels** (`WaitForConfirmsOrDie`) carrying `X-Correlation-Id` and `traceparent` AMQP headers.
4. **Resilient RabbitMQ Consumers (`RabbitMqConsumerWorker`) + Segmented SignalR Push:** Four durable queues consume events with OpenTelemetry consumer spans and manual `BasicAck`/`BasicNack`. Transient failures are routed to per-queue delayed retry queues (`*.retry`) with bounded exponential backoff (`2s → 4s → 8s`, preserving the original routing key) before exhausted messages dead-letter into `stockflow.dlq`. Processed updates persist audit logs, stock alerts, and SQL-aggregated `DashboardSnapshots`, then push via Redis (`LPUSH` → atomic `RPOP` → SignalR Redis Backplane) to segmented `Admins` (`EventReceived`, `AlertUpdated`, `DashboardUpdated`) and `User:{userId}` (`OrderUpdated`) groups.
5. **Multi-Replica Safe Expiration Worker (`ReservationExpirationWorker`):** Runs inside `StockFlow.Worker`, sweeping overdue `AwaitingPayment` orders with `FOR UPDATE SKIP LOCKED` to release `ReservedQuantity` and emit expiration events without duplicate work across replicas.

### RabbitMQ Topology / Topologia RabbitMQ

| Resource | Type | Routing Keys / Bindings | Purpose / Finalidade |
|---|---|---|---|
| `stockflow.events` | Topic Exchange (durable) | — | Main domain event exchange |
| `stockflow.retry.exchange` | Direct Exchange (durable) | Routes by target queue name | Routes transient consumer failures into per-queue delayed retry queues |
| `stockflow.dlx` | Fanout Exchange (durable) | — | Dead-letter exchange for messages after retries are exhausted |
| `stockflow.dlq` | Queue (durable) | Bound to `stockflow.dlx` | Stores messages rejected with `BasicNack` after max retries |
| `stockflow.audit.queue` (+ `.retry`) | Queue (durable) | `#` | Idempotent audit trail persisted to `EventLogs` + `Admins` SignalR `EventReceived` push |
| `stockflow.alerts.queue` (+ `.retry`) | Queue (durable) | `stock.low`, `stock.restored`, `stock.reservation_released`, `product.updated`, `product.deleted` | Opens/updates/resolves `StockAlerts` + `Admins` SignalR `AlertUpdated` push |
| `stockflow.orders.queue` (+ `.retry`) | Queue (durable) | `order.#`, `checkout.#`, `payment.#` | Tracks checkout/payment/order lifecycle + scoped `User:{userId}` SignalR `OrderUpdated` push |
| `stockflow.dashboard.queue` (+ `.retry`) | Queue (durable) | `product.#`, `stock.#`, `order.#`, `checkout.#`, `payment.#` | Updates SQL-aggregated `DashboardSnapshot` read model + `Admins` SignalR `DashboardUpdated` push |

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

Everything (Frontend, Stateless API + SignalR Redis Backplane, Dedicated `StockFlow.Worker`, PostgreSQL 16 with 5 EF Core Migrations + Advisory Lock, RabbitMQ 3.13 + Management UI, Redis 7, and RustFS S3 Object Storage) is pre-configured with persistent volumes, healthchecks, and startup ordering:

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
- [x] **EF Core Versioned Migrations & Multi-Replica Safety:** Replaced `EnsureCreated` with 5 versioned EF Core 8 migrations serialized via PostgreSQL `pg_advisory_lock(782654321)` + `--migrate-only` CLI mode for isolated Kubernetes init containers/jobs.
- [x] **Real User Store, Refresh Tokens & RBAC:** Added PostgreSQL `Users` & `RefreshTokens` tables with PBKDF2-SHA256 password hashing, JWT + rotating refresh tokens, public `Customer` registration, separate Customer vs Admin UI portals, and Admin-only role management (`PUT /api/users/{id}/role`).
- [x] **Product Categories Entity & Pagination:** Normalized `Category` as a first-class entity with CRUD/domain events and added `PagedResult<T>` pagination across Products, Orders, and Events.
- [x] **SignalR WebSockets Push:** Added authenticated `/hubs/stockflow` pushing live RabbitMQ consumer updates (`EventReceived`, `AlertUpdated`, `DashboardUpdated`) to connected browsers.
- [x] **Health Check Observability Dashboard:** Built `/api/health/details` and the frontend **Health Check** dashboard displaying live PostgreSQL active vs max connections (`pg_stat_activity` / `max_connections`), RabbitMQ queue saturation, live API endpoint latency probes, SignalR state, and migration status.
- [x] **Public Storefront, Guest Cart Transfer, Optional Product Images & Payment Gateway Placeholder:** Made the customer storefront the default home screen without login, added optional product image uploads + per-page/per-product frontend caching, guest shopping cart with automatic transfer to the user account upon login (zero stock allocation while in cart), checkout stock hold with parameterizable 1-hour timeout (`ReservationExpirationWorker`), and a placeholder payment gateway supporting **PIX**, **Boleto**, **Bank Deposit**, and **Credit Card**.
- [x] **Full 7-Service Docker Compose Stack & 102 xUnit Tests Verified:** All 7 containers (`postgres`, `rabbitmq`, `redis`, `s3`, `api`, `worker`, `frontend`) built from scratch, running healthy with persistent volumes, 91 unit tests + 11 Testcontainers integration & concurrency stress tests passing, and verified live end-to-end.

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
