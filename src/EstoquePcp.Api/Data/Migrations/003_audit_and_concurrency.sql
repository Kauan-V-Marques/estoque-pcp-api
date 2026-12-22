-- Concorrência otimista: version sobe a cada alteração da linha e vira o ETag do produto
ALTER TABLE products
    ADD COLUMN version    INT         NOT NULL DEFAULT 1,
    ADD COLUMN updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6);

UPDATE products SET updated_at = created_at;

-- Auditoria das ordens: quando foi cancelada e quando mudou pela última vez
ALTER TABLE production_orders
    ADD COLUMN cancelled_at DATETIME(6) NULL AFTER completed_at,
    ADD COLUMN updated_at   DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6);

UPDATE production_orders SET updated_at = COALESCE(completed_at, started_at, created_at);

-- Listagens paginadas: produtos por tipo e nome, ordens atrasadas por data de entrega
CREATE INDEX idx_products_type_name ON products (type, name);
CREATE INDEX idx_orders_due_date ON production_orders (due_date);
