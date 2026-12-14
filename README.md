# Estoque PCP API

![CI](https://github.com/Kauan-V-Marques/estoque-pcp-api/actions/workflows/ci.yml/badge.svg)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white)
![MariaDB](https://img.shields.io/badge/MariaDB-11.8-003545?logo=mariadb&logoColor=white)

API REST para controle de estoque e **planejamento e controle da produção (PCP)** de uma pequena fábrica. Ela cadastra matérias-primas e produtos acabados, registra entradas e saídas, monta a lista de materiais de cada produto e executa ordens de produção que **consomem a matéria-prima e dão entrada no produto pronto em uma única transação**.

## Funcionalidades

- **Produtos:** matérias-primas e produtos acabados, com SKU único, unidade, custo e estoque mínimo
- **Movimentações:** entradas e saídas com motivo e histórico completo. O saldo nunca fica negativo, e a linha do produto é travada (`SELECT ... FOR UPDATE`) para evitar duas saídas simultâneas
- **Lista de materiais (BOM):** quanto de cada matéria-prima vai em uma unidade do produto acabado
- **Ordens de produção:** `planned` → `in_progress` → `completed` (ou `cancelled`)
  - mostra a necessidade de cada material e se há saldo suficiente
  - ao concluir: baixa as matérias-primas, dá entrada no produto, calcula o custo de material e atualiza o custo unitário
  - se faltar qualquer material, **nada é alterado** e a API responde quais itens faltam e quanto
- **Relatórios:** produtos abaixo do mínimo com sugestão de compra, e valor do estoque por tipo
- **Erros padronizados** em [Problem Details](https://www.rfc-editor.org/rfc/rfc9457) (400, 404, 409, 422)
- **Documentação interativa** com OpenAPI + [Scalar](https://scalar.com) em `/scalar`

## Tecnologias

| | |
|---|---|
| Linguagem | C# 14 / .NET 10 (Minimal APIs) |
| Banco | MariaDB 11.8 |
| Acesso a dados | Dapper + MySqlConnector, com SQL escrito à mão |
| Migrations | Scripts SQL versionados, aplicados na inicialização |
| Testes | xUnit + `WebApplicationFactory`, com banco MariaDB real |
| Infra | Docker, Docker Compose e GitHub Actions |

> Por que Dapper e não Entity Framework? Aqui eu quis controle total do SQL: transações explícitas, travas de linha (`FOR UPDATE`) e consultas de relatório escritas à mão.

## Estrutura

```text
src/EstoquePcp.Api
├── Data/            conexão, migrator e scripts SQL (Migrations/)
├── Domain/          enums, exceções e regras da ordem de produção
├── Features/
│   ├── Products/          cadastro, histórico e lista de materiais
│   ├── Stock/             movimentações e relatórios
│   └── ProductionOrders/  ciclo de vida das ordens de produção
├── Infrastructure/  tradução de exceções para Problem Details
└── Program.cs
tests/EstoquePcp.Tests
├── ProductionOrderRulesTests.cs   testes de unidade das regras
└── *ApiTests.cs                   testes de integração (API + MariaDB)
```

## Modelo de dados

```mermaid
erDiagram
    products ||--o{ bom_items : "produto acabado"
    products ||--o{ bom_items : "componente"
    products ||--o{ production_orders : "fabricado em"
    products ||--o{ stock_movements : "movimenta"
    production_orders |o--o{ stock_movements : "gera"

    products {
        int id PK
        varchar sku UK
        enum type "raw_material | finished_good"
        decimal unit_cost
        decimal quantity "CHECK >= 0"
        decimal min_quantity
    }
    bom_items {
        int product_id PK, FK
        int component_id PK, FK
        decimal quantity "por unidade"
    }
    production_orders {
        int id PK
        int product_id FK
        decimal quantity
        enum status
        decimal material_cost
    }
    stock_movements {
        bigint id PK
        int product_id FK
        enum type "in | out"
        decimal quantity
        int production_order_id FK "opcional"
    }
```

## Ciclo da ordem de produção

```mermaid
stateDiagram-v2
    [*] --> planned: POST /api/production-orders
    planned --> in_progress: /start
    in_progress --> completed: /complete (material suficiente)
    in_progress --> in_progress: /complete com falta de material (422, nada muda)
    planned --> cancelled: /cancel
    in_progress --> cancelled: /cancel
    completed --> [*]
    cancelled --> [*]
```

Ao concluir, tudo acontece em **uma transação**: a ordem e as matérias-primas são travadas (`FOR UPDATE`), as saídas e a entrada do produto acabado são gravadas em `stock_movements` e o custo de material é calculado. Se faltar qualquer item, a transação é desfeita.

## Endpoints

| Método | Rota | Descrição |
|---|---|---|
| GET | `/api/products?type=&search=` | Lista produtos |
| POST | `/api/products` | Cadastra produto |
| GET / PUT | `/api/products/{id}` | Consulta / atualiza |
| GET | `/api/products/{id}/movements` | Histórico de movimentações |
| GET / PUT | `/api/products/{id}/bom` | Lista de materiais |
| POST | `/api/stock/movements` | Entrada ou saída de estoque |
| GET | `/api/stock/low` | Produtos abaixo do mínimo |
| GET | `/api/stock/valuation` | Valor do estoque |
| GET / POST | `/api/production-orders` | Lista / cria ordens de produção |
| GET | `/api/production-orders/{id}` | Ordem com necessidade de materiais |
| POST | `/api/production-orders/{id}/start` | Inicia |
| POST | `/api/production-orders/{id}/complete` | Conclui (consome materiais) |
| POST | `/api/production-orders/{id}/cancel` | Cancela |

### Exemplo: fabricar 50 suportes

```bash
# matérias-primas e produto acabado
curl -X POST localhost:8080/api/products -H "Content-Type: application/json" \
  -d '{"sku":"CHAPA-2MM","name":"Chapa de aco 2mm","type":"raw_material","unit":"kg","unitCost":12.5,"minQuantity":100}'
curl -X POST localhost:8080/api/products -H "Content-Type: application/json" \
  -d '{"sku":"PARAF-M6","name":"Parafuso M6","type":"raw_material","unit":"un","unitCost":0.35,"minQuantity":500}'
curl -X POST localhost:8080/api/products -H "Content-Type: application/json" \
  -d '{"sku":"SUP-01","name":"Suporte de parede","type":"finished_good","unit":"un","unitCost":0,"minQuantity":20}'

# compra de material
curl -X POST localhost:8080/api/stock/movements -H "Content-Type: application/json" \
  -d '{"productId":1,"type":"in","quantity":300,"reason":"NF 1234"}'
curl -X POST localhost:8080/api/stock/movements -H "Content-Type: application/json" \
  -d '{"productId":2,"type":"in","quantity":1000,"reason":"NF 1235"}'

# 1 suporte = 1,2 kg de chapa + 4 parafusos
curl -X PUT localhost:8080/api/products/3/bom -H "Content-Type: application/json" \
  -d '[{"componentId":1,"quantity":1.2},{"componentId":2,"quantity":4}]'

# ordem de produção
curl -X POST localhost:8080/api/production-orders -H "Content-Type: application/json" \
  -d '{"productId":3,"quantity":50}'
curl -X POST localhost:8080/api/production-orders/1/start
curl -X POST localhost:8080/api/production-orders/1/complete
```

Se faltar material, a conclusão é recusada com o detalhe do que falta:

```json
{
  "status": 422,
  "title": "Business rule violated",
  "detail": "Not enough raw material to complete the order.",
  "details": {
    "shortages": [
      { "componentId": 2, "sku": "PARAF-M6", "name": "Parafuso M6", "required": 200, "available": 120, "shortage": 80 }
    ]
  }
}
```

## Como rodar

**Tudo com Docker** (API + MariaDB):

```bash
docker compose up --build
```

Depois abra http://localhost:8080/scalar.

**Rodando a API no .NET** (com um MariaDB em `localhost:3306`, usuário `root` e senha `estoque`):

```bash
docker compose up -d db
dotnet run --project src/EstoquePcp.Api
```

As tabelas são criadas automaticamente na primeira execução.

## Testes

```bash
docker compose up -d db
dotnet test
```

Os 31 testes incluem:

- **testes de unidade** das regras da ordem de produção
- **testes de integração** que sobem a API inteira e usam um banco MariaDB real, criado só para os testes e apagado no final

Eles cobrem validações, SKU duplicado, saldo insuficiente, fluxo completo de produção e falta de material sem efeito colateral. No GitHub Actions, os testes rodam contra um MariaDB 11.8, e a imagem Docker é construída a cada push.

Para usar outro servidor nos testes, defina `TEST_MARIADB` (ex.: `Server=127.0.0.1;Port=3307;User ID=root;Password=senha`).

---

<details>
<summary>English</summary>

### Inventory & Production Planning API

A REST API for inventory and production planning and control (PPC) in a small factory, built with **.NET 10 Minimal APIs, Dapper and MariaDB**.

- Raw materials and finished goods, stock entries/exits with full history (row locking prevents concurrent overdrafts)
- Bills of materials and production orders (`planned` → `in_progress` → `completed`/`cancelled`)
- Completing an order consumes raw materials, adds finished goods and computes material cost **in a single transaction**; any shortage aborts everything and returns what is missing
- Low-stock and inventory valuation reports, RFC 9457 Problem Details errors, OpenAPI + Scalar docs
- 31 unit and integration tests against a real MariaDB; CI on GitHub Actions; Docker Compose for local runs

Run: `docker compose up --build` and open http://localhost:8080/scalar.

</details>
