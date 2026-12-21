"""
Static validation of LLM-generated SQL.

This is layer 2 of 3. The real security boundary is the database itself:
  1. Postgres role `erp_ai_ro`: SELECT-only on 4 tables + the org_users view, read-only transactions,
     statement_timeout, and Row-Level Security pinned to the caller's org.
  2. This guard: rejects anything that isn't a single, plain SELECT over allowed tables and allowed functions.
  3. Hard LIMIT wrapper so a query can never stream millions of rows.
"""
import sqlglot
from sqlglot import exp

# org_users is a tenant-filtered view of login users without password hashes; the users table stays blocked.
ALLOWED_TABLES = frozenset({
    "customers", "products", "orders", "order_items", "org_users",
    # sales flow: Customer P.O. -> Work Order -> Sales Invoice
    "customer_pos", "customer_po_lines", "work_orders", "work_order_materials",
    "sales_invoices", "sales_invoice_lines",
    # credit notes to customers (sales returns, rate differences); stores (warehouses)
    "credit_notes", "credit_note_lines", "stores",
    # delivery challans (dispatch before the invoice) and proforma invoices (advance bills), both from a customer P.O.
    "delivery_challans", "delivery_challan_lines", "proforma_invoices", "proforma_invoice_lines",
    # purchasing: vendors (no bank details or PAN: column grant) -> purchase orders -> goods received
    "vendors", "purchase_orders", "purchase_order_lines", "goods_receipts", "goods_receipt_lines",
    # ... -> purchase bill (vendor invoice); debit notes (rejections returned, rate differences)
    "purchase_bills", "purchase_bill_lines", "debit_notes", "debit_note_lines",
    # store credit note: inspected, accepted GRN quantity put into stock
    "store_credit_notes", "store_credit_note_lines",
    # engineering: material grades, processes, bills of materials
    "materials", "processes", "boms", "bom_lines", "bom_operations",
    # labour work (job work on customer material): order -> challan -> invoice
    "labour_work_orders", "labour_work_order_lines", "labour_challans", "labour_challan_lines",
    "labour_invoices", "labour_invoice_lines",
})

# Page rights (Master module) -> tables the AI may query for that user. A user who can't read the
# Customers page can't ask the AI about customers either.
PAGE_TABLES: dict[str, frozenset[str]] = {
    "customers": frozenset({"customers"}),
    "products": frozenset({"products"}),
    "orders": frozenset({"orders", "order_items"}),
    "master-users": frozenset({"org_users"}),
    "customer-pos": frozenset({"customer_pos", "customer_po_lines"}),
    "work-orders": frozenset({"work_orders", "work_order_materials"}),
    "sales-invoices": frozenset({"sales_invoices", "sales_invoice_lines"}),
    "credit-notes": frozenset({"credit_notes", "credit_note_lines"}),
    "delivery-challans": frozenset({"delivery_challans", "delivery_challan_lines"}),
    "proforma-invoices": frozenset({"proforma_invoices", "proforma_invoice_lines"}),
    "stores": frozenset({"stores"}),
    "vendors": frozenset({"vendors"}),
    "purchase-orders": frozenset({"purchase_orders", "purchase_order_lines"}),
    "goods-receipts": frozenset({"goods_receipts", "goods_receipt_lines"}),
    "purchase-bills": frozenset({"purchase_bills", "purchase_bill_lines"}),
    "debit-notes": frozenset({"debit_notes", "debit_note_lines"}),
    "store-credit-notes": frozenset({"store_credit_notes", "store_credit_note_lines"}),
    "materials": frozenset({"materials"}),
    "processes": frozenset({"processes"}),
    "bill-of-materials": frozenset({"boms", "bom_lines", "bom_operations"}),
    "labour-work-orders": frozenset({"labour_work_orders", "labour_work_order_lines"}),
    "labour-challans": frozenset({"labour_challans", "labour_challan_lines"}),
    "labour-work-invoices": frozenset({"labour_invoices", "labour_invoice_lines"}),
}


def tables_for_pages(readable_pages: set[str] | frozenset[str]) -> frozenset[str]:
    return frozenset().union(*(PAGE_TABLES.get(p, frozenset()) for p in readable_pages)) & ALLOWED_TABLES

FORBIDDEN_NODES: tuple[type[exp.Expression], ...] = (
    exp.Insert, exp.Update, exp.Delete, exp.Drop, exp.Create, exp.Alter,
    exp.Merge, exp.Command, exp.Into, exp.Lock, exp.Set, exp.TruncateTable,
    exp.Grant, exp.Copy, exp.Transaction, exp.Commit, exp.Rollback,
)

# The only functions generated SQL may call. An allow-list on purpose: Postgres has built-ins that run SQL passed as a string
# (query_to_xml_and_xmlschema, ts_stat, ...), which could call set_config('app.org_id', ...) and read another organization.
# Never add a function that takes SQL, a table name or a setting name, reads files, or generates rows or text of any size.
# Names are sqlglot's (see _function_name), which differ from Postgres' for some: those are noted.
ALLOWED_FUNCTIONS = frozenset({
    # expressions sqlglot models as functions
    "and", "or", "case", "if", "cast", "coalesce", "nullif", "greatest", "least", "exists", "array",
    # aggregates
    "count", "sum", "avg", "min", "max", "array_agg", "every", "mode", "corr", "grouping",
    "group_concat",  # string_agg
    "logical_or", "logical_and",  # bool_or, bool_and
    "percentile_cont", "percentile_disc",
    "stddev", "stddev_samp", "stddev_pop", "variance", "variance_pop",  # variance = var_samp, variance_pop = var_pop
    # window functions
    "row_number", "rank", "dense_rank", "percent_rank", "cume_dist", "ntile", "lag", "lead",
    "first_value", "last_value", "nth_value",
    # numbers
    "round", "abs", "ceil", "floor", "trunc", "sign", "mod", "power", "sqrt", "exp", "ln", "log",
    # dates
    "extract", "age", "make_date", "make_interval", "current_date", "current_timestamp",  # current_timestamp = now()
    "timestamp_trunc",  # date_trunc
    "time_to_str", "str_to_date", "str_to_time", "unix_to_time",  # to_char, to_date, to_timestamp
    "to_char", "to_number",
    # text
    "lower", "upper", "initcap", "trim", "btrim", "length", "char_length", "substring", "left", "right",
    "concat", "concat_ws", "replace", "split_part", "strpos", "starts_with",
    "str_position",  # position
    "regexp_like", "regexp_i_like", "regexp_replace",  # ~, ~*
    "array_size",  # array_length
})


class SqlRejected(ValueError):
    """Raised when generated SQL fails validation. Message is safe to show the model."""


def _function_name(f: exp.Func) -> str:
    if isinstance(f, exp.Anonymous):
        return str(f.name).lower()
    return f.sql_name().lower()


def _identifier(node: exp.Expression | None) -> str:
    """The name as Postgres resolves it: lower case unless quoted ("PRODUCTS" is not products)."""
    if not isinstance(node, exp.Identifier):
        return ""
    return node.name if node.args.get("quoted") else node.name.lower()


def _is_cte_reference(table: exp.Table) -> bool:
    """Does this name mean a CTE in scope here, rather than a real table?

    Follows Postgres: a WITH is visible in the query it belongs to and in its own later CTEs; a CTE sees itself only
    with RECURSIVE. So in `WITH products AS (SELECT * FROM products) ...` the inner name is the real table.
    """
    if table.db or table.catalog:
        return False
    name = _identifier(table.this)
    node: exp.Expression = table
    inside: exp.CTE | None = None  # the CTE we are coming out of, when climbing through a WITH
    while node.parent is not None:
        parent = node.parent
        if isinstance(node, exp.CTE):
            inside = node
        elif not isinstance(node, exp.With):
            inside = None
        if isinstance(parent, exp.With):
            visible = parent.expressions
            if inside is not None and not parent.args.get("recursive"):
                visible = visible[:next(i for i, cte in enumerate(visible) if cte is inside)]
        elif isinstance(node, exp.With):
            visible = []  # already handled at the WITH itself
        else:
            visible = [cte for w in parent.args.values() if isinstance(w, exp.With) for cte in w.expressions]
        if any(_identifier(cte.args["alias"].this) == name for cte in visible):
            return True
        node = parent
    return False


def validate_sql(sql: str, max_rows: int = 500, allowed_tables: frozenset[str] | None = None) -> str:
    """Return a safe, row-limited version of `sql` or raise SqlRejected.

    `allowed_tables` narrows ALLOWED_TABLES to what this user's page rights permit.
    """
    allowed = ALLOWED_TABLES if allowed_tables is None else (ALLOWED_TABLES & allowed_tables)
    if not sql or not sql.strip():
        raise SqlRejected("Empty query.")
    cleaned = sql.strip().rstrip(";").strip()

    try:
        statements = [s for s in sqlglot.parse(cleaned, read="postgres") if s is not None]
    except sqlglot.errors.SqlglotError as e:  # ParseError, and TokenError (e.g. an unclosed quote)
        raise SqlRejected(f"Could not parse SQL: {str(e).splitlines()[0]}") from e

    if len(statements) != 1:
        raise SqlRejected("Exactly one statement is allowed.")
    tree = statements[0]

    if not isinstance(tree, (exp.Select, exp.Union, exp.Intersect, exp.Except)):
        raise SqlRejected("Only SELECT queries are allowed.")

    for node_type in FORBIDDEN_NODES:
        if tree.find(node_type) is not None:
            raise SqlRejected(f"Forbidden operation: {node_type.__name__.upper()}.")

    for f in tree.find_all(exp.Func):
        name = _function_name(f)
        if name not in ALLOWED_FUNCTIONS:
            raise SqlRejected(f"Function not allowed: {name}.")

    for t in tree.find_all(exp.Table):
        name = t.name.lower()
        schema = (t.db or "").lower()
        if _is_cte_reference(t):
            continue
        if schema not in ("", "public"):
            raise SqlRejected(f"Schema not allowed: {schema}.")
        if name in ALLOWED_TABLES and name not in allowed:
            raise SqlRejected(
                f"Table not allowed: {name}. This user has no permission to read that data. "
                f"Tables this user may query: {', '.join(sorted(allowed)) or 'none'}."
            )
        if name not in allowed:
            raise SqlRejected(
                f"Table not allowed: {name}. Allowed tables: {', '.join(sorted(allowed)) or 'none'}."
            )

    # Re-emit from the AST (normalises comments / weird whitespace) and enforce a hard limit.
    inner = tree.sql(dialect="postgres", comments=False)
    return f"SELECT * FROM ({inner}) AS _q LIMIT {int(max_rows)}"
