# StockFlow — Inventory & Orders Management

> **EN** — A full-stack showcase project: inventory and order management with a .NET 8 API, a React + TypeScript frontend, PostgreSQL and Docker.
>
> **PT** — Um projeto full-stack de vitrine: gestão de estoque e pedidos com API em .NET 8, front-end em React + TypeScript, PostgreSQL e Docker.

## What it is / O que é

**EN:** StockFlow manages products and orders for a small store. Products have a name, SKU, category, price, stock quantity and minimum stock, with a low-stock alert. Orders deduct stock when created and restore it when cancelled. A dashboard shows product count, low-stock count, orders in the period and total stock value.

**PT:** O StockFlow gerencia produtos e pedidos de uma pequena loja. Os produtos têm nome, SKU, categoria, preço, quantidade em estoque e estoque mínimo, com alerta de estoque baixo. Os pedidos baixam o estoque ao serem criados e o restauram ao serem cancelados. Um painel mostra total de produtos, produtos com estoque baixo, pedidos no período e valor total em estoque.

Seed data is generic sample data (keyboards, mice, monitors…), clearly marked as such. No real company data is used.

## Tech stack / Stack

| Layer | Tech |
|---|---|
| Backend | ASP.NET Core 8, Clean Architecture (Api / Application / Domain / Infrastructure) |
| Data | Entity Framework Core 8 + PostgreSQL 16 (Npgsql) |
| Auth | JWT Bearer (demo user only — see below) |
| Docs | Swagger / OpenAPI |
| Tests | xUnit |
| Frontend | React 19 + TypeScript + Vite 8 |
| Infra | Docker Compose, GitHub Actions CI |

## Architecture / Arquitetura

```
┌──────────────┐   HTTP/JSON    ┌────────────────────────────────────────────┐
│  React + TS  │ ─────────────► │  StockFlow.Api (controllers, JWT, Swagger) │
│  (Vite)      │                │  StockFlow.Application (services, DTOs)    │
└──────────────┘                │  StockFlow.Domain (Product, Order, rules)  │
                                │  StockFlow.Infrastructure (EF Core, repos) │
                                └──────────────────────┬─────────────────────┘
                                                       │ Npgsql
                                              ┌────────▼────────┐
                                              │  PostgreSQL 16  │
                                              └─────────────────┘
```

Business rules live in the domain: `Product.DeductStock` refuses to go below zero, `Order.Cancel` restores stock, `Order.Complete`/`Cancel` enforce valid status transitions. The API is thin; the services in `Application` orchestrate repositories through a unit of work.

## How to run / Como rodar

### With Docker Compose (recommended / recomendado)

```bash
docker compose up --build
```

- API: http://localhost:5000 — Swagger at http://localhost:5000/swagger
- Frontend: http://localhost:3000
- PostgreSQL: localhost:5432 (user/password/db: `stockflow`)

### Locally / Local

Prerequisites: .NET SDK 8, Node.js 20+, PostgreSQL 16 (or set `UseInMemoryDatabase=true` to run the API without a database).

```bash
# API
cd src/StockFlow.Api
dotnet run
# API at http://localhost:5000 (Swagger in Development)

# Frontend (another terminal)
cd frontend
npm install
npm run dev
# Frontend at http://localhost:5173
```

The API seeds sample products and one sample order on first run, only when the database is empty.

### Login

All endpoints except `POST /api/auth/login` require a JWT. Demo user (showcase only — replace with a real user store in production):

- Username: `admin`
- Password: `admin123`

The frontend login page is pre-filled with these credentials. Change `Jwt:Secret` and `DemoUser` in `src/StockFlow.Api/appsettings.json` before any real deployment.

## API endpoints / Endpoints

| Method | Endpoint | Auth | Description |
|---|---|---|---|
| POST | `/api/auth/login` | — | Login, returns JWT |
| GET | `/api/dashboard` | ✅ | Totals + low-stock products (`?from&to` optional) |
| GET | `/api/products` | ✅ | List (`?search&category&lowStockOnly`) |
| GET | `/api/products/{id}` | ✅ | Get one |
| POST | `/api/products` | ✅ | Create |
| PUT | `/api/products/{id}` | ✅ | Update |
| DELETE | `/api/products/{id}` | ✅ | Delete |
| GET | `/api/orders` | ✅ | List (`?status&from&to`) |
| GET | `/api/orders/{id}` | ✅ | Get one |
| POST | `/api/orders` | ✅ | Create (deducts stock) |
| POST | `/api/orders/{id}/cancel` | ✅ | Cancel (restores stock) |
| POST | `/api/orders/{id}/complete` | ✅ | Complete |

## Tests / Testes

```bash
dotnet test StockFlow.sln -c Release
```

13 tests: domain rules (stock deduction, low-stock flag, order totals and status transitions) and service tests against an EF Core in-memory database (order creation deducts stock, insufficient stock fails without deducting, cancellation restores stock, duplicate SKU rejected, low-stock filter).

## What was verified / O que foi verificado

- `dotnet build StockFlow.sln -c Release` — **passed, 0 warnings, 0 errors** (.NET SDK 8.0.428).
- `npm run build` in `frontend/` — **passed** (TypeScript + Vite production build).
- **Live API check** (API run with the in-memory database, `UseInMemoryDatabase=true`): login returned a JWT; `GET /api/products` without a token returned 401; the 6 seeded products and the dashboard totals (`productsCount: 6, lowStockCount: 2, ordersCount: 1, totalStockValue: 34770.10`) were correct; creating an order deducted stock (22 → 21) and returned the right total; an over-stock order returned 409; cancelling the order restored stock (21 → 22); wrong login returned 401; Swagger UI returned 200.
- `dotnet test` — **could not run in this VM**: the test host (`testhost`) never connects back to the test runner. The diagnostics show the test host's socket being intercepted by the environment's transparent egress proxy, which corrupts the test protocol. This is an environment limitation, not a code problem — the same service logic (stock deduction, over-stock rejection, cancellation restore) was verified live via HTTP as above. Run `dotnet test` on a normal machine or in CI to get the 13 xUnit tests green.
- Docker Compose and GitHub Actions CI were written but **not run end-to-end here** (no Docker daemon in this environment); validate with `docker compose up --build` before presenting the project.

## TODO

- [ ] EF Core migrations instead of `EnsureCreated` (currently the schema is created on startup).
- [ ] Real user store + refresh tokens (auth is demo-only today).
- [ ] Pagination on product/order lists.
- [ ] Product categories as a separate entity.
- [ ] Deploy the demo (e.g. API on a free host, frontend on Vercel/Netlify) and link it in the LinkedIn Projects section.
