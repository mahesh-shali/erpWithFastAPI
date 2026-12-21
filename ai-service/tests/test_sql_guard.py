import pytest

from app.sql_guard import SqlRejected, validate_sql


@pytest.mark.parametrize("sql", [
    "SELECT count(*) FROM customers",
    "select name, unit_price from products where category = 'Electronics' order by unit_price desc limit 5",
    "SELECT c.city, sum(o.total_amount) FROM orders o JOIN customers c ON c.id = o.customer_id GROUP BY c.city",
    "WITH monthly AS (SELECT date_trunc('month', ordered_at) m, sum(total_amount) t FROM orders GROUP BY 1) "
    "SELECT * FROM monthly ORDER BY m",
    "SELECT name FROM products UNION SELECT name FROM customers",
    "SELECT * FROM public.orders;",
    "SELECT p.name, sum(oi.quantity) FROM order_items oi JOIN products p ON p.id = oi.product_id GROUP BY p.name",
])
def test_valid_selects_pass_and_get_wrapped_with_limit(sql):
    safe = validate_sql(sql, max_rows=500)
    assert safe.startswith("SELECT * FROM (")
    assert safe.endswith("LIMIT 500")


@pytest.mark.parametrize("sql,reason", [
    ("DELETE FROM orders", "Only SELECT"),
    ("UPDATE products SET unit_price = 0", "Only SELECT"),
    ("INSERT INTO customers(name) VALUES ('x')", "Only SELECT"),
    ("DROP TABLE orders", "Only SELECT"),
    ("TRUNCATE orders", ""),
    ("SELECT 1; DROP TABLE orders", "Exactly one statement"),
    ("SELECT * FROM users", "Table not allowed"),
    ("SELECT password_hash FROM users", "Table not allowed"),
    ("SELECT * FROM chat_audit_log", "Table not allowed"),
    ("SELECT * FROM pg_catalog.pg_user", "Schema not allowed"),
    ("SELECT * FROM information_schema.tables", "Schema not allowed"),
    ("SELECT pg_sleep(10)", "Function not allowed"),
    ("SELECT pg_read_file('/etc/passwd')", "Function not allowed"),
    ("SELECT current_setting('app.org_id')", "Function not allowed"),
    ("SELECT set_config('app.org_id', 'x', false)", "Function not allowed"),
    ("SELECT * FROM generate_series(1, 100000000)", ""),
    ("SELECT * INTO stolen FROM customers", "Forbidden operation"),
    ("WITH d AS (DELETE FROM orders RETURNING *) SELECT * FROM d", "Forbidden operation"),
    ("", "Empty"),
    ("this is not sql", ""),
    ("SELECT name FROM products WHERE name ILIKE 'brass ORDER BY unit_price", "Could not parse"),  # TokenError
])
def test_dangerous_or_invalid_sql_is_rejected(sql, reason):
    with pytest.raises(SqlRejected) as e:
        validate_sql(sql)
    assert reason in str(e.value)


def test_cte_name_shadowing_forbidden_table_is_still_checked_inside():
    # CTE named like an allowed alias but reading a forbidden table
    with pytest.raises(SqlRejected):
        validate_sql("WITH x AS (SELECT * FROM users) SELECT * FROM x")


def test_comments_are_stripped_from_output():
    safe = validate_sql("SELECT count(*) /* sneaky */ FROM customers -- trailing")
    assert "sneaky" not in safe and "trailing" not in safe


def test_max_rows_is_integer_only():
    assert validate_sql("SELECT 1 FROM orders", max_rows=10).endswith("LIMIT 10")


def test_org_users_view_allowed_but_users_table_still_blocked():
    assert "org_users" in validate_sql("SELECT role, count(*) FROM org_users GROUP BY role")
    with pytest.raises(SqlRejected, match="Table not allowed"):
        validate_sql("SELECT u.email FROM org_users o JOIN users u ON u.id = o.id")


def test_allowed_tables_narrow_per_user():
    from app.sql_guard import tables_for_pages
    allowed = tables_for_pages({"orders", "ai-chat"})
    assert allowed == {"orders", "order_items"}
    validate_sql("SELECT count(*) FROM orders o JOIN order_items i ON i.order_id = o.id", allowed_tables=allowed)
    with pytest.raises(SqlRejected, match="no permission"):
        validate_sql("SELECT c.city FROM orders o JOIN customers c ON c.id = o.customer_id", allowed_tables=allowed)


@pytest.mark.parametrize("fn", ["log_chat", "session_is_active", "ai_user_access", "effective_page_permissions"])
def test_internal_security_functions_cannot_be_called(fn):
    with pytest.raises(SqlRejected):
        validate_sql(f"SELECT {fn}('00000000-0000-0000-0000-000000000000', '00000000-0000-0000-0000-000000000000')")


def test_purchase_engineering_and_labour_tables_follow_their_pages():
    from app.sql_guard import tables_for_pages
    assert tables_for_pages({"purchase-orders"}) == {"purchase_orders", "purchase_order_lines"}
    assert tables_for_pages({"bill-of-materials"}) == {"boms", "bom_lines", "bom_operations"}
    assert tables_for_pages({"labour-work-invoices"}) == {"labour_invoices", "labour_invoice_lines"}
    assert tables_for_pages({"purchase-bills"}) == {"purchase_bills", "purchase_bill_lines"}
    assert tables_for_pages({"debit-notes"}) == {"debit_notes", "debit_note_lines"}
    assert tables_for_pages({"credit-notes"}) == {"credit_notes", "credit_note_lines"}
    assert tables_for_pages({"delivery-challans"}) == {"delivery_challans", "delivery_challan_lines"}
    assert tables_for_pages({"proforma-invoices"}) == {"proforma_invoices", "proforma_invoice_lines"}
    assert tables_for_pages({"store-credit-notes", "stores"}) == {"store_credit_notes", "store_credit_note_lines", "stores"}
    allowed = tables_for_pages({"purchase-orders", "vendors", "products"})
    validate_sql("SELECT v.name, sum(p.grand_total) FROM purchase_orders p JOIN vendors v ON v.id = p.vendor_id "
                 "WHERE p.status <> 'Cancelled' GROUP BY v.name", allowed_tables=allowed)
    with pytest.raises(SqlRejected, match="no permission"):
        validate_sql("SELECT count(*) FROM boms", allowed_tables=allowed)
    with pytest.raises(SqlRejected, match="no permission"):
        validate_sql("SELECT count(*) FROM labour_work_orders", allowed_tables=allowed)
    with pytest.raises(SqlRejected, match="no permission"):
        validate_sql("SELECT sum(grand_total) FROM purchase_bills", allowed_tables=allowed)


def test_sales_flow_tables_follow_their_pages():
    from app.sql_guard import tables_for_pages
    assert tables_for_pages({"customer-pos"}) == {"customer_pos", "customer_po_lines"}
    assert tables_for_pages({"work-orders"}) == {"work_orders", "work_order_materials"}
    assert tables_for_pages({"sales-invoices"}) == {"sales_invoices", "sales_invoice_lines"}
    allowed = tables_for_pages({"sales-invoices", "customers"})
    validate_sql("SELECT c.name, sum(i.grand_total) FROM sales_invoices i JOIN customers c ON c.id = i.customer_id "
                 "WHERE i.status = 'Submitted' GROUP BY c.name", allowed_tables=allowed)
    with pytest.raises(SqlRejected, match="no permission"):
        validate_sql("SELECT count(*) FROM work_orders", allowed_tables=allowed)


@pytest.mark.parametrize("call", [
    # run SQL given as a string: could call set_config('app.org_id', ...) and read another organization
    "query_to_xml('SELECT 1', true, true, '')",
    "query_to_xml_and_xmlschema('SELECT set_config(''app.org_id'', ''x'', true)', true, true, '')",
    "pg_catalog.query_to_xml_and_xmlschema('SELECT 1', true, true, '')",
    '"query_to_xml_and_xmlschema"(\'SELECT 1\', true, true, \'\')',
    "query_to_xmlschema('SELECT 1', true, true, '')",
    "ts_stat('SELECT to_tsvector(name) FROM vendors')",
    # read any table by name
    "table_to_xml('vendors', true, true, '')",
    "schema_to_xml('public', true, true, '')",
    "database_to_xml(true, true, '')",
    # anything not on the list
    "pg_catalog.set_config('app.org_id', 'x', true)",
    "nextval('some_seq')",
    "repeat('x', 1000000000)",
    "some_future_function(1)",
])
def test_functions_not_on_the_allow_list_are_rejected(call):
    for sql in (f"SELECT {call}", f"SELECT name FROM customers WHERE {call} IS NOT NULL",
                f"WITH x AS (SELECT {call} AS v) SELECT v FROM x"):
        with pytest.raises(SqlRejected, match="Function not allowed"):
            validate_sql(sql)
    with pytest.raises(SqlRejected):
        validate_sql(f"SELECT * FROM {call}")


@pytest.mark.parametrize("expr", [
    "date_trunc('month', ordered_at)", "to_char(ordered_at, 'YYYY-MM')", "extract(year from ordered_at)", "now()",
    "current_date - interval '30 days'", "age(ordered_at)", "to_date('2026-04-01', 'YYYY-MM-DD')",
    "round(total_amount::numeric, 2)", "coalesce(nullif(total_amount, 0), 1)", "trunc(total_amount)", "abs(total_amount)",
    "CASE WHEN total_amount > 5 AND status = 'x' OR total_amount < 1 THEN 1 ELSE 0 END", "lower(status) || upper(status)",
    "status ~* 'ship'", "position('a' in status)", "substring(status from 1 for 2)", "concat(status, '-', id)",
    "count(*) FILTER (WHERE status = 'Shipped')", "string_agg(DISTINCT status, ', ')", "bool_or(total_amount > 5)",
    "percentile_cont(0.5) WITHIN GROUP (ORDER BY total_amount)", "stddev(total_amount)", "var_samp(total_amount)",
    "rank() OVER (ORDER BY total_amount)", "lag(total_amount) OVER (ORDER BY ordered_at)",
    "sum(total_amount) OVER (PARTITION BY status)",
])
def test_ordinary_reporting_functions_are_allowed(expr):
    validate_sql(f"SELECT {expr} FROM orders")


@pytest.mark.parametrize("sql", [
    "WITH products AS (SELECT * FROM products) SELECT count(*) FROM products",  # reads the real table inside
    "WITH a AS (WITH products AS (SELECT 1 AS x) SELECT * FROM products) SELECT p.* FROM products p",  # out of scope
    "SELECT (WITH products AS (SELECT 1 AS x) SELECT x FROM products), p.name FROM products p",
    "(WITH products AS (SELECT 1 AS x) SELECT x FROM products) UNION ALL SELECT unit_price FROM products",
    "WITH a AS (SELECT * FROM products), products AS (SELECT 1 AS x) SELECT * FROM a",  # named only later
    'WITH "PRODUCTS" AS (SELECT 1 AS x) SELECT * FROM products',  # quoted: another name
    "WITH products AS (SELECT 1 AS x) SELECT * FROM public.products",
])
def test_cte_name_does_not_open_a_table_the_user_may_not_read(sql):
    with pytest.raises(SqlRejected, match="no permission"):
        validate_sql(sql, allowed_tables=frozenset({"customers"}))


@pytest.mark.parametrize("sql", [
    "WITH a AS (SELECT city FROM customers), b AS (SELECT city FROM a) SELECT * FROM b JOIN a ON a.city = b.city",
    "WITH a AS (SELECT city FROM customers) SELECT city FROM a UNION SELECT city FROM a",
    "WITH a AS (SELECT city FROM customers) SELECT * FROM (SELECT * FROM A) s WHERE EXISTS (SELECT 1 FROM a)",
    "WITH customers AS (SELECT city FROM customers) SELECT * FROM customers",
    "WITH RECURSIVE n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n WHERE i < 12) SELECT i FROM n",
    "WITH a AS (SELECT city FROM customers) SELECT * FROM (WITH b AS (SELECT * FROM a) SELECT * FROM b) s",
])
def test_ctes_in_scope_are_allowed(sql):
    validate_sql(sql, allowed_tables=frozenset({"customers"}))
