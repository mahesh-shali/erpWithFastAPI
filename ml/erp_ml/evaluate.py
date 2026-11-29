"""Step 6: did fine-tuning help? Execution accuracy on the validation questions.

Runs each held-out question through the real agent with a local model (Ollama) and compares the rows its
SQL returned with the expected rows (from the gold SQL). Run it for the base model and your fine-tuned one:

    python -m erp_ml.evaluate --model qwen2.5:1.5b --model erp-sql
"""
import argparse
import asyncio
import json
import time
from collections import Counter
from decimal import Decimal
from typing import Any
from uuid import UUID

from .common import DEMO_ORG, OUTPUTS, VAL, connect, read_jsonl, settings


def _cell(v: Any) -> Any:
    if isinstance(v, (int, float, Decimal)) and not isinstance(v, bool):  # 999 == 999.0 == Decimal("999.00")
        return round(float(v), 2)
    if isinstance(v, str):
        return v.strip().lower()
    return v


def same_result(expected: list[list[Any]], got: list[list[Any]]) -> bool:
    """Same rows regardless of row order, column order and column names (aliases differ between models)."""
    def rows(rs):
        return Counter(tuple(sorted(map(repr, map(_cell, r)))) for r in rs)
    return rows(expected) == rows(got)


def covers_result(expected: list[list[Any]], got: list[list[Any]]) -> bool:
    """The same rows, each holding at least the teacher's values: extra columns are fine.

    "The 3 most expensive items" answered with (sku, name, price) instead of (name, price) is the same answer
    to a user, but `same_result` scores it wrong. Row order is ignored; every expected row must be matched by
    a distinct returned row whose values include all of the expected ones.
    """
    if len(expected) != len(got):
        return False
    cells = [Counter(map(repr, map(_cell, r))) for r in got]
    unused = list(range(len(got)))
    for row in expected:
        need = Counter(map(repr, map(_cell, row)))
        match = next((i for i in unused if not need - cells[i]), None)  # need ⊆ got row
        if match is None:
            return False
        unused.remove(match)
    return True


async def score(model: str, examples: list[dict], org_id: UUID, base_url: str) -> dict:
    import openai
    from app.agent import NL2SQLAgent
    from app.sql_guard import ALLOWED_TABLES

    s = settings()
    client = openai.AsyncOpenAI(base_url=base_url, api_key=s.local_llm_api_key or "local", max_retries=0,
                                timeout=s.local_llm_timeout_seconds)
    executor = await connect()
    agent = NL2SQLAgent(client, executor, model=model, max_tokens=s.local_llm_max_tokens, max_steps=s.agent_max_steps,
                        concurrency=1, token_param="max_tokens", text_tool_calls=True)
    results = []
    try:
        for i, ex in enumerate(examples, 1):
            started = time.perf_counter()
            try:
                res = await agent.ask(ex["question"], org_id, None, ALLOWED_TABLES)
                expected = ex["expected"]
                if expected["sql"]:
                    ok, exact = covers_result(expected["rows"], res.rows), same_result(expected["rows"], res.rows)
                else:  # the teacher answered without SQL (not a data question)
                    ok = exact = not res.sql
                results.append({"question": ex["question"], "correct": ok, "exact": exact, "sql": res.sql,
                                "answer": res.answer, "ran_sql": bool(res.sql), "steps": res.steps,
                                "rows": res.rows[:20], "expected_rows": expected["rows"][:20]})
            except Exception as e:
                results.append({"question": ex["question"], "correct": False, "error": f"{type(e).__name__}: {e}"})
            results[-1]["seconds"] = round(time.perf_counter() - started, 1)
            print(f"  [{model}] {i}/{len(examples)} {'OK ' if results[-1]['correct'] else 'BAD'} "
                  f"{results[-1]['seconds']:>5}s  {ex['question'][:70]}")
    finally:
        await executor.close()
        await client.close()
    n = len(results) or 1
    return {
        "model": model,
        "execution_accuracy": round(sum(r["correct"] for r in results) / n, 3),   # covers_result
        "exact_match": round(sum(r.get("exact", False) for r in results) / n, 3),  # same_result
        "ran_sql": round(sum(r.get("ran_sql", False) for r in results) / n, 3),
        "errors": sum("error" in r for r in results),
        "avg_seconds": round(sum(r["seconds"] for r in results) / n, 1),
        "results": results,
    }


async def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--model", action="append", required=True, help="Ollama model; repeat to compare")
    ap.add_argument("--org-id", type=UUID, default=DEMO_ORG)
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--base-url", default=None, help="default LOCAL_LLM_BASE_URL or http://localhost:11434/v1")
    args = ap.parse_args()

    examples = read_jsonl(VAL)
    if not examples:
        raise SystemExit(f"No validation set: run `python -m erp_ml.dataset` first ({VAL}).")
    if args.limit:
        examples = examples[:args.limit]
    base_url = args.base_url or settings().local_llm_base_url or "http://localhost:11434/v1"

    reports = [await score(m, examples, args.org_id, base_url) for m in args.model]
    OUTPUTS.mkdir(parents=True, exist_ok=True)
    out = OUTPUTS / "evaluation.json"
    out.write_text(json.dumps(reports, indent=2, default=str), encoding="utf-8")
    print(f"\n{'model':<24}{'exec. accuracy':>16}{'ran SQL':>10}{'errors':>8}{'avg s':>8}")
    for r in reports:
        print(f"{r['model']:<24}{r['execution_accuracy']:>16.1%}{r['ran_sql']:>10.0%}{r['errors']:>8}"
              f"{r['avg_seconds']:>8}")
    print(f"Details per question: {out}")


if __name__ == "__main__":
    asyncio.run(main())
