"""Step 1: questions to train on.

Templates cover every table the assistant may query; placeholders are filled with real values sampled from
your database (cities, customer and item names, categories, years), so the model learns your vocabulary.
Each question keeps the values it was filled with (`params`), so `synth` can build its correct SQL (gold.py).
`--paraphrases N` rewords each question N more ways, the way real users phrase things: by default with a model
on your own machine (Ollama), or `--paraphrase-with groq`. A rewording that drops or changes a name or number
is thrown away.

    python -m erp_ml.questions --per-template 10 --paraphrases 2       # Ollama must be running
    python -m erp_ml.questions --per-template 10                       # no LLM at all
"""
import argparse
import asyncio
import json
import random
import re
import string
from typing import Any
from uuid import UUID

from .common import DEMO_ORG, QUESTIONS, connect, norm_question, settings, write_jsonl

# (template id, text). The id keeps a template's variants together when splitting train/val, so validation
# measures questions of a *kind* the model never saw, not the same sentence with another city.
# A template id may appear several times with different wording; they share one gold query.
TEMPLATES: list[tuple[str, str]] = [
    # customers
    ("cust_count", "How many customers do we have?"),
    # other wordings of templates below (same id = same gold query)
    ("cust_count", "What's our total number of customers?"),
    ("cust_city", "How many clients do we have in {city}?"),
    ("cust_top_cities", "Top {n} cities by customer count"),
    ("cust_list_city", "Show me our customers from {city}."),
    ("cust_no_orders", "List customers without any orders."),
    ("prod_count", "How many products do we have?"),
    ("prod_category", "Count the {category} items."),
    ("prod_low_stock", "Which items are running low on stock?"),
    ("prod_reorder", "What do we need to reorder?"),
    ("prod_expensive", "Show the top {n} items by price."),
    ("prod_price", "How much does {product} cost?"),
    ("prod_price", "{product} price?"),
    ("ord_revenue", "How much revenue have we made?"),
    ("ord_revenue_year", "Total sales for {year}?"),
    ("ord_revenue_month", "Monthly revenue in {year}"),
    ("ord_status_one", "Count of {status} orders"),
    ("ord_top_customers", "Which {n} customers spend the most?"),
    ("ord_customer_total", "Total revenue from {customer}"),
    ("ord_customer_count", "Number of orders from {customer}"),
    ("oi_top_qty", "What are our {n} best-selling items?"),
    ("oi_item_sold", "Units sold of {product}"),
    ("usr_count", "How many staff accounts are there?"),
    ("usr_roles", "Break down our users by role."),
    ("po_open", "How many pending customer purchase orders do we have?"),
    ("po_pending_qty", "Which P.O. quantities are still pending?"),
    ("wo_count", "How many production orders are done?"),
    ("si_total", "How much have we invoiced?"),
    ("si_overdue", "Which invoices are overdue?"),
    ("cust_city", "How many customers are in {city}?"),
    ("cust_top_cities", "Which {n} cities have the most customers?"),
    ("cust_by_country", "Show the number of customers per country."),
    ("cust_new_year", "How many new customers joined in {year}?"),
    ("cust_list_city", "List the customers located in {city}."),
    ("cust_no_orders", "Which customers have never placed an order?"),
    ("cust_payment_terms", "Which customers have payment terms longer than 30 days?"),
    # items / products
    ("prod_count", "How many items are in the catalog?"),
    ("prod_category", "How many items are in the {category} category?"),
    ("prod_low_stock", "Show items with low stock."),
    ("prod_reorder", "Which items are below their reorder level?"),
    ("prod_expensive", "What are the {n} most expensive items?"),
    ("prod_stock_value", "What is the total stock value at sales price?"),
    ("prod_avg_price_cat", "What is the average price per category?"),
    ("prod_by_type", "How many items are there of each item type?"),
    ("prod_price", "What is the price of {product}?"),
    ("prod_inactive", "List the inactive items."),
    # orders
    ("ord_revenue", "What is our total revenue?"),
    ("ord_revenue_year", "What was the revenue in {year}?"),
    ("ord_revenue_month", "Show revenue by month for {year}."),
    ("ord_status", "How many orders are in each status?"),
    ("ord_status_one", "How many {status} orders are there?"),
    ("ord_avg_value", "What is the average order value?"),
    ("ord_top_customers", "Who are the top {n} customers by revenue?"),
    ("ord_customer_total", "How much has {customer} spent with us?"),
    ("ord_customer_count", "How many orders has {customer} placed?"),
    ("ord_city_revenue", "Which city brings in the most revenue?"),
    ("ord_largest", "What are the {n} largest orders?"),
    ("ord_recent", "Show the {n} most recent orders."),
    # order lines
    ("oi_top_qty", "Top {n} items by quantity sold"),
    ("oi_top_revenue", "Which {n} items earned the most revenue?"),
    ("oi_category_sales", "What are total sales per item category?"),
    ("oi_item_sold", "How many units of {product} have been sold?"),
    ("oi_never_sold", "Which items have never been sold?"),
    # users
    ("usr_count", "How many users can log in to the ERP?"),
    ("usr_roles", "How many users are there per role?"),
    ("usr_never_logged", "Which users have never signed in?"),
    ("usr_admins", "List the admins."),
    # customer P.O.s
    ("po_open", "How many customer P.O.s are open?"),
    ("po_status", "Count customer P.O.s by status."),
    ("po_value_customer", "What is the total value of confirmed P.O.s per customer?"),
    ("po_pending_qty", "Which P.O. lines still have quantity left to invoice?"),
    ("po_due", "Which confirmed P.O.s have a delivery date before today?"),
    # work orders
    ("wo_count", "How many work orders have been completed?"),
    ("wo_cost_item", "What is the average unit cost of production per item?"),
    ("wo_materials", "Which raw materials were consumed most in production?"),
    ("wo_for_stock", "How many work orders were made for stock rather than for a P.O.?"),
    # sales invoices
    ("si_total", "What is our total invoiced sales?"),
    ("si_month", "Show invoiced sales by month for {year}."),
    ("si_customer", "Which customers have the highest invoiced sales?"),
    ("si_margin", "What is the gross margin across submitted invoices?"),
    ("si_tax", "How much GST have we charged in total?"),
    ("si_overdue", "Which submitted invoices are past their due date?"),
    ("si_state", "Show invoiced sales per billing state."),
    # questions the model must answer without SQL / refuse
    ("meta_hello", "Hi, what can you help me with?"),
    ("meta_orders_per_user", "How many orders did each user create?"),
]

SAMPLES = {
    "city": "SELECT DISTINCT city AS v FROM customers WHERE city IS NOT NULL AND city <> ''",
    "category": "SELECT DISTINCT category AS v FROM products WHERE category IS NOT NULL AND category <> ''",
    "customer": "SELECT name AS v FROM customers ORDER BY random() LIMIT 40",
    "product": "SELECT name AS v FROM products ORDER BY random() LIMIT 40",
    "status": "SELECT DISTINCT status AS v FROM orders",
    "year": "SELECT DISTINCT extract(year FROM ordered_at)::int AS v FROM orders",
}


def placeholders(text: str) -> list[str]:
    return [f for _, f, _, _ in string.Formatter().parse(text) if f]


def fill(templates: list[tuple[str, str]], values: dict[str, list[Any]], per_template: int,
         rng: random.Random) -> list[dict[str, str]]:
    """Up to `per_template` distinct questions per template (templates without placeholders give one)."""
    out: list[dict[str, str]] = []
    for tid, text in templates:
        names = placeholders(text)
        if not names:
            out.append({"template": tid, "question": text, "params": {}})
            continue
        if any(n != "n" and not values.get(n) for n in names):
            continue  # e.g. no orders yet, so no years
        seen: set[str] = set()
        for _ in range(per_template * 4):
            if len(seen) >= per_template:
                break
            params = {n: rng.choice([3, 5, 10]) if n == "n" else rng.choice(values[n]) for n in names}
            q = text.format(**params)
            if q not in seen:
                seen.add(q)
                out.append({"template": tid, "question": q, "params": params})
    return out


async def sample_values(executor, org_id: UUID) -> dict[str, list[Any]]:
    values = {}
    for name, sql in SAMPLES.items():
        res = await executor.run(sql, org_id)
        values[name] = [r[0] for r in res.rows if r[0] not in (None, "")]
    return values


PARAPHRASE_PROMPT = (
    "Rewrite this question a business user asks an ERP assistant in {n} different natural ways "
    "(casual, short, or formal), in English. Each must still be a question or request, not an answer. "
    "Keep every name, number and time period exactly. "
    'Answer with JSON only: {{"questions": ["..."]}}\n\nQuestion: {q}'
)


def usable_rewording(original: str, question: str, params: dict[str, Any]) -> bool:
    """Small local models drift: a rewording is kept only if every filled-in value (city, item name, year, N) is
    still in it, it adds no number of its own (an invented answer: "Customer 86 has placed 25 orders"), and it
    stays in the original's script (no switch to Chinese)."""
    low = question.lower()
    if not all(str(v).lower() in low for v in params.values()):
        return False
    if set(re.findall(r"\d+", question)) - set(re.findall(r"\d+", original)):
        return False
    return question.isascii() or not original.isascii()


async def paraphrase(client, model: str, question: str, n: int) -> list[str]:
    resp = await client.chat.completions.create(
        model=model, temperature=0.9, max_completion_tokens=800,
        messages=[{"role": "user", "content": PARAPHRASE_PROMPT.format(n=n, q=question)}],
        response_format={"type": "json_object"})
    text = resp.choices[0].message.content or "{}"
    try:
        items = json.loads(re.sub(r"^```(?:json)?|```$", "", text.strip()))["questions"]
    except (json.JSONDecodeError, KeyError, TypeError):
        return []
    return [q.strip() for q in items if isinstance(q, str) and q.strip()][:n]


async def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--org-id", type=UUID, default=DEMO_ORG, help="organization whose data to sample")
    ap.add_argument("--per-template", type=int, default=6)
    ap.add_argument("--paraphrases", type=int, default=0, help="extra rewordings per question (0 = no LLM)")
    ap.add_argument("--paraphrase-with", choices=["local", "groq"], default="local",
                    help="local = Ollama / any OpenAI-compatible server at LOCAL_LLM_BASE_URL (default "
                         "http://localhost:11434/v1); groq = Groq's API")
    ap.add_argument("--paraphrase-model", default=None,
                    help="default: qwen2.5:1.5b (local) or openai/gpt-oss-20b (groq)")
    ap.add_argument("--seed", type=int, default=7)
    args = ap.parse_args()

    rng = random.Random(args.seed)
    executor = await connect()
    try:
        values = await sample_values(executor, args.org_id)
    finally:
        await executor.close()
    print("Sampled:", {k: len(v) for k, v in values.items()})
    questions = fill(TEMPLATES, values, args.per_template, rng)

    if args.paraphrases:
        import groq
        import openai

        s = settings()
        if args.paraphrase_with == "groq":
            client = groq.AsyncGroq(api_key=s.groq_api_key, max_retries=8)
            model = args.paraphrase_model or "openai/gpt-oss-20b"
        else:
            client = openai.AsyncOpenAI(base_url=s.local_llm_base_url or "http://localhost:11434/v1",
                                        api_key=s.local_llm_api_key or "local", timeout=300, max_retries=2)
            model = args.paraphrase_model or "qwen2.5:1.5b"
        sem = asyncio.Semaphore(2)
        dropped = 0

        async def one(item):
            nonlocal dropped
            async with sem:
                try:
                    found = await paraphrase(client, model, item["question"], args.paraphrases)
                except (groq.APIError, openai.APIError) as e:  # rate limit, server down: keep the original only
                    print(f"  rewording skipped ({type(e).__name__}): {item['question'][:60]}")
                    return []
                good = [q for q in found if usable_rewording(item["question"], q, item["params"])]
                dropped += len(found) - len(good)
                return [{**item, "question": q, "paraphrase": True} for q in good]

        print(f"Rewording {len(questions)} questions with {args.paraphrase_with}:{model} ...")
        extra = await asyncio.gather(*(one(q) for q in questions))
        questions += [q for group in extra for q in group]
        await client.close()
        print(f"  {sum(map(len, extra))} rewordings kept, {dropped} dropped (changed a name or number, or the language)")

    unique, seen = [], set()
    for q in questions:
        if norm_question(q["question"]) not in seen:
            seen.add(norm_question(q["question"]))
            unique.append(q)
    n = write_jsonl(QUESTIONS, unique)
    print(f"Wrote {n} questions from {len({q['template'] for q in unique})} templates to {QUESTIONS}")


if __name__ == "__main__":
    asyncio.run(main())
