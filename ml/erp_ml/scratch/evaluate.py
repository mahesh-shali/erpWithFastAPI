"""How good is erp-tiny?

- data questions: exact SQL (same query as the answer key) and execution accuracy (its SQL passes the chat's SQL
  guard and returns the same rows on your database);
- maths: the expression it writes has the same value as the right one;
- small talk / off-topic: it replies in text (off-topic and help: with exactly the right reply);
- English: a few conversation samples to read, sampled the way the server does.

    python -m erp_ml.scratch.evaluate                 # held-out wordings (data/scratch/val.jsonl)
    python -m erp_ml.scratch.evaluate --lora-val      # the LoRA's held-out questions (data/val.jsonl), vs erp-sql
    python -m erp_ml.scratch.evaluate --no-db         # no execution accuracy
"""
import argparse
import asyncio
import json
from collections import Counter
from uuid import UUID

from ..common import DEMO_ORG, VAL, connect, read_jsonl
from ..evaluate import covers_result
from . import MODEL_DIR, VAL_PATH
from .data import CHAT, OFF_TOPIC
from .generate import ScratchModel
from .train import is_right

ENGLISH = ["Hi! How was your day?", "Can you tell me a short story about a cat?", "I'm feeling a bit tired today.",
           "What do you like to do on weekends?", "Thank you for your help earlier!"]


def from_lora_val(rows: list[dict]) -> list[dict]:
    out = []
    for r in rows:
        sqls = r["expected"]["sql"]
        out.append({"template": r["template"], "question": r["question"],
                    "sql": sqls[-1] if sqls else "", "reply": "" if sqls else r["messages"][-1]["content"],
                    "expected_rows": r["expected"]["rows"]})
    return out


async def execution(examples: list[dict], preds: list, org_id: UUID) -> list[bool]:
    from app.db import QueryError
    from app.sql_guard import ALLOWED_TABLES, SqlRejected, validate_sql

    executor = await connect()
    results: list[bool] = []
    try:
        for ex, p in zip(examples, preds):
            if not ex.get("sql"):
                results.append(is_right(ex, p))
                continue
            if p.kind != "sql":
                results.append(False)
                continue
            try:
                got = await executor.run(validate_sql(p.sql, 500, ALLOWED_TABLES), org_id)
            except (SqlRejected, QueryError):
                results.append(False)
                continue
            expected = ex.get("expected_rows")
            if expected is None:
                expected = (await executor.run(validate_sql(ex["sql"], 500, ALLOWED_TABLES), org_id)).rows
            results.append(covers_result(json.loads(json.dumps(expected, default=str)),
                                         json.loads(json.dumps(got.rows, default=str))))
    finally:
        await executor.close()
    return results


def share(pairs: list[tuple[dict, bool]]) -> str:
    return f"{sum(ok for _, ok in pairs)}/{len(pairs)}" if pairs else "-"


async def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--lora-val", action="store_true", help="evaluate on data/val.jsonl instead")
    ap.add_argument("--no-db", action="store_true")
    ap.add_argument("--org-id", type=UUID, default=DEMO_ORG)
    ap.add_argument("--device", default=None)
    args = ap.parse_args()

    examples = from_lora_val(read_jsonl(VAL)) if args.lora_val else read_jsonl(VAL_PATH)
    if not examples:
        raise SystemExit("Nothing to evaluate: run `python -m erp_ml.scratch.data` (or `erp_ml.dataset`) first.")
    model = ScratchModel(device=args.device)
    preds = model.predict([ex["question"] for ex in examples])
    exact = [is_right(ex, p) for ex, p in zip(examples, preds)]
    score = exact if args.no_db else await execution(examples, preds, args.org_id)
    english = model.predict(ENGLISH, temperature=0.7)
    with_history = [(ex, is_right(ex, p)) for ex, p in zip(
        examples, model.predict([ex["question"] for ex in examples], [ex.get("history") or [] for ex in examples]))
        if ex.get("history")]

    n = len(examples)
    sql = [(ex, ok) for ex, ok in zip(examples, score) if ex.get("sql")]
    calc = [(ex, ok) for ex, ok in zip(examples, score) if ex.get("calc")]
    off = [(ex, ok) for ex, ok in zip(examples, score) if ex["template"] == OFF_TOPIC]
    talk = [(ex, ok) for ex, ok in zip(examples, score) if ex["template"] in CHAT]
    rel = [(ex, ok) for ex, ok in sql if "CURRENT_DATE)" in ex["sql"] and "EXTRACT(YEAR FROM CURRENT_DATE" in ex["sql"]]
    report = {
        "set": "lora-val" if args.lora_val else "scratch-val", "examples": n,
        "sql_exact": round(sum(e for e, ex in zip(exact, examples) if ex.get("sql")) / max(1, len(sql)), 3),
        "sql_execution_accuracy": None if args.no_db else round(sum(ok for _, ok in sql) / max(1, len(sql)), 3),
        "maths": share(calc), "off_topic_declined": share(off), "small_talk": share(talk),
        "invalid_output": sum(p.kind == "invalid" for p in preds),
        "english_samples": [{"q": q, "a": p.text or f"<{p.kind}>"} for q, p in zip(ENGLISH, english)],
        "results": [{"template": ex["template"], "question": ex["question"], "expected": ex.get("sql") or
                     ex.get("calc") or ex.get("reply"), "kind": p.kind, "sql": p.sql, "intro": p.intro,
                     "expr": p.expr, "text": p.text, "confidence": p.confidence, "exact": e, "correct": c}
                    for ex, p, e, c in zip(examples, preds, exact, score)],
    }
    out = MODEL_DIR / f"evaluation-{report['set']}.json"
    out.write_text(json.dumps(report, indent=2, default=str), encoding="utf-8")

    misses = Counter(ex["template"] for ex, ok in zip(examples, score) if not ok)
    print(f"\n{report['set']}: {n} questions")
    print(f"  data questions       exact SQL {report['sql_exact']:.1%}"
          + ("" if args.no_db else f", execution accuracy {report['sql_execution_accuracy']:.1%}") + f" ({len(sql)})")
    print(f"  this/last year       {share(rel)}")
    print(f"  maths                {share(calc)} (new numbers; `data --holdout-maths` for unseen wordings)")
    print(f"  off-topic declined   {share(off)} (subjects it never saw)")
    print(f"  small talk           {share(talk)}")
    print(f"  with earlier turns   {share(with_history)} right (exact) when the history is in the prompt too")
    print(f"  invalid output       {report['invalid_output']}")
    if misses:
        print("  most missed: " + ", ".join(f"{t} ({k})" for t, k in misses.most_common(8)))
    print("  English samples:")
    for s in report["english_samples"]:
        print(f"    > {s['q']}\n      {s['a'][:200]}")
    print(f"Details per question: {out}")


if __name__ == "__main__":
    asyncio.run(main())
