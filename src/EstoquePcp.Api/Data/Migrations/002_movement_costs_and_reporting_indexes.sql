-- Custo unitário registrado em cada movimento: os relatórios (curva ABC, giro) passam a usar
-- o custo da época do movimento, e não o custo atual do produto.
ALTER TABLE stock_movements
    ADD COLUMN unit_cost DECIMAL(12, 4) NOT NULL DEFAULT 0 AFTER quantity;

-- Movimentos antigos recebem o custo atual do produto (melhor estimativa disponível)
UPDATE stock_movements m
  JOIN products p ON p.id = m.product_id
   SET m.unit_cost = p.unit_cost;

ALTER TABLE stock_movements
    ADD CONSTRAINT ck_movements_unit_cost CHECK (unit_cost >= 0);

-- Relatórios por período varrem os movimentos por data e tipo
CREATE INDEX idx_movements_type_date ON stock_movements (type, created_at);

-- Necessidade de materiais: ordens abertas agrupadas por produto
CREATE INDEX idx_orders_status_product ON production_orders (status, product_id);
