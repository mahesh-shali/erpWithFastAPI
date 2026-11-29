"""Step 2: build the training conversations yourself, from the answer key (gold.py): no Groq, no API key, no limits.

For every question the *real* chat agent runs (same system prompt, `run_sql` tool, SQL guard, read-only RLS role),
but a scripted "model" plays the assistant: it calls `run_sql` with the template's correct SQL, the agent runs it on
your database, and the final answer is written from the returned rows. What gets recorded is exactly what the
chat would have seen, so the model learns the real format, and every SQL in the data is known to be right.

    python -m erp_ml.synth                       # answers written from the rows by plain Python (default)
    python -m erp_ml.synth --answer-with local   # answers worded by your local model (Ollama); checked against
                                                 # the rows, falls back to the plain answer if a number is missing

Re-running rewrites data/gold.jsonl from data/questions.jsonl (a few seconds: it's only SQL).
A template whose SQL fails here is reported by name: fix its query in gold.py.
"""
import argparse
import asyncio
import json
import uuid
from collections import Counter
from types import SimpleNamespace
from typing import Any, Awaitable, Callable
from uuid import UUID

from .collect import RecordingClient, conversation, is_clean
from .common import DEMO_ORG, GOLD_CONVERSATIONS, QUESTIONS, connect, norm_question, read_jsonl, settings, write_jsonl
from .gold import GOLD, NO_SQL, answer_from_result, format_value, intro_text, placeholder_names, render_sql

AnswerFn = Callable[[str, list[dict], dict], Awaitable[str]]


def _reply(content: str | None = None, sql: str | None = None) -> Any:
    calls = None
    if sql is not None:
        fn = SimpleNamespace(name="run_sql", arguments=json.dumps({"sql": sql}))
        calls = [SimpleNamespace(id=f"call_{uuid.uuid4().hex[:12]}", type="function", function=fn)]
    return SimpleNamespace(choices=[SimpleNamespace(message=SimpleNamespace(content=content, tool_calls=calls))])


class ScriptedModel:
    """Stands in for the LLM inside NL2SQLAgent: turn 1 calls run_sql with the gold SQL (or answers directly
    when the question needs no SQL), turn 2 writes the answer from the tool result."""

    def __init__(self, sql: str | None, answer: Callable[[list[dict]], Awaitable[str]]):
        self._sql = sql
        self._answer = answer
        self.chat = SimpleNamespace(completions=self)

    async def create(self, **kwargs):
        messages = kwargs["messages"]
        if self._sql is not None and not any(m["role"] == "tool" for m in messages):
            return _reply(content="", sql=self._sql)
        return _reply(content=await self._answer(messages))


def tool_result(messages: list[dict]) -> dict | None:
    """The last run_sql result the agent handed the model, or None if it was an error."""
    tools = [m for m in messages if m["role"] == "tool"]
    if not tools:
        return None
    try:
        data = json.loads(tools[-1]["content"])
    except (json.JSONDecodeError, TypeError):
        return None
    return data if isinstance(data, dict) and "columns" in data else None


def mentions_result(answer: str, columns: list[str], rows: list[list[Any]]) -> bool:
    """Cheap hallucination check for model-worded answers: a value from the first row must appear in it."""
    if not rows:
        return True
    text = answer.replace(",", "").lower()
    for c, v in zip(columns, rows[0]):
        variants = {str(v), format_value(c, v)}
        if isinstance(v, float):
            variants |= {f"{v:.2f}", f"{v:.0f}", f"{v:.1f}"}
        if any(x.replace(",", "").replace("₹", "").lower() in text for x in variants if x and x != "-"):
            return True
    return False


async def plain_answer(intro: str, messages: list[dict], _item: dict) -> str:
    res = tool_result(messages)
    if res is None:
        return "ERROR: the query failed."  # is_clean() drops it; the tool message says why
    return answer_from_result(intro, res["columns"], res["rows"], res.get("row_count"))


def local_answer_writer(client: Any, model: str, stats: Counter) -> AnswerFn:
    async def write(intro: str, messages: list[dict], item: dict) -> str:
        fallback = await plain_answer(intro, messages, item)
        res = tool_result(messages)
        if res is None:
            return fallback
        try:
            resp = await client.chat.completions.create(model=model, messages=messages, temperature=0.2,
                                                        max_tokens=600)  # no tools: it has to answer in text
            text = (resp.choices[0].message.content or "").strip()
        except Exception as e:  # server down, timeout: the plain answer is always available
            stats[f"local error: {type(e).__name__}"] += 1
            return fallback
        if text and mentions_result(text, res["columns"], res["rows"]) and "SELECT" not in text.upper():
            stats["answer: local model"] += 1
            return text
        stats["answer: plain (local answer failed the check)"] += 1
        return fallback
    return write


async def run_one(item: dict, executor: Any, org_id: UUID, allowed_tables: frozenset[str] | None,
                  answer: AnswerFn = plain_answer) -> dict:
    from app.agent import NL2SQLAgent

    tid, params = item["template"], item.get("params") or {}
    if tid in NO_SQL:
        sql, intro = None, ""

        async def write(_messages):
            return NO_SQL[tid]
    else:
        sql, intro = render_sql(tid, params), intro_text(tid, params)

        async def write(messages):
            return await answer(intro, messages, item)

    recorder = RecordingClient(ScriptedModel(sql, write))
    agent = NL2SQLAgent(recorder, executor, model="gold", max_steps=3, rows_to_model=20)
    res = await agent.ask(item["question"], org_id, None, allowed_tables)
    messages = conversation(recorder, res.answer)
    return {**item, "messages": messages, "answer": res.answer, "sql": res.sql, "columns": res.columns,
            "rows": res.rows, "steps": res.steps, "clean": is_clean(messages, res.answer), "source": "gold"}


def missing_params(item: dict) -> bool:

    tid = item["template"]
    return tid in GOLD and not placeholder_names(GOLD[tid].sql) <= set(item.get("params") or {})


async def main() -> None:
    import openai
    from app.sql_guard import ALLOWED_TABLES

    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--org-id", type=UUID, default=DEMO_ORG)
    ap.add_argument("--answer-with", choices=["plain", "local"], default="plain",
                    help="plain = answers built from the rows in Python; local = worded by your Ollama model")
    ap.add_argument("--answer-model", default="qwen2.5:1.5b", help="local model for --answer-with local")
    ap.add_argument("--concurrency", type=int, default=4)
    args = ap.parse_args()

    questions = read_jsonl(QUESTIONS)
    if not questions:
        raise SystemExit(f"No questions yet: run `python -m erp_ml.questions` first ({QUESTIONS}).")
    unknown = sorted({q["template"] for q in questions if q["template"] not in GOLD and q["template"] not in NO_SQL})
    stale = [q for q in questions if missing_params(q)]
    if stale:
        raise SystemExit(f"{len(stale)} questions were generated before gold SQL existed (no `params`). "
                         "Re-run: python -m erp_ml.questions")
    todo = [q for q in questions if q["template"] in GOLD or q["template"] in NO_SQL]

    stats: Counter = Counter()
    answer: AnswerFn = plain_answer
    client = None
    if args.answer_with == "local":
        s = settings()
        client = openai.AsyncOpenAI(base_url=s.local_llm_base_url or "http://localhost:11434/v1",
                                    api_key=s.local_llm_api_key or "local", timeout=300, max_retries=1)
        answer = local_answer_writer(client, args.answer_model, stats)

    executor = await connect()
    sem = asyncio.Semaphore(args.concurrency)
    failures: dict[str, str] = {}

    async def worker(item):
        async with sem:
            row = await run_one(item, executor, args.org_id, ALLOWED_TABLES, answer)
            if not row["clean"]:
                tool = next((m["content"] for m in row["messages"] if m["role"] == "tool"), row["answer"])
                failures.setdefault(item["template"], str(tool)[:300])
            return row

    try:
        rows = await asyncio.gather(*(worker(q) for q in todo))
    finally:
        await executor.close()
        if client is not None:
            await client.close()

    unique, seen = [], set()
    for r in rows:
        if norm_question(r["question"]) not in seen:
            seen.add(norm_question(r["question"]))
            unique.append(r)
    write_jsonl(GOLD_CONVERSATIONS, unique)
    clean = sum(r["clean"] for r in unique)
    print(f"Wrote {len(unique)} conversations ({clean} clean) from {len({r['template'] for r in unique})} "
          f"templates to {GOLD_CONVERSATIONS}")
    for k, v in sorted(stats.items()):
        print(f"  {k}: {v}")
    if unknown:
        print(f"Skipped templates with no gold SQL: {', '.join(unknown)} (add them to gold.py)")
    if failures:
        print("These templates' SQL failed; fix them in gold.py:")
        for tid, why in sorted(failures.items()):
            print(f"  {tid}: {why}")
        raise SystemExit(1)


if __name__ == "__main__":
    asyncio.run(main())
