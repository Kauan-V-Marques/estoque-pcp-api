# Inventory & Production Planning API (Estoque PCP)

![CI](https://github.com/Kauan-V-Marques/estoque-pcp-api/actions/workflows/ci.yml/badge.svg)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white)
![MariaDB](https://img.shields.io/badge/MariaDB-11.8-003545?logo=mariadb&logoColor=white)

REST API for inventory control and **production planning and control (PPC, "PCP" in Portuguese)** in a small factory. It registers raw materials and finished goods, records stock entries and exits, keeps the bill of materials of each product and runs production orders that **consume raw materials and add the finished product in a single database transaction**.

## Contents

- [Features](#features)
- [Architecture](#architecture)
- [Data model](#data-model)
- [Production order lifecycle](#production-order-lifecycle)
- [Endpoints](#endpoints)
- [Example: manufacturing 50 wall brackets](#example-manufacturing-50-wall-brackets)
- [How to run](#how-to-run)
- [Tests and CI](#tests-and-ci)
- [Project structure](#project-structure)

## Features

- **Products:** raw materials and finished goods, with unique SKU, unit of measure, unit cost and minimum quantity
- **Stock movements:** entries and exits with a reason and full history. The balance never goes negative, and the product row is locked (`SELECT ... FOR UPDATE`) so two simultaneous exits can't overdraw it
  - every movement stores the **unit cost at the time it happened**, so reports value history correctly even after prices change
  - purchase entries can carry the price paid (`unitCost`), which updates the product's **weighted average cost**
- **Stock ledger:** all movements with filters (product, type, production order, period) and pagination, plus a **CSV export** ready for Excel, Power BI or pandas
- **Bill of materials (BOM):** how much of each raw material goes into one unit of a finished good
- **Production orders:** `planned` → `in_progress` → `completed` (or `cancelled`), with an optional due date
  - each order shows the requirement of every material and whether there is enough stock
  - on completion: raw materials are consumed, the finished good is added to stock, the material cost is computed and the product's unit cost becomes the weighted average of the existing stock and the new batch
  - if any material is short, **nothing changes** and the API answers with what is missing and how much
- **Reports:**
  - **low stock:** products at or below their reorder point, with a suggestion to restock up to twice the minimum (products without a minimum have no reorder point and are not listed)
  - **material requirements (simplified MRP):** what all planned and in-progress orders will consume versus stock on hand, with the net purchase need and its estimated cost
  - **ABC curve:** products ranked by consumption value in a period (A = first 80% of the value, B = up to 95%, C = the rest)
  - **turnover:** entries, exits, average daily consumption and **days of cover** per product in a period
  - **valuation:** stock value by product type
- **Listings** of products and production orders with filters, whitelisted sorting and pagination (production order pages load all bills of materials in one query)
- **Optimistic concurrency:** each product has a `version` exposed as an `ETag`; updates with a stale `If-Match` get `412 Precondition Failed` instead of silently overwriting someone else's change, and `If-None-Match` returns `304`
- **Audit fields:** `createdAt`/`updatedAt` on products and orders, `cancelledAt` on orders, and an `overdue` flag for open orders past their due date
- **Standard errors** as [Problem Details](https://www.rfc-editor.org/rfc/rfc9457) (400, 404, 409, 412, 422) with `instance`, `traceId` and `correlationId`
- **Observability:**
  - `X-Correlation-Id` is accepted (or generated), returned on every response and attached to every log line
  - structured JSON logs outside development, with one log per request (method, path, status, duration)
  - business metrics (`estoque.stock.movements`, `estoque.production_orders.completed`/`blocked`, material cost histogram) and ASP.NET Core metrics/traces through **OpenTelemetry**, exported over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set
  - `/health/live` (process up) and `/health/ready` (database reachable, server version, applied schema version and latency)
- **Sample data:** with `Seed:SampleData=true` (on in Docker Compose and the `http` launch profile) an empty database is filled with a fictitious metalworking shop: purchases, bills of materials, a completed, an in-progress and a short-of-material order and a sale, so every report has something to show
- **Interactive docs** with OpenAPI + [Scalar](https://scalar.com) at `/scalar`

## Architecture

Vertical slices by feature on top of Minimal APIs. Data access is hand-written SQL with Dapper, so transactions and row locks are explicit.

```mermaid
flowchart LR
    client([HTTP client]) --> EP[Minimal API endpoints<br/>Products / Stock / ProductionOrders]
    EP --> PR[ProductRepository]
    EP --> SS[StockService]
    EP --> POS[ProductionOrderService]
    EP --> SRS[StockReportService<br/>ledger, MRP, ABC, turnover]
    SRS --> AN[InventoryAnalytics<br/>pure report math]
    SRS --> DB
    POS --> RULES[ProductionOrderRules<br/>pure domain logic]
    POS --> SS
    PR --> DB[(MariaDB 11.8)]
    SS --> DB
    POS --> DB
    MIG[DatabaseMigrator<br/>versioned SQL scripts] --> DB
    EH[ApiExceptionHandler<br/>Problem Details] -.-> client
```

| Layer | Technology |
|---|---|
| Language | C# 14 / .NET 10 (Minimal APIs) |
| Database | MariaDB 11.8 |
| Data access | Dapper + MySqlConnector, hand-written SQL |
| Migrations | Versioned SQL scripts embedded in the assembly, applied on startup (tracked in `schema_migrations`) |
| API docs | OpenAPI + Scalar |
| Tests | xUnit + `WebApplicationFactory`, against a real MariaDB |
| Observability | Structured JSON logs, correlation ids, ASP.NET Core health checks, OpenTelemetry metrics and traces (OTLP) |
| Infra | Docker multi-stage build (non-root), Docker Compose, GitHub Actions, Dependabot |

> Why Dapper instead of Entity Framework? I wanted full control of the SQL here: explicit transactions, row locks (`FOR UPDATE`) and hand-written report queries.

### Completing a production order

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant S as ProductionOrderService
    participant DB as MariaDB

    C->>S: POST /api/production-orders/{id}/complete
    S->>DB: BEGIN
    S->>DB: SELECT order ... FOR UPDATE
    S->>S: status must be in_progress (else 422)
    S->>DB: SELECT BOM components ... FOR UPDATE
    S->>S: requirements = quantity x BOM
    alt any shortage
        S->>DB: ROLLBACK
        S-->>C: 422 + list of shortages
    else enough material
        S->>DB: UPDATE stock and INSERT "out" movements for each component
        S->>DB: UPDATE stock and INSERT "in" movement for the finished good
        S->>DB: UPDATE order (completed, material_cost) and product unit_cost
        S->>DB: COMMIT
        S-->>C: 200 + completed order
    end
```

## Data model

```mermaid
erDiagram
    products ||--o{ bom_items : "finished good"
    products ||--o{ bom_items : "component"
    products ||--o{ production_orders : "manufactured in"
    products ||--o{ stock_movements : "moves"
    production_orders |o--o{ stock_movements : "generates"

    products {
        int id PK
        varchar sku UK
        varchar name
        enum type "raw_material | finished_good"
        varchar unit
        decimal unit_cost "CHECK >= 0"
        decimal quantity "CHECK >= 0"
        decimal min_quantity "CHECK >= 0"
        int version "optimistic concurrency (ETag)"
        datetime created_at
        datetime updated_at
    }
    bom_items {
        int product_id PK, FK
        int component_id PK, FK
        decimal quantity "per unit, CHECK > 0"
    }
    production_orders {
        int id PK
        int product_id FK
        decimal quantity "CHECK > 0"
        enum status "planned | in_progress | completed | cancelled"
        date due_date "optional"
        decimal material_cost
        datetime created_at
        datetime started_at
        datetime completed_at
        datetime cancelled_at
        datetime updated_at
    }
    stock_movements {
        bigint id PK
        int product_id FK
        enum type "in | out"
        decimal quantity "CHECK > 0"
        decimal unit_cost "cost at the time of the movement"
        varchar reason
        int production_order_id FK "optional"
        datetime created_at
    }
```

Quantities use `DECIMAL(14,3)` (kilograms, meters and units alike) and costs `DECIMAL(12,4)`, so there is no floating-point drift in stock balances.

## Production order lifecycle

```mermaid
stateDiagram-v2
    [*] --> planned: POST /api/production-orders
    planned --> in_progress: /start
    in_progress --> completed: /complete (enough material)
    in_progress --> in_progress: /complete with a shortage (422, nothing changes)
    planned --> cancelled: /cancel
    in_progress --> cancelled: /cancel
    completed --> [*]
    cancelled --> [*]
```

Orders can only be created for finished goods that already have a bill of materials.

## Endpoints

| Method | Route | Description |
|---|---|---|
| GET | `/api/products?type=&search=&belowMinimum=&page=&pageSize=&sort=` | List products (sort: `name`, `sku`, `quantity`, `unitCost`, `updatedAt`; `-` prefix for descending) |
| POST | `/api/products` | Create a product |
| GET / PUT | `/api/products/{id}` | Get / update a product (`ETag`, `If-None-Match`, `If-Match`) |
| GET | `/api/products/{id}/movements?limit=` | Movement history |
| GET / PUT | `/api/products/{id}/bom` | Bill of materials |
| POST | `/api/stock/movements` | Stock entry or exit |
| GET | `/api/stock/movements?productId=&type=&productionOrderId=&from=&to=&page=&pageSize=` | Stock ledger (paginated, newest first) |
| GET | `/api/stock/movements.csv?productId=&type=&productionOrderId=&from=&to=` | Stock ledger as CSV |
| GET | `/api/stock/low` | Products at or below the reorder point |
| GET | `/api/stock/requirements?shortagesOnly=` | Material requirements of open orders |
| GET | `/api/stock/abc?from=&to=&type=` | ABC curve by consumption value (default: last 30 days) |
| GET | `/api/stock/turnover?from=&to=&type=` | Turnover and days of cover (default: last 30 days) |
| GET | `/api/stock/valuation` | Stock valuation by type |
| GET / POST | `/api/production-orders?status=&productId=&overdue=&page=&pageSize=&sort=` | List / create production orders (sort: `createdAt`, `dueDate`, `quantity`, `updatedAt`) |
| GET | `/api/production-orders/{id}` | Order with material requirements |
| POST | `/api/production-orders/{id}/start` | Start |
| POST | `/api/production-orders/{id}/complete` | Complete (consumes materials) |
| POST | `/api/production-orders/{id}/cancel` | Cancel |
| GET | `/health/live` | Liveness (the process answers) |
| GET | `/health/ready`, `/health` | Readiness with database details |

Enums travel as snake_case text in JSON and in query strings (`raw_material`, `in_progress`); an unknown value returns 400 with the allowed values.

### Optimistic concurrency

```bash
curl -i localhost:8080/api/products/1          # ETag: "4"
curl -i -X PUT localhost:8080/api/products/1 -H 'If-Match: "4"' -H "Content-Type: application/json" \
  -d '{"name":"Steel sheet 2mm","unit":"kg","unitCost":12.9,"minQuantity":120}'
# someone else saved first? -> 412 with "currentVersion": 5; reload and try again
```

Paginated listings return an envelope with the totals:

```json
{ "items": [ ... ], "page": 1, "pageSize": 50, "totalItems": 137, "totalPages": 3 }
```

Report periods are inclusive dates (`from=2026-12-01&to=2026-12-31`). Without dates the reports use the last 30 days; a period can have at most 366 days.

### Reports example

```bash
# what must be bought to run every open order
curl "localhost:8080/api/stock/requirements?shortagesOnly=true"

# ABC curve of raw materials in December and the ledger of one product as CSV
curl "localhost:8080/api/stock/abc?type=raw_material&from=2026-12-01&to=2026-12-31"
curl -o movements.csv "localhost:8080/api/stock/movements.csv?productId=1&from=2026-12-01"
```

```json
{
  "from": "2026-12-01",
  "to": "2026-12-31",
  "totalConsumptionValue": 820.0,
  "items": [
    { "productId": 1, "sku": "CHAPA-2MM", "consumedQuantity": 60, "consumptionValue": 750.0, "sharePercent": 91.46, "cumulativePercent": 91.46, "class": "A" },
    { "productId": 2, "sku": "PARAF-M6", "consumedQuantity": 200, "consumptionValue": 70.0, "sharePercent": 8.54, "cumulativePercent": 100.0, "class": "B" }
  ]
}
```

## Example: manufacturing 50 wall brackets

```bash
# raw materials and the finished good
curl -X POST localhost:8080/api/products -H "Content-Type: application/json" \
  -d '{"sku":"CHAPA-2MM","name":"Steel sheet 2mm","type":"raw_material","unit":"kg","unitCost":12.5,"minQuantity":100}'
curl -X POST localhost:8080/api/products -H "Content-Type: application/json" \
  -d '{"sku":"PARAF-M6","name":"M6 screw","type":"raw_material","unit":"un","unitCost":0.35,"minQuantity":500}'
curl -X POST localhost:8080/api/products -H "Content-Type: application/json" \
  -d '{"sku":"SUP-01","name":"Wall bracket","type":"finished_good","unit":"un","unitCost":0,"minQuantity":20}'

# material purchase
curl -X POST localhost:8080/api/stock/movements -H "Content-Type: application/json" \
  -d '{"productId":1,"type":"in","quantity":300,"reason":"Invoice 1234"}'
curl -X POST localhost:8080/api/stock/movements -H "Content-Type: application/json" \
  -d '{"productId":2,"type":"in","quantity":1000,"reason":"Invoice 1235"}'

# 1 bracket = 1.2 kg of steel sheet + 4 screws
curl -X PUT localhost:8080/api/products/3/bom -H "Content-Type: application/json" \
  -d '[{"componentId":1,"quantity":1.2},{"componentId":2,"quantity":4}]'

# production order
curl -X POST localhost:8080/api/production-orders -H "Content-Type: application/json" \
  -d '{"productId":3,"quantity":50,"dueDate":"2026-12-30"}'
curl -X POST localhost:8080/api/production-orders/1/start
curl -X POST localhost:8080/api/production-orders/1/complete
```

After completion, 60 kg of sheet and 200 screws leave stock, 50 brackets enter it, and the order records a material cost of 820.00 (unit cost 16.40).

If any material is short, completion is refused with the details:

```json
{
  "status": 422,
  "title": "Business rule violated",
  "detail": "Not enough raw material to complete the order.",
  "details": {
    "shortages": [
      { "componentId": 2, "sku": "PARAF-M6", "name": "M6 screw", "required": 200, "available": 120, "shortage": 80 }
    ]
  }
}
```

## How to run

**Everything with Docker** (API + MariaDB):

```bash
docker compose up --build
```

Then open http://localhost:8080/scalar.

**Running the API with the .NET SDK** (with a MariaDB on `localhost:3306`, user `root`, password `estoque`):

```bash
docker compose up -d db
dotnet run --project src/EstoquePcp.Api
```

The database and tables are created automatically on the first run. The connection string is `ConnectionStrings:Estoque` in `appsettings.json` and can be overridden with the `ConnectionStrings__Estoque` environment variable.

## Tests and CI

```bash
docker compose up -d db
dotnet test
```

113 test cases:

- **Unit tests** for the production order rules (lifecycle transitions, material requirements and cost) and for the report math (ABC classification, days of cover, reorder suggestion, report periods, pagination, CSV escaping)
- **Integration tests** that boot the whole API with `WebApplicationFactory` and use a real MariaDB database, created just for the test run and dropped at the end

They cover validation, duplicated SKU, insufficient stock, the full production flow and shortages with no side effects, purchase costing, the paginated ledger and its CSV export, and every report (low stock, material requirements, ABC, turnover). Contract tests cover ETag/If-Match concurrency, sorting and paging errors, overdue orders, correlation ids in responses and Problem Details, malformed JSON, health checks and business metrics (read with a `MeterListener`), and a second API instance with its own database checks the sample data end to end. To run them against another server, set `TEST_MARIADB` (e.g. `Server=127.0.0.1;Port=3307;User ID=root;Password=secret`).

On GitHub Actions the build runs with warnings as errors, the tests run against a MariaDB 11.8 service container and publish a TRX report as an artifact, and the Docker image is built on every push. Dependabot keeps NuGet packages, GitHub Actions and Docker base images up to date.

## Project structure

```text
src/EstoquePcp.Api
├── Data/            connection factory, migrator, SQL scripts (Migrations/) and sample data seeder
├── Domain/          enums, exceptions, validator, paging, production order rules and report math
├── Features/
│   ├── Products/          products, movement history and bill of materials
│   ├── Stock/             stock movements, ledger and analytical reports
│   └── ProductionOrders/  production order lifecycle
├── Infrastructure/  Problem Details, correlation id middleware, ETags, health checks, metrics, CSV writer
└── Program.cs
tests/EstoquePcp.Tests
├── ProductionOrderRulesTests.cs   unit tests for the rules
├── InventoryAnalyticsTests.cs     unit tests for the report math
├── InfrastructureTests.cs         unit tests for sorting, ETags and correlation ids
├── ApiContractTests.cs            HTTP contract: concurrency, paging, errors, health, metrics
├── SampleDataTests.cs             seeded instance with its own database
└── *ApiTests.cs                   integration tests (API + MariaDB)
```

## License

[MIT](LICENSE)
