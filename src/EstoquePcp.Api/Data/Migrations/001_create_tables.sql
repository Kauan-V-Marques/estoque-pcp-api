CREATE TABLE products (
    id           INT AUTO_INCREMENT PRIMARY KEY,
    sku          VARCHAR(30)    NOT NULL,
    name         VARCHAR(120)   NOT NULL,
    type         ENUM ('raw_material', 'finished_good') NOT NULL,
    unit         VARCHAR(10)    NOT NULL,
    unit_cost    DECIMAL(12, 4) NOT NULL DEFAULT 0,
    quantity     DECIMAL(14, 3) NOT NULL DEFAULT 0,
    min_quantity DECIMAL(14, 3) NOT NULL DEFAULT 0,
    created_at   DATETIME(6)    NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    CONSTRAINT uq_products_sku UNIQUE (sku),
    CONSTRAINT ck_products_quantity CHECK (quantity >= 0),
    CONSTRAINT ck_products_min_quantity CHECK (min_quantity >= 0),
    CONSTRAINT ck_products_unit_cost CHECK (unit_cost >= 0)
) ENGINE = InnoDB;

-- Lista de materiais: quanto de cada matéria-prima vai em 1 unidade do produto acabado
CREATE TABLE bom_items (
    product_id   INT            NOT NULL,
    component_id INT            NOT NULL,
    quantity     DECIMAL(14, 3) NOT NULL,
    PRIMARY KEY (product_id, component_id),
    CONSTRAINT fk_bom_product FOREIGN KEY (product_id) REFERENCES products (id),
    CONSTRAINT fk_bom_component FOREIGN KEY (component_id) REFERENCES products (id),
    CONSTRAINT ck_bom_quantity CHECK (quantity > 0)
) ENGINE = InnoDB;

CREATE TABLE production_orders (
    id            INT AUTO_INCREMENT PRIMARY KEY,
    product_id    INT            NOT NULL,
    quantity      DECIMAL(14, 3) NOT NULL,
    status        ENUM ('planned', 'in_progress', 'completed', 'cancelled') NOT NULL DEFAULT 'planned',
    due_date      DATE           NULL,
    material_cost DECIMAL(14, 2) NULL,
    created_at    DATETIME(6)    NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    started_at    DATETIME(6)    NULL,
    completed_at  DATETIME(6)    NULL,
    CONSTRAINT fk_orders_product FOREIGN KEY (product_id) REFERENCES products (id),
    CONSTRAINT ck_orders_quantity CHECK (quantity > 0),
    INDEX idx_orders_status (status)
) ENGINE = InnoDB;

CREATE TABLE stock_movements (
    id                  BIGINT AUTO_INCREMENT PRIMARY KEY,
    product_id          INT            NOT NULL,
    type                ENUM ('in', 'out') NOT NULL,
    quantity            DECIMAL(14, 3) NOT NULL,
    reason              VARCHAR(200)   NOT NULL,
    production_order_id INT            NULL,
    created_at          DATETIME(6)    NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    CONSTRAINT fk_movements_product FOREIGN KEY (product_id) REFERENCES products (id),
    CONSTRAINT fk_movements_order FOREIGN KEY (production_order_id) REFERENCES production_orders (id),
    CONSTRAINT ck_movements_quantity CHECK (quantity > 0),
    INDEX idx_movements_product_date (product_id, created_at)
) ENGINE = InnoDB;
