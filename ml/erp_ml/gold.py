"""The answer key: hand-written SQL for every question template, and plain-Python answers from the rows.

This replaces the Groq teacher. Each template in questions.py has one correct query here, written once for this
schema and these business rules (revenue excludes Cancelled orders, invoiced sales = Submitted invoices, items
and customers are looked up by *name*, never by an id the user can't know). `synth` runs these queries on your
database through the real agent, so the training data is correct by construction and needs no API at all.

Adding a template: add (id, text) to questions.TEMPLATES and an entry here with the same id; the test
`test_every_template_has_gold_sql` fails until both exist. Placeholders ({city}, {product}, {n}, ...) are filled
with SQL-escaped literals by `render_sql`.
"""
import datetime as dt
import re
import string
from dataclasses import dataclass
from typing import Any


@dataclass(frozen=True)
class Gold:
    sql: str      # format string; placeholders become SQL literals
    intro: str    # first words of the answer, e.g. "Customers in {city}" (placeholders as plain text)


NOT_CANCELLED = "o.status <> 'Cancelled'"

GOLD: dict[str, Gold] = {
    # customers
    "cust_count": Gold("SELECT COUNT(*) AS customers FROM customers", "Number of customers"),
    "cust_city": Gold("SELECT COUNT(*) AS customers FROM customers WHERE city ILIKE {city}",
                      "Customers in {city}"),
    "cust_top_cities": Gold("SELECT city, COUNT(*) AS customers FROM customers GROUP BY city "
                            "ORDER BY customers DESC, city LIMIT {n}", "Top {n} cities by number of customers"),
    "cust_by_country": Gold("SELECT country, COUNT(*) AS customers FROM customers GROUP BY country "
                            "ORDER BY customers DESC, country", "Customers per country"),
    "cust_new_year": Gold("SELECT COUNT(*) AS new_customers FROM customers "
                          "WHERE EXTRACT(YEAR FROM created_at) = {year}", "New customers in {year}"),
    "cust_list_city": Gold("SELECT name, email, phone FROM customers WHERE city ILIKE {city} ORDER BY name",
                           "Customers in {city}"),
    "cust_no_orders": Gold("SELECT c.name, c.email FROM customers c "
                           "WHERE NOT EXISTS (SELECT 1 FROM orders o WHERE o.customer_id = c.id) ORDER BY c.name",
                           "Customers who have never placed an order"),
    "cust_payment_terms": Gold("SELECT name, payment_terms_days FROM customers WHERE payment_terms_days > 30 "
                               "ORDER BY payment_terms_days DESC, name",
                               "Customers with payment terms longer than 30 days"),
    "cust_list": Gold("SELECT name, city, email, phone FROM customers ORDER BY name", "Here are your customers"),
    "cust_details": Gold("SELECT name, contact_person, email, phone, city, state, payment_terms_days "
                         "FROM customers WHERE name ILIKE {customer}", "Details of {customer}"),
    # items / products
    "prod_count": Gold("SELECT COUNT(*) AS items FROM products", "Items in the catalog"),
    "prod_category": Gold("SELECT COUNT(*) AS items FROM products WHERE category ILIKE {category}",
                          "Items in the {category} category"),
    "prod_low_stock": Gold("SELECT sku, name, stock_quantity FROM products WHERE stock_quantity < 10 "
                           "ORDER BY stock_quantity, name", "Items with low stock (under 10 units)"),
    "prod_reorder": Gold("SELECT sku, name, stock_quantity, reorder_level FROM products "
                         "WHERE stock_quantity < reorder_level ORDER BY reorder_level - stock_quantity DESC, name",
                         "Items below their reorder level"),
    "prod_expensive": Gold("SELECT name, unit_price FROM products ORDER BY unit_price DESC LIMIT {n}",
                           "The {n} most expensive items"),
    "prod_stock_value": Gold("SELECT COALESCE(SUM(stock_quantity * unit_price), 0) AS stock_value FROM products",
                             "Total stock value at sales price"),
    "prod_avg_price_cat": Gold("SELECT category, ROUND(AVG(unit_price), 2) AS avg_price FROM products "
                               "GROUP BY category ORDER BY avg_price DESC", "Average item price per category"),
    "prod_by_type": Gold("SELECT item_type, COUNT(*) AS items FROM products GROUP BY item_type "
                         "ORDER BY items DESC, item_type", "Items per item type"),
    "prod_price": Gold("SELECT name, unit_price FROM products WHERE name ILIKE {product}", "Price of {product}"),
    "prod_inactive": Gold("SELECT sku, name, category FROM products WHERE NOT is_active ORDER BY name",
                          "Inactive items"),
    "prod_list": Gold("SELECT sku, name, category, unit_price, stock_quantity FROM products ORDER BY name",
                      "Here are your items"),
    "prod_list_category": Gold("SELECT sku, name, unit_price, stock_quantity FROM products "
                               "WHERE category ILIKE {category} ORDER BY name", "Items in the {category} category"),
    "prod_categories": Gold("SELECT category, COUNT(*) AS items FROM products GROUP BY category "
                            "ORDER BY items DESC, category", "Your item categories"),
    "prod_stock": Gold("SELECT name, stock_quantity FROM products WHERE name ILIKE {product}",
                       "Stock of {product}"),
    # orders
    "ord_revenue": Gold("SELECT COALESCE(SUM(total_amount), 0) AS revenue FROM orders "
                        "WHERE status <> 'Cancelled'", "Total revenue (excluding cancelled orders)"),
    "ord_revenue_year": Gold("SELECT COALESCE(SUM(total_amount), 0) AS revenue FROM orders "
                             "WHERE status <> 'Cancelled' AND EXTRACT(YEAR FROM ordered_at) = {year}",
                             "Revenue in {year} (excluding cancelled orders)"),
    "ord_revenue_month": Gold("SELECT to_char(ordered_at, 'YYYY-MM') AS month, SUM(total_amount) AS revenue "
                              "FROM orders WHERE status <> 'Cancelled' AND EXTRACT(YEAR FROM ordered_at) = {year} "
                              "GROUP BY 1 ORDER BY 1", "Revenue by month in {year}"),
    "ord_status": Gold("SELECT status, COUNT(*) AS orders FROM orders GROUP BY status ORDER BY orders DESC, status",
                       "Orders per status"),
    "ord_status_one": Gold("SELECT COUNT(*) AS orders FROM orders WHERE status = {status}",
                           "{status} orders"),
    "ord_avg_value": Gold("SELECT ROUND(AVG(total_amount), 2) AS avg_order_value FROM orders "
                          "WHERE status <> 'Cancelled'", "Average order value (excluding cancelled orders)"),
    "ord_top_customers": Gold("SELECT c.name, SUM(o.total_amount) AS revenue FROM orders o "
                              "JOIN customers c ON c.id = o.customer_id WHERE " + NOT_CANCELLED +
                              " GROUP BY c.id, c.name ORDER BY revenue DESC LIMIT {n}",
                              "Top {n} customers by revenue"),
    "ord_customer_total": Gold("SELECT COALESCE(SUM(o.total_amount), 0) AS total_spent FROM orders o "
                               "JOIN customers c ON c.id = o.customer_id WHERE c.name ILIKE {customer} AND "
                               + NOT_CANCELLED, "{customer} has spent"),
    "ord_customer_count": Gold("SELECT COUNT(*) AS orders FROM orders o JOIN customers c ON c.id = o.customer_id "
                               "WHERE c.name ILIKE {customer}", "Orders placed by {customer}"),
    "ord_city_revenue": Gold("SELECT c.city, SUM(o.total_amount) AS revenue FROM orders o "
                             "JOIN customers c ON c.id = o.customer_id WHERE " + NOT_CANCELLED +
                             " GROUP BY c.city ORDER BY revenue DESC LIMIT 1", "The city with the most revenue"),
    "ord_largest": Gold("SELECT c.name AS customer, o.total_amount, o.status, o.ordered_at::date AS ordered_on "
                        "FROM orders o JOIN customers c ON c.id = o.customer_id WHERE " + NOT_CANCELLED +
                        " ORDER BY o.total_amount DESC LIMIT {n}", "The {n} largest orders"),
    "ord_recent": Gold("SELECT c.name AS customer, o.status, o.total_amount, o.ordered_at::date AS ordered_on "
                       "FROM orders o JOIN customers c ON c.id = o.customer_id ORDER BY o.ordered_at DESC LIMIT {n}",
                       "The {n} most recent orders"),
    "ord_list_customer": Gold("SELECT o.ordered_at::date AS ordered_on, o.status, o.total_amount FROM orders o "
                              "JOIN customers c ON c.id = o.customer_id WHERE c.name ILIKE {customer} "
                              "ORDER BY o.ordered_at DESC", "Orders from {customer}"),
    # order lines
    "oi_top_qty": Gold("SELECT p.name, SUM(oi.quantity) AS units_sold FROM order_items oi "
                       "JOIN orders o ON o.id = oi.order_id JOIN products p ON p.id = oi.product_id "
                       "WHERE " + NOT_CANCELLED + " GROUP BY p.id, p.name ORDER BY units_sold DESC LIMIT {n}",
                       "Top {n} items by quantity sold"),
    "oi_top_revenue": Gold("SELECT p.name, SUM(oi.quantity * oi.unit_price) AS revenue FROM order_items oi "
                           "JOIN orders o ON o.id = oi.order_id JOIN products p ON p.id = oi.product_id "
                           "WHERE " + NOT_CANCELLED + " GROUP BY p.id, p.name ORDER BY revenue DESC LIMIT {n}",
                           "Top {n} items by revenue"),
    "oi_category_sales": Gold("SELECT p.category, SUM(oi.quantity * oi.unit_price) AS sales FROM order_items oi "
                              "JOIN orders o ON o.id = oi.order_id JOIN products p ON p.id = oi.product_id "
                              "WHERE " + NOT_CANCELLED + " GROUP BY p.category ORDER BY sales DESC",
                              "Sales per item category"),
    "oi_item_sold": Gold("SELECT COALESCE(SUM(oi.quantity), 0) AS units_sold FROM order_items oi "
                         "JOIN orders o ON o.id = oi.order_id JOIN products p ON p.id = oi.product_id "
                         "WHERE p.name ILIKE {product} AND " + NOT_CANCELLED, "Units of {product} sold"),
    "oi_never_sold": Gold("SELECT p.sku, p.name FROM products p "
                          "WHERE NOT EXISTS (SELECT 1 FROM order_items oi WHERE oi.product_id = p.id) "
                          "ORDER BY p.name", "Items that have never been sold"),
    # users (people who log in; never customers)
    "usr_count": Gold("SELECT COUNT(*) AS users FROM org_users", "Users who can log in"),
    "usr_roles": Gold("SELECT role, COUNT(*) AS users FROM org_users GROUP BY role ORDER BY users DESC, role",
                      "Users per role"),
    "usr_never_logged": Gold("SELECT full_name, email FROM org_users WHERE last_login_at IS NULL "
                             "ORDER BY full_name", "Users who have never signed in"),
    "usr_admins": Gold("SELECT full_name, email, role FROM org_users WHERE role IN ('SuperAdmin', 'Admin') "
                       "ORDER BY full_name", "Admins"),
    "usr_list": Gold("SELECT full_name, email, role FROM org_users ORDER BY full_name", "Here are your users"),
    # customer P.O.s
    "po_open": Gold("SELECT COUNT(*) AS open_pos FROM customer_pos WHERE status = 'Confirmed'",
                    "Open (confirmed) customer P.O.s"),
    "po_status": Gold("SELECT status, COUNT(*) AS pos FROM customer_pos GROUP BY status ORDER BY pos DESC, status",
                      "Customer P.O.s per status"),
    "po_value_customer": Gold("SELECT c.name AS customer, COUNT(*) AS pos, SUM(po.grand_total) AS total_value "
                              "FROM customer_pos po JOIN customers c ON c.id = po.customer_id "
                              "WHERE po.status = 'Confirmed' GROUP BY c.id, c.name ORDER BY total_value DESC",
                              "Value of confirmed customer P.O.s per customer"),
    "po_pending_qty": Gold("SELECT po.number, c.name AS customer, p.name AS item, l.quantity, l.invoiced_qty, "
                           "l.quantity - l.invoiced_qty AS pending_qty FROM customer_po_lines l "
                           "JOIN customer_pos po ON po.id = l.customer_po_id "
                           "JOIN customers c ON c.id = po.customer_id JOIN products p ON p.id = l.product_id "
                           "WHERE po.status = 'Confirmed' AND l.quantity > l.invoiced_qty "
                           "ORDER BY po.number, l.line_no", "Customer P.O. lines still to invoice"),
    "po_due": Gold("SELECT po.number, c.name AS customer, po.delivery_date FROM customer_pos po "
                   "JOIN customers c ON c.id = po.customer_id "
                   "WHERE po.status = 'Confirmed' AND po.delivery_date < CURRENT_DATE ORDER BY po.delivery_date",
                   "Confirmed customer P.O.s past their delivery date"),
    "po_list": Gold("SELECT po.number, c.name AS customer, po.po_date, po.status, po.grand_total "
                    "FROM customer_pos po JOIN customers c ON c.id = po.customer_id "
                    "ORDER BY po.po_date DESC, po.number DESC", "Here are your customer P.O.s"),
    # work orders
    "wo_count": Gold("SELECT COUNT(*) AS completed_work_orders FROM work_orders WHERE status = 'Submitted'",
                     "Completed work orders"),
    "wo_cost_item": Gold("SELECT p.name AS item, SUM(w.quantity) AS produced, "
                         "ROUND(SUM(w.total_cost) / NULLIF(SUM(w.quantity), 0), 2) AS avg_unit_cost "
                         "FROM work_orders w JOIN products p ON p.id = w.product_id WHERE w.status = 'Submitted' "
                         "GROUP BY p.id, p.name ORDER BY avg_unit_cost DESC", "Average production cost per unit"),
    "wo_materials": Gold("SELECT p.name AS material, SUM(m.quantity) AS quantity_used, SUM(m.amount) AS value "
                         "FROM work_order_materials m JOIN work_orders w ON w.id = m.work_order_id "
                         "JOIN products p ON p.id = m.product_id WHERE w.status = 'Submitted' "
                         "GROUP BY p.id, p.name ORDER BY quantity_used DESC LIMIT 10",
                         "Raw materials consumed most in production"),
    "wo_for_stock": Gold("SELECT COUNT(*) AS work_orders_for_stock FROM work_orders "
                         "WHERE customer_po_id IS NULL AND status <> 'Cancelled'", "Work orders made for stock"),
    "wo_list": Gold("SELECT w.number, p.name AS item, w.quantity, w.status, w.posting_date "
                    "FROM work_orders w JOIN products p ON p.id = w.product_id "
                    "ORDER BY w.posting_date DESC, w.number DESC", "Here are your work orders"),
    # sales invoices (only Submitted ones count)
    "si_total": Gold("SELECT COALESCE(SUM(grand_total), 0) AS invoiced_sales FROM sales_invoices "
                     "WHERE status = 'Submitted'", "Total invoiced sales"),
    "si_month": Gold("SELECT to_char(invoice_date, 'YYYY-MM') AS month, SUM(grand_total) AS invoiced_sales "
                     "FROM sales_invoices WHERE status = 'Submitted' AND EXTRACT(YEAR FROM invoice_date) = {year} "
                     "GROUP BY 1 ORDER BY 1", "Invoiced sales by month in {year}"),
    "si_customer": Gold("SELECT c.name AS customer, SUM(si.grand_total) AS invoiced_sales FROM sales_invoices si "
                        "JOIN customers c ON c.id = si.customer_id WHERE si.status = 'Submitted' "
                        "GROUP BY c.id, c.name ORDER BY invoiced_sales DESC LIMIT 10",
                        "Customers with the highest invoiced sales"),
    "si_margin": Gold("SELECT COALESCE(SUM(sub_total - discount_total - cost_of_goods), 0) AS gross_margin "
                      "FROM sales_invoices WHERE status = 'Submitted'", "Gross margin on submitted invoices"),
    "si_tax": Gold("SELECT COALESCE(SUM(tax_total), 0) AS gst_charged FROM sales_invoices WHERE status = 'Submitted'",
                   "GST charged on submitted invoices"),
    "si_overdue": Gold("SELECT si.number, c.name AS customer, si.due_date, si.grand_total FROM sales_invoices si "
                       "JOIN customers c ON c.id = si.customer_id "
                       "WHERE si.status = 'Submitted' AND si.due_date < CURRENT_DATE ORDER BY si.due_date",
                       "Submitted invoices past their due date"),
    "si_state": Gold("SELECT billing_state, SUM(grand_total) AS invoiced_sales FROM sales_invoices "
                     "WHERE status = 'Submitted' GROUP BY billing_state ORDER BY invoiced_sales DESC",
                     "Invoiced sales per billing state"),
    "si_list": Gold("SELECT si.number, c.name AS customer, si.invoice_date, si.status, si.grand_total "
                    "FROM sales_invoices si JOIN customers c ON c.id = si.customer_id "
                    "ORDER BY si.invoice_date DESC, si.number DESC", "Here are your sales invoices"),
}

# Questions the assistant answers without SQL (the system prompt says so); the exact reply to learn.
NO_SQL: dict[str, str] = {
    "meta_hello": (
        "I answer questions about your ERP data: customers, items and stock, orders and revenue, customer P.O.s, "
        "work orders and sales invoices. For example: \"Who are the top 5 customers by revenue?\", "
        "\"Which items are below their reorder level?\" or \"Show invoiced sales by month for this year.\""),
    "meta_orders_per_user": (
        "I can't answer that: orders aren't linked to the users who created them (there is no \"created by\"), "
        "so I can't count orders per user. I can show orders per customer instead."),
}


def sql_literal(v: Any) -> str:
    if isinstance(v, bool):
        return "TRUE" if v else "FALSE"
    if isinstance(v, int):
        return str(v)
    return "'" + str(v).replace("'", "''") + "'"


def placeholder_names(text: str) -> set[str]:
    return {f for _, f, _, _ in string.Formatter().parse(text) if f}


def render_sql(template: str, params: dict[str, Any]) -> str:
    return GOLD[template].sql.format(**{k: sql_literal(params[k]) for k in placeholder_names(GOLD[template].sql)})


# ---------- answers from rows (no LLM) ----------
_MONEY = re.compile(r"revenue|amount|price|value|sales|spent|cost|margin|gst|tax|grand_total|sub_total", re.I)
_COUNTISH = re.compile(r"qty|quantity|units|count|level|days|produced|^(customers|items|orders|users|pos)$", re.I)
MAX_TABLE_ROWS = 20


def _inr(x: float) -> str:
    """Indian digit grouping: 1,23,45,678.90."""
    sign, x = ("-" if x < 0 else ""), abs(x)
    whole, frac = f"{x:.2f}".split(".")
    if len(whole) > 3:
        head, tail = whole[:-3], whole[-3:]
        head = ",".join([head[max(0, i - 2):i] for i in range(len(head), 0, -2)][::-1])
        whole = f"{head},{tail}"
    return f"{sign}₹{whole}.{frac}"


def format_value(column: str, v: Any) -> str:
    if v is None:
        return "-"
    if isinstance(v, bool):
        return "yes" if v else "no"
    if isinstance(v, (int, float)):
        if _MONEY.search(column) and not _COUNTISH.search(column):
            return _inr(float(v))
        if isinstance(v, float) and not v.is_integer():
            return f"{v:,.2f}"
        return f"{int(v):,}"
    s = str(v)
    if re.fullmatch(r"\d{4}-\d{2}-\d{2}T00:00:00(\+00:00|Z)?", s):
        return s[:10]
    if re.fullmatch(r"\d{4}-\d{2}-\d{2}T.*", s):
        try:
            return dt.datetime.fromisoformat(s).strftime("%Y-%m-%d %H:%M")
        except ValueError:
            return s
    return s


def _label(column: str) -> str:
    return column.replace("_", " ").capitalize()


def answer_from_result(intro: str, columns: list[str], rows: list[list[Any]], row_count: int | None = None) -> str:
    """A short, deterministic answer: one value in bold, or a Markdown table (first 20 rows)."""
    row_count = len(rows) if row_count is None else row_count
    if row_count == 0 or not rows:
        return f"{intro}: none found."
    if len(columns) == 1 and row_count == 1:
        return f"{intro}: **{format_value(columns[0], rows[0][0])}**."
    if row_count == 1:
        # values the sentence already names ("Price of Product 7") aren't repeated
        cells = [(c, v) for c, v in zip(columns, rows[0]) if str(v).lower() not in intro.lower()] or \
            list(zip(columns, rows[0]))
        if len(cells) == 1:
            return f"{intro}: **{format_value(*cells[0])}**."
        parts = ", ".join(f"{_label(c)} **{format_value(c, v)}**" for c, v in cells)
        return f"{intro}: {parts}."
    shown = rows[:MAX_TABLE_ROWS]
    lines = [f"{intro} ({row_count}):", "",
             "| " + " | ".join(_label(c) for c in columns) + " |",
             "|" + "|".join("---" for _ in columns) + "|"]
    lines += ["| " + " | ".join(format_value(c, v) for c, v in zip(columns, r)) + " |" for r in shown]
    if row_count > len(shown):
        lines += ["", f"Showing the first {len(shown)} of {row_count}; the full list is in the results table."]
    return "\n".join(lines)


def intro_text(template: str, params: dict[str, Any]) -> str:
    return GOLD[template].intro.format(**{k: params[k] for k in placeholder_names(GOLD[template].intro)})
