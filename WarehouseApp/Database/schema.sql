-- Multi-Branch Warehouse Inventory System - Database Schema
-- Run as user WAREHOUSE on FREEPDB1

CREATE SEQUENCE seq_branches START WITH 1 INCREMENT BY 1;
CREATE SEQUENCE seq_suppliers START WITH 1 INCREMENT BY 1;
CREATE SEQUENCE seq_products START WITH 1 INCREMENT BY 1;
CREATE SEQUENCE seq_transfer_requests START WITH 1 INCREMENT BY 1;
CREATE SEQUENCE seq_shipments START WITH 1 INCREMENT BY 1;
CREATE SEQUENCE seq_handheld_cache START WITH 1 INCREMENT BY 1;

CREATE TABLE branches (
    branch_id    NUMBER PRIMARY KEY,
    branch_name  VARCHAR2(100) NOT NULL,
    city         VARCHAR2(50),
    address      VARCHAR2(200)
);

CREATE TABLE suppliers (
    supplier_id    NUMBER PRIMARY KEY,
    supplier_name  VARCHAR2(100) NOT NULL,
    phone          VARCHAR2(20),
    email          VARCHAR2(100)
);

CREATE TABLE products (
    product_id       NUMBER PRIMARY KEY,
    product_name     VARCHAR2(100) NOT NULL,
    category         VARCHAR2(50),
    unit_price       NUMBER(10,2),
    min_stock_level  NUMBER DEFAULT 10,
    supplier_id      NUMBER REFERENCES suppliers(supplier_id)
);

CREATE TABLE stock (
    branch_id   NUMBER REFERENCES branches(branch_id),
    product_id  NUMBER REFERENCES products(product_id),
    quantity    NUMBER DEFAULT 0 NOT NULL CHECK (quantity >= 0),
    PRIMARY KEY (branch_id, product_id)
);

CREATE TABLE transfer_requests (
    request_id        NUMBER PRIMARY KEY,
    source_branch_id  NUMBER NOT NULL REFERENCES branches(branch_id),
    dest_branch_id    NUMBER NOT NULL REFERENCES branches(branch_id),
    product_id        NUMBER NOT NULL REFERENCES products(product_id),
    quantity          NUMBER NOT NULL CHECK (quantity > 0),
    status            VARCHAR2(20) DEFAULT 'Pending' CHECK (status IN ('Pending','Completed','Rejected')),
    request_date      DATE DEFAULT SYSDATE,
    CHECK (source_branch_id <> dest_branch_id)
);

CREATE TABLE shipments (
    shipment_id    NUMBER PRIMARY KEY,
    request_id     NUMBER NOT NULL REFERENCES transfer_requests(request_id),
    status         VARCHAR2(20) DEFAULT 'Prepared' CHECK (status IN ('Prepared','In Transit','Delivered','Cancelled')),
    shipped_date   DATE DEFAULT SYSDATE,
    delivered_date DATE
);

-- Module 2 (Audit Admin panel) creates tables and views from the application (DDL).
-- If needed, run once as SYSTEM:  GRANT CREATE TABLE, CREATE VIEW, CREATE SEQUENCE TO warehouse;

-- Temporary rows imported from handheld stock-count terminals.
CREATE TABLE handheld_terminal_cache (
    cache_id         NUMBER PRIMARY KEY,
    branch_id        NUMBER REFERENCES branches(branch_id),
    product_id       NUMBER REFERENCES products(product_id),
    counted_quantity NUMBER,
    captured_at      DATE DEFAULT SYSDATE NOT NULL
);

-- Sample data
INSERT INTO branches VALUES (seq_branches.NEXTVAL, 'Central Warehouse', 'Ankara', 'Ostim');
INSERT INTO branches VALUES (seq_branches.NEXTVAL, 'Kadikoy Branch', 'Istanbul', 'Kadikoy');
INSERT INTO branches VALUES (seq_branches.NEXTVAL, 'Konak Branch', 'Izmir', 'Konak');
INSERT INTO suppliers VALUES (seq_suppliers.NEXTVAL, 'Anatolia Supply Co.', '03120000000', 'info@anatolia.com');
INSERT INTO products VALUES (seq_products.NEXTVAL, 'Laptop', 'Electronics', 25000, 5, 1);
INSERT INTO products VALUES (seq_products.NEXTVAL, 'Mouse', 'Electronics', 300, 20, 1);
INSERT INTO products VALUES (seq_products.NEXTVAL, 'A4 Paper', 'Stationery', 150, 50, 1);
INSERT INTO stock VALUES (1, 1, 40);
INSERT INTO stock VALUES (1, 2, 200);
INSERT INTO stock VALUES (1, 3, 500);
INSERT INTO stock VALUES (2, 1, 8);
INSERT INTO stock VALUES (2, 2, 15);
INSERT INTO stock VALUES (3, 3, 30);
COMMIT;

-- =====================================================================
-- Role-based access control: application users (ADMIN / USER)
-- Passwords are stored as SHA-256 hashes of 'username:password'
-- =====================================================================
CREATE SEQUENCE seq_app_users START WITH 1 INCREMENT BY 1;

CREATE TABLE app_users (
    user_id       NUMBER PRIMARY KEY,
    username      VARCHAR2(50) NOT NULL UNIQUE,
    password_hash VARCHAR2(64) NOT NULL,
    full_name     VARCHAR2(100),
    role          VARCHAR2(10) NOT NULL CHECK (role IN ('ADMIN', 'USER')),
    is_active     NUMBER(1) DEFAULT 1 NOT NULL CHECK (is_active IN (0, 1)),
    created_at    DATE DEFAULT SYSDATE
);

INSERT INTO app_users (user_id, username, password_hash, full_name, role)
VALUES (seq_app_users.NEXTVAL, 'admin',
        RAWTOHEX(STANDARD_HASH('admin:admin123', 'SHA256')), 'System Administrator', 'ADMIN');
INSERT INTO app_users (user_id, username, password_hash, full_name, role)
VALUES (seq_app_users.NEXTVAL, 'user',
        RAWTOHEX(STANDARD_HASH('user:user123', 'SHA256')), 'Warehouse Staff', 'USER');
COMMIT;

-- =====================================================================
-- Functionality 14: audit trail of every stock change (trigger)
-- =====================================================================
CREATE SEQUENCE seq_stock_audit_log START WITH 1 INCREMENT BY 1;

CREATE TABLE stock_audit_log (
    log_id        NUMBER PRIMARY KEY,
    branch_id     NUMBER,
    product_id    NUMBER,
    action        VARCHAR2(10) NOT NULL,
    old_quantity  NUMBER,
    new_quantity  NUMBER,
    changed_by    VARCHAR2(50) NOT NULL,
    changed_at    DATE DEFAULT SYSDATE NOT NULL
);

CREATE OR REPLACE TRIGGER trg_stock_audit
AFTER INSERT OR UPDATE OR DELETE ON stock
FOR EACH ROW
DECLARE
    v_action VARCHAR2(10);
BEGIN
    IF INSERTING THEN
        v_action := 'INSERT';
    ELSIF UPDATING THEN
        v_action := 'UPDATE';
    ELSE
        v_action := 'DELETE';
    END IF;

    INSERT INTO stock_audit_log
        (log_id, branch_id, product_id, action, old_quantity, new_quantity, changed_by, changed_at)
    VALUES
        (seq_stock_audit_log.NEXTVAL,
         NVL(:NEW.branch_id, :OLD.branch_id),
         NVL(:NEW.product_id, :OLD.product_id),
         v_action, :OLD.quantity, :NEW.quantity,
         -- application user set by the app; falls back to the database user
         NVL(SYS_CONTEXT('USERENV', 'CLIENT_IDENTIFIER'), USER),
         SYSDATE);
END;
/

-- =====================================================================
-- Functionality 15: stock availability check before a transfer (PL/SQL)
-- Called inside the transfer transaction; it does NOT commit by itself.
-- =====================================================================
CREATE OR REPLACE PROCEDURE check_and_decrease_stock (
    p_branch_id  IN NUMBER,
    p_product_id IN NUMBER,
    p_quantity   IN NUMBER
) AS
    v_available NUMBER;
BEGIN
    IF p_quantity IS NULL OR p_quantity <= 0 THEN
        RAISE_APPLICATION_ERROR(-20003, 'Transfer quantity must be greater than zero.');
    END IF;

    -- SELECT ... FOR UPDATE locks the stock row until COMMIT/ROLLBACK
    SELECT quantity INTO v_available
    FROM stock
    WHERE branch_id = p_branch_id AND product_id = p_product_id
    FOR UPDATE;

    IF v_available < p_quantity THEN
        RAISE_APPLICATION_ERROR(-20001,
            'Insufficient stock at the source branch. Available: ' || v_available ||
            ', requested: ' || p_quantity || '.');
    END IF;

    UPDATE stock
    SET quantity = quantity - p_quantity
    WHERE branch_id = p_branch_id AND product_id = p_product_id;
EXCEPTION
    WHEN NO_DATA_FOUND THEN
        RAISE_APPLICATION_ERROR(-20002, 'This product is not stocked at the source branch.');
END;
/