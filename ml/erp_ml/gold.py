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
    # "places" / "locations" in a customer ERP = the cities customers are in
    "cust_city_count": Gold("SELECT COUNT(DISTINCT city) AS cities FROM customers WHERE city IS NOT NULL AND city <> ''",
                            "Cities your customers are in"),
    "cust_cities": Gold("SELECT city, COUNT(*) AS customers FROM customers WHERE city IS NOT NULL AND city <> '' "
                        "GROUP BY city ORDER BY customers DESC, city", "Customers per city"),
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
    # purchasing: vendors, purchase orders (open = Pending + Authorized), goods received
    "pur_vendor_count": Gold("SELECT COUNT(*) AS vendors FROM vendors", "Number of vendors"),
    "pur_vendor_list": Gold("SELECT name, city, phone, email FROM vendors ORDER BY name", "Here are your vendors"),
    "pur_vendor_city": Gold("SELECT name, phone, email FROM vendors WHERE city ILIKE {city} ORDER BY name",
                            "Vendors in {city}"),
    "pur_vendor_details": Gold("SELECT name, contact_person, phone, email, city, tax_id, payment_terms_days FROM vendors "
                               "WHERE name ILIKE {vendor}", "Details of {vendor}"),
    "pur_open": Gold("SELECT p.number, v.name AS vendor, p.po_date, p.delivery_date, p.grand_total FROM purchase_orders p "
                     "JOIN vendors v ON v.id = p.vendor_id WHERE p.status = 'Pending' AND p.approval_status = 'Authorized' "
                     "ORDER BY p.po_date, p.number", "Open purchase orders"),
    "pur_awaiting_approval": Gold("SELECT p.number, v.name AS vendor, p.po_date, p.grand_total FROM purchase_orders p "
                                  "JOIN vendors v ON v.id = p.vendor_id "
                                  "WHERE p.approval_status = 'Pending' AND p.status = 'Pending' ORDER BY p.po_date, p.number",
                                  "Purchase orders waiting for approval"),
    "pur_total_year": Gold("SELECT COALESCE(SUM(grand_total), 0) AS purchase_value FROM purchase_orders "
                           "WHERE status <> 'Cancelled' AND EXTRACT(YEAR FROM po_date) = {year}",
                           "Purchases in {year} (excluding cancelled orders)"),
    "pur_vendor_total": Gold("SELECT COALESCE(SUM(p.grand_total), 0) AS purchase_value FROM purchase_orders p "
                             "JOIN vendors v ON v.id = p.vendor_id WHERE v.name ILIKE {vendor} AND p.status <> 'Cancelled'",
                             "Purchases from {vendor}"),
    "pur_top_vendors": Gold("SELECT v.name AS vendor, SUM(p.grand_total) AS purchase_value FROM purchase_orders p "
                            "JOIN vendors v ON v.id = p.vendor_id WHERE p.status <> 'Cancelled' "
                            "GROUP BY v.id, v.name ORDER BY purchase_value DESC LIMIT {n}", "Top {n} vendors by purchase value"),
    "pur_to_receive": Gold("SELECT p.number, v.name AS vendor, i.name AS item, l.quantity, l.received_qty, "
                           "l.quantity - l.received_qty AS pending_qty FROM purchase_order_lines l "
                           "JOIN purchase_orders p ON p.id = l.purchase_order_id JOIN vendors v ON v.id = p.vendor_id "
                           "JOIN products i ON i.id = l.product_id WHERE p.status = 'Pending' "
                           "AND p.approval_status = 'Authorized' AND l.quantity > l.received_qty ORDER BY p.number, l.line_no",
                           "Purchase order lines still to be received"),
    "grn_to_inspect": Gold("SELECT g.number, v.name AS vendor, g.grn_date FROM goods_receipts g "
                           "JOIN vendors v ON v.id = g.vendor_id WHERE g.status = 'Submitted' "
                           "AND g.inspection_status = 'Pending' ORDER BY g.grn_date, g.number",
                           "Goods received waiting for inspection"),
    "grn_rejected": Gold("SELECT g.number, i.name AS item, l.rejected_qty, l.rejection_reason FROM goods_receipt_lines l "
                         "JOIN goods_receipts g ON g.id = l.goods_receipt_id JOIN products i ON i.id = l.product_id "
                         "WHERE g.status = 'Submitted' AND l.rejected_qty > 0 ORDER BY g.grn_date DESC, g.number",
                         "Goods rejected at inspection"),
    # purchase bills (vendor invoices) and debit notes: only Submitted ones count
    "bill_total": Gold("SELECT COALESCE(SUM(grand_total), 0) AS billed FROM purchase_bills WHERE status = 'Submitted'",
                       "Total of purchase bills booked"),
    "bill_total_year": Gold("SELECT COALESCE(SUM(grand_total), 0) AS billed FROM purchase_bills "
                            "WHERE status = 'Submitted' AND EXTRACT(YEAR FROM bill_date) = {year}",
                            "Purchase bills booked in {year}"),
    "bill_vendor_total": Gold("SELECT COALESCE(SUM(b.grand_total), 0) AS billed FROM purchase_bills b "
                              "JOIN vendors v ON v.id = b.vendor_id WHERE v.name ILIKE {vendor} AND b.status = 'Submitted'",
                              "Bills from {vendor}"),
    "bill_recent": Gold("SELECT b.number, v.name AS vendor, b.vendor_invoice_no, b.bill_date, b.grand_total "
                        "FROM purchase_bills b JOIN vendors v ON v.id = b.vendor_id WHERE b.status = 'Submitted' "
                        "ORDER BY b.bill_date DESC, b.number DESC LIMIT {n}", "Latest {n} purchase bills"),
    "bill_due": Gold("SELECT b.number, v.name AS vendor, b.vendor_invoice_no, b.due_date, b.grand_total "
                     "FROM purchase_bills b JOIN vendors v ON v.id = b.vendor_id WHERE b.status = 'Submitted' "
                     "AND b.due_date >= CURRENT_DATE ORDER BY b.due_date, b.number", "Purchase bills falling due"),
    "bill_top_vendors": Gold("SELECT v.name AS vendor, SUM(b.grand_total) AS billed FROM purchase_bills b "
                             "JOIN vendors v ON v.id = b.vendor_id WHERE b.status = 'Submitted' "
                             "GROUP BY v.id, v.name ORDER BY billed DESC LIMIT {n}", "Top {n} vendors by bills"),
    "grn_to_bill": Gold("SELECT g.number, v.name AS vendor, i.name AS item, l.accepted_qty - l.billed_qty AS unbilled_qty "
                        "FROM goods_receipt_lines l JOIN goods_receipts g ON g.id = l.goods_receipt_id "
                        "JOIN vendors v ON v.id = g.vendor_id JOIN products i ON i.id = l.product_id "
                        "WHERE g.status = 'Submitted' AND g.inspection_status = 'Inspected' "
                        "AND l.accepted_qty > l.billed_qty ORDER BY g.grn_date, g.number", "Accepted goods not yet billed"),
    "dn_total": Gold("SELECT COALESCE(SUM(grand_total), 0) AS debited FROM debit_notes WHERE status = 'Submitted'",
                     "Total of debit notes issued"),
    "dn_list": Gold("SELECT d.number, d.kind, v.name AS vendor, d.note_date, d.grand_total FROM debit_notes d "
                    "JOIN vendors v ON v.id = d.vendor_id WHERE d.status = 'Submitted' "
                    "ORDER BY d.note_date DESC, d.number DESC", "Debit notes issued"),
    "dn_vendor": Gold("SELECT d.number, d.kind, d.note_date, d.reason, d.grand_total FROM debit_notes d "
                      "JOIN vendors v ON v.id = d.vendor_id WHERE v.name ILIKE {vendor} AND d.status = 'Submitted' "
                      "ORDER BY d.note_date DESC", "Debit notes to {vendor}"),
    "dn_returned": Gold("SELECT d.number, v.name AS vendor, i.name AS item, l.quantity FROM debit_note_lines l "
                        "JOIN debit_notes d ON d.id = l.debit_note_id JOIN vendors v ON v.id = d.vendor_id "
                        "JOIN products i ON i.id = l.product_id WHERE d.kind = 'Rejection' AND d.status = 'Submitted' "
                        "ORDER BY d.note_date DESC, d.number", "Rejected material returned to vendors"),
    "dn_rate_diff": Gold("SELECT COALESCE(SUM(grand_total), 0) AS debited FROM debit_notes "
                         "WHERE kind = 'Rate Difference' AND status = 'Submitted'", "Rate-difference debit notes"),
    "pur_net": Gold("SELECT b.billed, d.debited, b.billed - d.debited AS net_purchases "
                    "FROM (SELECT COALESCE(SUM(grand_total), 0) AS billed FROM purchase_bills WHERE status = 'Submitted') b "
                    "CROSS JOIN (SELECT COALESCE(SUM(grand_total), 0) AS debited FROM debit_notes WHERE status = 'Submitted') d",
                    "Net purchases (bills less debit notes)"),
    # credit notes to customers (Sales Return / Rate Difference), only Submitted ones count
    "cn_total": Gold("SELECT COALESCE(SUM(grand_total), 0) AS credited FROM credit_notes WHERE status = 'Submitted'",
                     "Total of credit notes issued"),
    "cn_total_year": Gold("SELECT COALESCE(SUM(grand_total), 0) AS credited FROM credit_notes "
                          "WHERE status = 'Submitted' AND EXTRACT(YEAR FROM note_date) = {year}", "Credit notes in {year}"),
    "cn_list": Gold("SELECT n.number, n.kind, c.name AS customer, n.note_date, n.grand_total FROM credit_notes n "
                    "JOIN customers c ON c.id = n.customer_id WHERE n.status = 'Submitted' "
                    "ORDER BY n.note_date DESC, n.number DESC", "Credit notes issued"),
    "cn_customer": Gold("SELECT n.number, n.kind, n.note_date, n.reason, n.grand_total FROM credit_notes n "
                        "JOIN customers c ON c.id = n.customer_id WHERE c.name ILIKE {customer} AND n.status = 'Submitted' "
                        "ORDER BY n.note_date DESC", "Credit notes to {customer}"),
    "cn_returns": Gold("SELECT n.number, c.name AS customer, i.name AS item, l.quantity FROM credit_note_lines l "
                       "JOIN credit_notes n ON n.id = l.credit_note_id JOIN customers c ON c.id = n.customer_id "
                       "JOIN products i ON i.id = l.product_id WHERE n.kind = 'Sales Return' AND n.status = 'Submitted' "
                       "ORDER BY n.note_date DESC, n.number", "Goods returned by customers"),
    "cn_top_returned": Gold("SELECT i.name AS item, SUM(l.quantity) AS returned_qty FROM credit_note_lines l "
                            "JOIN credit_notes n ON n.id = l.credit_note_id JOIN products i ON i.id = l.product_id "
                            "WHERE n.kind = 'Sales Return' AND n.status = 'Submitted' GROUP BY i.id, i.name "
                            "ORDER BY returned_qty DESC LIMIT {n}", "Top {n} returned items"),
    "net_sales": Gold("SELECT s.invoiced, n.credited, s.invoiced - n.credited AS net_sales "
                      "FROM (SELECT COALESCE(SUM(grand_total), 0) AS invoiced FROM sales_invoices WHERE status = 'Submitted') s "
                      "CROSS JOIN (SELECT COALESCE(SUM(grand_total), 0) AS credited FROM credit_notes WHERE status = 'Submitted') n",
                      "Net sales (invoices less credit notes)"),
    # delivery challans (dispatch from a customer P.O.) and proforma invoices (advance bills, never revenue)
    "dc_recent": Gold("SELECT d.number, c.name AS customer, d.challan_date, d.vehicle_no, d.total_value "
                      "FROM delivery_challans d JOIN customers c ON c.id = d.customer_id WHERE d.status = 'Submitted' "
                      "ORDER BY d.challan_date DESC, d.number DESC LIMIT {n}", "Latest {n} delivery challans"),
    "dc_year": Gold("SELECT COUNT(*) AS challans, COALESCE(SUM(total_value), 0) AS dispatched_value FROM delivery_challans "
                    "WHERE status = 'Submitted' AND EXTRACT(YEAR FROM challan_date) = {year}", "Dispatches in {year}"),
    "dc_customer": Gold("SELECT d.number, d.challan_date, d.vehicle_no, d.total_value FROM delivery_challans d "
                        "JOIN customers c ON c.id = d.customer_id WHERE c.name ILIKE {customer} AND d.status = 'Submitted' "
                        "ORDER BY d.challan_date DESC", "Delivery challans to {customer}"),
    "dc_to_invoice": Gold("SELECT d.number, c.name AS customer, i.name AS item, l.quantity - l.invoiced_qty AS uninvoiced_qty "
                          "FROM delivery_challan_lines l JOIN delivery_challans d ON d.id = l.delivery_challan_id "
                          "JOIN customers c ON c.id = d.customer_id JOIN products i ON i.id = l.product_id "
                          "WHERE d.status = 'Submitted' AND l.invoiced_qty < l.quantity ORDER BY d.challan_date, d.number",
                          "Dispatched but not yet invoiced"),
    "dc_top_items": Gold("SELECT i.name AS item, SUM(l.quantity) AS dispatched_qty FROM delivery_challan_lines l "
                         "JOIN delivery_challans d ON d.id = l.delivery_challan_id JOIN products i ON i.id = l.product_id "
                         "WHERE d.status = 'Submitted' GROUP BY i.id, i.name ORDER BY dispatched_qty DESC LIMIT {n}",
                         "Top {n} items dispatched"),
    "po_to_dispatch": Gold("SELECT p.number, c.name AS customer, i.name AS item, l.quantity - l.dispatched_qty AS to_dispatch "
                           "FROM customer_po_lines l JOIN customer_pos p ON p.id = l.customer_po_id "
                           "JOIN customers c ON c.id = p.customer_id JOIN products i ON i.id = l.product_id "
                           "WHERE p.status = 'Confirmed' AND l.dispatched_qty < l.quantity ORDER BY p.number, l.line_no",
                           "Customer P.O. quantities still to dispatch"),
    "pi_list": Gold("SELECT f.number, c.name AS customer, f.proforma_date, f.grand_total, f.advance_amount "
                    "FROM proforma_invoices f JOIN customers c ON c.id = f.customer_id WHERE f.status = 'Submitted' "
                    "ORDER BY f.proforma_date DESC, f.number DESC", "Proforma invoices issued"),
    "pi_customer": Gold("SELECT f.number, f.proforma_date, f.valid_until, f.grand_total, f.advance_amount "
                        "FROM proforma_invoices f JOIN customers c ON c.id = f.customer_id "
                        "WHERE c.name ILIKE {customer} AND f.status = 'Submitted' ORDER BY f.proforma_date DESC",
                        "Proforma invoices to {customer}"),
    "pi_advance": Gold("SELECT COALESCE(SUM(advance_amount), 0) AS advance_amount FROM proforma_invoices "
                       "WHERE status = 'Submitted'", "Advance asked for on proforma invoices"),
    "pi_valid": Gold("SELECT f.number, c.name AS customer, f.valid_until, f.grand_total FROM proforma_invoices f "
                     "JOIN customers c ON c.id = f.customer_id WHERE f.status = 'Submitted' AND f.valid_until >= CURRENT_DATE "
                     "ORDER BY f.valid_until", "Proforma invoices still valid"),
    "pi_year": Gold("SELECT COUNT(*) AS proformas, COALESCE(SUM(grand_total), 0) AS proforma_value FROM proforma_invoices "
                    "WHERE status = 'Submitted' AND EXTRACT(YEAR FROM proforma_date) = {year}", "Proforma invoices in {year}"),
    # store credit notes: accepted purchases taken into a store; stores
    "scn_recent": Gold("SELECT s.number, v.name AS vendor, st.name AS store, s.scn_date, s.total_value FROM store_credit_notes s "
                       "JOIN vendors v ON v.id = s.vendor_id JOIN stores st ON st.id = s.store_id WHERE s.status = 'Submitted' "
                       "ORDER BY s.scn_date DESC, s.number DESC LIMIT {n}", "Latest {n} store credit notes"),
    "scn_value_year": Gold("SELECT COALESCE(SUM(total_value), 0) AS stock_in_value FROM store_credit_notes "
                           "WHERE status = 'Submitted' AND EXTRACT(YEAR FROM scn_date) = {year}",
                           "Purchased stock taken in during {year}"),
    "scn_vendor": Gold("SELECT s.number, s.scn_date, s.total_value FROM store_credit_notes s JOIN vendors v ON v.id = s.vendor_id "
                       "WHERE v.name ILIKE {vendor} AND s.status = 'Submitted' ORDER BY s.scn_date DESC",
                       "Store credit notes for {vendor}"),
    "scn_by_store": Gold("SELECT st.name AS store, COUNT(*) AS notes, SUM(s.total_value) AS stock_in_value "
                         "FROM store_credit_notes s JOIN stores st ON st.id = s.store_id WHERE s.status = 'Submitted' "
                         "GROUP BY st.id, st.name ORDER BY stock_in_value DESC", "Purchased stock taken in per store"),
    "grn_to_stock": Gold("SELECT g.number, v.name AS vendor, i.name AS item, l.accepted_qty - l.credited_qty AS pending_qty "
                         "FROM goods_receipt_lines l JOIN goods_receipts g ON g.id = l.goods_receipt_id "
                         "JOIN vendors v ON v.id = g.vendor_id JOIN products i ON i.id = l.product_id "
                         "WHERE g.status = 'Submitted' AND g.inspection_status = 'Inspected' "
                         "AND l.accepted_qty > l.credited_qty ORDER BY g.grn_date, g.number",
                         "Accepted goods not yet taken into stock"),
    "store_list": Gold("SELECT code, name, location, is_default FROM stores WHERE is_active ORDER BY code", "Your stores"),
    # engineering: bills of materials (the item's Active revision), processes, material grades
    "bom_count": Gold("SELECT COUNT(*) AS items_with_bom FROM boms WHERE status = 'Active'", "Items with an active BOM"),
    "bom_item": Gold("SELECT c.sku, c.name AS component, l.quantity, l.scrap_percent, b.output_quantity AS per_batch "
                     "FROM boms b JOIN products p ON p.id = b.product_id JOIN bom_lines l ON l.bom_id = b.id "
                     "JOIN products c ON c.id = l.product_id WHERE b.status = 'Active' AND p.name ILIKE {product} "
                     "ORDER BY l.line_no", "Bill of materials of {product}"),
    "bom_where_used": Gold("SELECT p.sku, p.name AS used_in, l.quantity FROM bom_lines l JOIN boms b ON b.id = l.bom_id "
                           "JOIN products p ON p.id = b.product_id JOIN products c ON c.id = l.product_id "
                           "WHERE b.status = 'Active' AND c.name ILIKE {product} ORDER BY p.name",
                           "Items whose BOM uses {product}"),
    "bom_routing": Gold("SELECT o.sequence, r.code, r.name AS process, r.kind, o.setup_minutes, o.cycle_minutes "
                        "FROM boms b JOIN products p ON p.id = b.product_id JOIN bom_operations o ON o.bom_id = b.id "
                        "JOIN processes r ON r.id = o.process_id WHERE b.status = 'Active' AND p.name ILIKE {product} "
                        "ORDER BY o.sequence", "Routing of {product}"),
    "bom_missing": Gold("SELECT p.sku, p.name, p.item_type FROM products p "
                        "WHERE p.item_type IN ('Finished Good', 'Semi-Finished') AND p.is_active "
                        "AND NOT EXISTS (SELECT 1 FROM boms b WHERE b.product_id = p.id AND b.status = 'Active') "
                        "ORDER BY p.name", "Finished and semi-finished items without an active BOM"),
    "bom_drafts": Gold("SELECT p.sku, p.name, b.revision, b.created_at::date AS created_on FROM boms b "
                       "JOIN products p ON p.id = b.product_id WHERE b.status = 'Draft' ORDER BY p.name",
                       "Draft BOMs not yet activated"),
    "proc_list": Gold("SELECT code, name, kind, hourly_rate FROM processes WHERE is_active ORDER BY code",
                      "Your processes"),
    "mat_list": Gold("SELECT code, name, specification, density FROM materials WHERE is_active ORDER BY code",
                     "Your material grades"),
    # labour work (job work on customer material): orders -> challans -> invoices (Submitted = issued)
    "lab_open": Gold("SELECT w.number, c.name AS customer, w.received_date, w.customer_dc_no FROM labour_work_orders w "
                     "JOIN customers c ON c.id = w.customer_id WHERE w.status = 'Submitted' ORDER BY w.received_date, w.number",
                     "Labour work orders with material still with us"),
    "lab_material": Gold("SELECT c.name AS customer, i.name AS item, l.process, SUM(l.quantity - l.returned_qty) AS with_us "
                         "FROM labour_work_order_lines l JOIN labour_work_orders w ON w.id = l.labour_work_order_id "
                         "JOIN customers c ON c.id = w.customer_id JOIN products i ON i.id = l.product_id "
                         "WHERE w.status = 'Submitted' AND l.quantity > l.returned_qty "
                         "GROUP BY c.name, i.name, l.process ORDER BY c.name, i.name", "Customer material still with us"),
    "lab_income": Gold("SELECT COALESCE(SUM(grand_total), 0) AS labour_amount FROM labour_invoices WHERE status = 'Submitted'",
                       "Total labour work invoiced"),
    "lab_income_year": Gold("SELECT COALESCE(SUM(grand_total), 0) AS labour_amount FROM labour_invoices "
                            "WHERE status = 'Submitted' AND EXTRACT(YEAR FROM invoice_date) = {year}",
                            "Labour work invoiced in {year}"),
    "lab_customer": Gold("SELECT w.number, w.received_date, w.status FROM labour_work_orders w "
                         "JOIN customers c ON c.id = w.customer_id WHERE c.name ILIKE {customer} "
                         "ORDER BY w.received_date DESC, w.number DESC", "Labour work orders of {customer}"),
    "lab_to_invoice": Gold("SELECT ch.number, c.name AS customer, ch.challan_date FROM labour_challans ch "
                           "JOIN customers c ON c.id = ch.customer_id WHERE ch.status = 'Submitted' AND EXISTS "
                           "(SELECT 1 FROM labour_challan_lines l WHERE l.labour_challan_id = ch.id AND l.invoiced_qty < l.quantity) "
                           "ORDER BY ch.challan_date, ch.number", "Labour challans still to be invoiced"),
}

# Questions the assistant answers without SQL (the system prompt says so); the exact reply to learn.
NO_SQL: dict[str, str] = {
    "meta_hello": (
        "I answer questions about your ERP data: customers, items and stock, orders and revenue, customer P.O.s, "
        "work orders, delivery challans, proforma invoices, sales invoices and credit notes, vendors, purchase orders, store credit notes, bills and debit "
        "notes, stores, bills of materials and labour work. For example: \"Who are the top 5 customers by revenue?\", "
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
_MONEY = re.compile(r"revenue|amount|price|value|sales|spent|cost|margin|gst|tax|grand_total|sub_total|hourly_rate"
                    r"|billed|debited|credited|purchases|invoiced|dispatched_value|advance_amount", re.I)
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
