"""Schema description given to the LLM. Kept static + hand-annotated: it is part of
the cached system prompt, and business meaning matters more than raw DDL."""

SCHEMA_DESCRIPTION = """
Tables (PostgreSQL). All rows are already restricted to the current user's organization.

customers(id uuid PK, name text, email text, city text, country text, created_at timestamptz,
          phone text, contact_person text, tax_id text  -- GSTIN, address text, state text, postal_code text,
          payment_terms_days int)

products(id uuid PK, sku text, name text, category text  -- e.g. Electronics, Furniture, Stationery, Apparel,
         unit_price numeric(12,2)  -- sales price in INR, stock_quantity int  -- total over all stores,
         item_type text  -- one of 'Finished Good', 'Semi-Finished', 'Raw Material', 'Consumable',
         description text, hsn_code text, tax_rate numeric(5,2)  -- GST %, standard_cost numeric(12,2),
         reorder_level int, lead_time_days int, drawing_no text, is_active bool, created_at timestamptz,
         material_id uuid FK->materials.id  -- material grade, NULL = none)
  -- Called "items" in the app (Master > Inventory > Items).

orders(id uuid PK, customer_id uuid FK->customers.id,
       status text  -- one of Pending, Paid, Shipped, Cancelled,
       total_amount numeric(14,2)  -- INR, ordered_at timestamptz)

order_items(id uuid PK, order_id uuid FK->orders.id, product_id uuid FK->products.id,
            quantity int, unit_price numeric(12,2)  -- price at time of order)

org_users(id uuid, full_name text, email text,
          role text  -- one of SuperAdmin, Admin, Manager, User,
          created_at timestamptz, last_login_at timestamptz  -- NULL = never signed in)
  -- The people who log in to this ERP (staff accounts of this organization). Read-only view.

Sales flow (make-to-order): customer P.O. -> work order (production) -> sales invoice.
customer_pos(id uuid PK, number text  -- ours, e.g. CPO-00001, customer_id uuid FK->customers.id,
             customer_po_no text  -- the customer's own P.O. number, po_date date, delivery_date date,
             status text  -- one of Draft, Confirmed, Completed, Cancelled,
             approval_status text  -- Pending, Authorized, Rejected (authorizing a Draft confirms it),
             contract_review text  -- NULL (not done), Accepted, Accepted with Deviations, Not Accepted,
             risk_level text  -- NULL (not done), Low, Medium, High (risk analysis after the contract review),
             sub_total numeric, tax_total numeric, grand_total numeric  -- INR incl. GST, created_at timestamptz)
customer_po_lines(id uuid PK, customer_po_id uuid FK->customer_pos.id, line_no int, product_id uuid FK->products.id,
                  quantity int, rate numeric, tax_rate numeric, amount numeric  -- qty x rate, tax_amount numeric,
                  produced_qty int, invoiced_qty int, dispatched_qty int  -- on delivery challans and invoices)
work_orders(id uuid PK, number text  -- e.g. WO-00001, customer_po_id uuid FK->customer_pos.id  -- NULL = made for stock,
            customer_po_line_id uuid, product_id uuid FK->products.id  -- the item produced, quantity int,
            posting_date date, status text  -- Draft (planned), Submitted (= production completed), Cancelled,
            material_cost numeric, other_cost numeric  -- labour/overhead, total_cost numeric, unit_cost numeric)
work_order_materials(id uuid PK, work_order_id uuid FK->work_orders.id, product_id uuid FK->products.id,
                     quantity int, rate numeric, amount numeric)  -- raw materials consumed
sales_invoices(id uuid PK, number text  -- e.g. SI-00001, customer_id uuid FK->customers.id,
               customer_po_id uuid FK->customer_pos.id, invoice_date date, due_date date,
               status text  -- Draft, Submitted (= issued), Cancelled, billing_name text, billing_state text,
               invoice_type text  -- Domestic or Export, currency_code text  -- export only, e.g. USD,
               exchange_rate numeric  -- export only: INR per unit; every amount below is in INR,
               sub_total numeric, discount_total numeric, tax_total numeric, round_off numeric,
               grand_total numeric  -- INR incl. GST, cost_of_goods numeric, created_at timestamptz)
sales_invoice_lines(id uuid PK, sales_invoice_id uuid FK->sales_invoices.id, line_no int, product_id uuid FK->products.id,
                    quantity int, rate numeric, discount_percent numeric, amount numeric  -- taxable value,
                    tax_rate numeric, tax_amount numeric, total numeric, cost_rate numeric,
                    returned_qty int  -- sent back on credit notes (sales returns),
                    credited_amount numeric  -- taxable amount credited back on credit notes)
credit_notes(id uuid PK, number text  -- e.g. CN/001/2026-27,
             kind text  -- 'Sales Return' (goods came back into a store) or 'Rate Difference' (amount only),
             customer_id uuid FK->customers.id, note_date date, store_id uuid FK->stores.id  -- sales returns,
             reason text, status text  -- Draft, Submitted (= issued), Cancelled,
             sub_total numeric, tax_total numeric, grand_total numeric  -- INR credited to the customer incl. GST)
credit_note_lines(id uuid PK, credit_note_id uuid FK->credit_notes.id, line_no int, sales_invoice_id uuid FK->sales_invoices.id,
                  sales_invoice_line_id uuid FK->sales_invoice_lines.id, product_id uuid FK->products.id,
                  quantity int, rate numeric, tax_rate numeric, amount numeric, tax_amount numeric)
stores(id uuid PK, code text, name text, location text, is_default bool, is_active bool)  -- warehouses / stores
delivery_challans(id uuid PK, number text  -- e.g. DC/001/2026-27, customer_po_id uuid FK->customer_pos.id,
                  customer_id uuid FK->customers.id, store_id uuid FK->stores.id, challan_date date, vehicle_no text,
                  transporter text, status text  -- Draft, Submitted (= dispatched, stock out), Cancelled,
                  total_value numeric  -- INR at cost, no GST)  -- goods sent before (or without) the sales invoice
delivery_challan_lines(id uuid PK, delivery_challan_id uuid FK->delivery_challans.id, line_no int,
                       customer_po_line_id uuid FK->customer_po_lines.id, product_id uuid FK->products.id, quantity int,
                       cost_rate numeric, invoiced_qty int  -- still to invoice = quantity - invoiced_qty)
proforma_invoices(id uuid PK, number text  -- e.g. PI/001/2026-27, customer_po_id uuid FK->customer_pos.id,
                  customer_id uuid FK->customers.id, proforma_date date, valid_until date, payment_terms text,
                  status text  -- Draft, Submitted (= issued), Cancelled, sub_total numeric, tax_total numeric,
                  grand_total numeric, advance_percent numeric, advance_amount numeric  -- advance asked for, INR)
  -- A quotation-like bill for advance payment: no stock moves and it is not a sale; never add it to sales.
proforma_invoice_lines(id uuid PK, proforma_invoice_id uuid FK->proforma_invoices.id, line_no int,
                       customer_po_line_id uuid, product_id uuid FK->products.id, hsn_code text, quantity int,
                       rate numeric, tax_rate numeric, amount numeric, tax_amount numeric)

Purchasing: vendor -> purchase order -> goods received note (GRN) -> inspection -> purchase bill; debit notes.
vendors(id uuid PK, name text, contact_person text, email text, phone text, tax_id text  -- GSTIN, address text,
        city text, state text, postal_code text, country text, payment_terms_days int, notes text, created_at timestamptz)
  -- Suppliers. Bank details and PAN are not readable: never select * from vendors, name the columns.
purchase_orders(id uuid PK, number text  -- e.g. PO/001/2026-27, po_type text  -- Purchase or Subcontract,
                vendor_id uuid FK->vendors.id, po_date date, delivery_date date,
                status text  -- Pending (open), Completed (all received), Short Closed, Cancelled,
                approval_status text  -- Pending, Authorized, Rejected,
                sub_total numeric, tax_total numeric, grand_total numeric  -- INR incl. GST and charges, created_at timestamptz)
purchase_order_lines(id uuid PK, purchase_order_id uuid FK->purchase_orders.id, line_no int, product_id uuid FK->products.id,
                     quantity int, rate numeric, discount_percent numeric, tax_rate numeric, amount numeric, tax_amount numeric,
                     due_date date, received_qty int  -- on submitted GRNs; pending = quantity - received_qty)
goods_receipts(id uuid PK, number text  -- e.g. GRN/001/2026-27, purchase_order_id uuid FK->purchase_orders.id,
               vendor_id uuid FK->vendors.id, grn_date date, vendor_doc_no text  -- vendor's invoice / DC no.,
               status text  -- Draft, Submitted (= received), Cancelled,
               inspection_status text  -- Pending, Inspected, created_at timestamptz)
goods_receipt_lines(id uuid PK, goods_receipt_id uuid FK->goods_receipts.id, line_no int,
                    purchase_order_line_id uuid FK->purchase_order_lines.id, product_id uuid FK->products.id,
                    quantity int  -- received, accepted_qty int, rejected_qty int  -- after inspection,
                    rejection_reason text, billed_qty int, returned_qty int)
purchase_bills(id uuid PK, number text  -- e.g. PB/001/2026-27, vendor_id uuid FK->vendors.id, bill_date date,
               vendor_invoice_no text, vendor_invoice_date date, due_date date  -- payment due,
               status text  -- Draft, Submitted (= booked), Cancelled,
               sub_total numeric, tax_total numeric, grand_total numeric  -- INR incl. GST and charges, created_at timestamptz)
  -- The vendor's tax invoice for accepted GRN quantities; one bill can cover several GRNs.
purchase_bill_lines(id uuid PK, purchase_bill_id uuid FK->purchase_bills.id, line_no int,
                    goods_receipt_id uuid FK->goods_receipts.id, goods_receipt_line_id uuid FK->goods_receipt_lines.id,
                    product_id uuid FK->products.id, quantity int, rate numeric, discount_percent numeric, tax_rate numeric,
                    amount numeric, tax_amount numeric, debited_amount numeric  -- taken back by rate-difference debit notes)
debit_notes(id uuid PK, number text  -- e.g. DN/001/2026-27,
            kind text  -- 'Rejection' (rejected GRN quantity returned) or 'Rate Difference' (on a purchase bill),
            vendor_id uuid FK->vendors.id, note_date date, reason text, status text  -- Draft, Submitted (= issued), Cancelled,
            sub_total numeric, tax_total numeric, grand_total numeric  -- INR the vendor owes back)
debit_note_lines(id uuid PK, debit_note_id uuid FK->debit_notes.id, line_no int,
                 goods_receipt_line_id uuid  -- Rejection notes, purchase_bill_line_id uuid  -- Rate Difference notes,
                 product_id uuid FK->products.id, quantity int, rate numeric, tax_rate numeric, amount numeric, tax_amount numeric)
store_credit_notes(id uuid PK, number text  -- e.g. SCN/001/2026-27, goods_receipt_id uuid FK->goods_receipts.id,
                   vendor_id uuid FK->vendors.id, store_id uuid FK->stores.id, scn_date date,
                   status text  -- Draft, Submitted (= taken into stock), Cancelled, total_value numeric  -- INR, no GST)
  -- Where purchased stock goes in: accepted GRN quantity after inspection. Not a vendor credit or a debit note.
store_credit_note_lines(id uuid PK, store_credit_note_id uuid FK->store_credit_notes.id, line_no int,
                        goods_receipt_line_id uuid FK->goods_receipt_lines.id, product_id uuid FK->products.id,
                        quantity int, rate numeric  -- valuation per unit, amount numeric)

Engineering: material grades, processes, bills of materials (BOM).
materials(id uuid PK, code text  -- grade, e.g. EN8, SS304, name text, specification text  -- e.g. IS 1570,
          density numeric  -- g/cm3, is_active bool)  -- an item's grade: products.material_id -> materials.id
processes(id uuid PK, code text  -- e.g. TURN, MILL, HT, name text, kind text  -- In-house or Subcontract,
          hourly_rate numeric  -- INR per hour, description text, is_active bool)
boms(id uuid PK, product_id uuid FK->products.id  -- the item made, revision int,
     status text  -- Draft, Active (the one in use; at most one per item), Obsolete,
     output_quantity numeric  -- batch size the quantities are for, created_at timestamptz, activated_at timestamptz)
bom_lines(id uuid PK, bom_id uuid FK->boms.id, line_no int, product_id uuid FK->products.id  -- component,
          quantity numeric  -- per batch, scrap_percent numeric)
bom_operations(id uuid PK, bom_id uuid FK->boms.id, sequence int, process_id uuid FK->processes.id,
               setup_minutes numeric  -- per batch, cycle_minutes numeric  -- per unit)

Labour work (job work on the customer's own material; no stock moves): labour work order -> labour challan -> labour invoice.
labour_work_orders(id uuid PK, number text  -- e.g. LW/001/2026-27, customer_id uuid FK->customers.id,
                   received_date date, customer_dc_no text  -- the customer's delivery challan,
                   status text  -- Draft, Submitted (= material received), Completed (all returned), Cancelled,
                   created_at timestamptz)
labour_work_order_lines(id uuid PK, labour_work_order_id uuid FK->labour_work_orders.id, line_no int,
                        product_id uuid FK->products.id, process text  -- e.g. Machining, quantity int  -- received,
                        rate numeric  -- labour rate per unit, tax_rate numeric, sac_code text,
                        returned_qty int  -- still with us = quantity - returned_qty)
labour_challans(id uuid PK, number text  -- e.g. LDC/001/2026-27, labour_work_order_id uuid FK->labour_work_orders.id,
                customer_id uuid FK->customers.id, challan_date date, status text  -- Draft, Submitted (= returned), Cancelled)
labour_challan_lines(id uuid PK, labour_challan_id uuid FK->labour_challans.id, line_no int,
                     labour_work_order_line_id uuid, product_id uuid FK->products.id, quantity int, invoiced_qty int)
labour_invoices(id uuid PK, number text  -- e.g. LI/001/2026-27, labour_challan_id uuid FK->labour_challans.id,
                customer_id uuid FK->customers.id, invoice_date date, due_date date,
                status text  -- Draft, Submitted (= issued), Cancelled,
                sub_total numeric, tax_total numeric, grand_total numeric  -- INR incl. GST)
labour_invoice_lines(id uuid PK, labour_invoice_id uuid FK->labour_invoices.id, line_no int, product_id uuid FK->products.id,
                     process text, sac_code text, quantity int, rate numeric, tax_rate numeric, amount numeric,
                     tax_amount numeric, total numeric)

Users vs customers (important):
- "users", "staff", "employees", "team members", "accounts", "admins", "who can log in" -> org_users.
- "customers", "clients", "buyers" -> customers. Customers place orders; users operate the ERP.
- Never answer a question about users with customer data, or vice versa.
- Orders are not linked to users (there is no "created by"), so questions like "orders per user"
  can't be answered; say so instead of substituting customers.

Business rules:
- Revenue = SUM(orders.total_amount) excluding status 'Cancelled'.
- "Low stock" means stock_quantity < 10 (or below the item's reorder_level when asked about reorder).
- Invoiced sales = SUM(sales_invoices.grand_total) WHERE status = 'Submitted'. Drafts and cancelled invoices don't count.
- Open / pending P.O.s = customer_pos.status = 'Confirmed'. Pending quantity of a line = quantity - invoiced_qty.
- Production done = work_orders with status = 'Submitted'. Gross margin of an invoice = sub_total - discount_total - cost_of_goods.
- Orders (orders table) and customer P.O.s are different documents; say which one an answer is about.
- Purchase orders (to vendors) are not customer P.O.s (from customers). Open purchase orders = status 'Pending' and
  approval_status 'Authorized'. Purchases = SUM(purchase_orders.grand_total) excluding status 'Cancelled'.
- Billed purchases (vendor invoices) = SUM(purchase_bills.grand_total) WHERE status = 'Submitted'; bills due = Submitted
  bills by due_date. Debit notes count only when status = 'Submitted'; net purchases = bills - debit notes.
- Credit notes count only when status = 'Submitted'; net sales = invoiced sales - credit notes. Sales returns =
  credit_notes.kind 'Sales Return'. Goods taken into stock from purchases = Submitted store_credit_notes.
- Dispatched = Submitted delivery_challans; dispatched but not invoiced = their lines with invoiced_qty < quantity.
  Pending dispatch / to dispatch = customer_po_lines.quantity - dispatched_qty on customer_pos with status 'Confirmed'
  (draft or cancelled challans are not pending dispatches).
  Proforma invoices count only when Submitted and are never revenue; advance asked for = SUM(advance_amount).
- A BOM is an item's components and routing; "the BOM of X" = the boms row with status 'Active' for that item.
- Labour income = SUM(labour_invoices.grand_total) WHERE status = 'Submitted'. Customer material still with us =
  SUM(labour_work_order_lines.quantity - returned_qty) of labour work orders with status 'Submitted'.
""".strip()
