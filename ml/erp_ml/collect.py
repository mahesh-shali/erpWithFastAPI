"""Optional teacher (`pipeline --teacher`): let Groq answer every question with the real chat agent, and record it.

Each question goes through the same NL2SQLAgent, system prompt, `run_sql` tool, SQL guard and read-only,
RLS-scoped database role as the chat. We record the full conversation (system prompt, question, the
model's tool calls, the tool results, the final answer) and the rows of the last query, which later
serve as the expected result when evaluating the student. Resumable: questions already recorded are skipped.

    python -m erp_ml.collect               # resumable; Ctrl+C any time
"""
import argparse
import asyncio
import copy
import re
import time
from types import SimpleNamespace
from typing import Any
from uuid import UUID

from .common import CONVERSATIONS, DEMO_ORG, QUESTIONS, append_jsonl, connect, norm_question, read_jsonl, settings

FAILED_PREFIXES = ("REJECTED", "DATABASE ERROR", "ERROR")


class RecordingClient:
    """Wraps an OpenAI-compatible client and keeps the request messages and reply of every call."""

    def __init__(self, inner: Any):
        self._inner = inner
        self.calls: list[tuple[list[dict], Any]] = []
        self.chat = SimpleNamespace(completions=self)

    async def create(self, **kwargs):
        resp = await self._inner.chat.completions.create(**kwargs)
        self.calls.append((copy.deepcopy(kwargs["messages"]), resp.choices[0].message))
        return resp


def conversation(recorder: RecordingClient, answer: str) -> list[dict]:
    """The whole dialogue: the last request's messages already hold every earlier turn; add the answer."""
    if not recorder.calls:
        return []
    messages, _last = recorder.calls[-1]
    return [*messages, {"role": "assistant", "content": answer}]


def is_clean(messages: list[dict], answer: str) -> bool:
    """Teaches only good behaviour: every tool call succeeded and the agent finished with an answer."""
    tool_results = [m["content"] for m in messages if m["role"] == "tool"]
    if any(str(t).startswith(FAILED_PREFIXES) for t in tool_results):
        return False
    return bool(answer) and "couldn't complete" not in answer


_RETRY_IN = re.compile(r"try again in (?:(\d+)h)?(?:(\d+)m)?([\d.]+)s", re.I)


def retry_after_seconds(e: Exception, max_wait: float = 120) -> float | None:
    """Seconds Groq asks us to wait ("Please try again in 11.13s" / "in 7m12.5s"), plus a margin.
    None = not worth waiting in-process: a daily (TPD/RPD) limit, or a wait longer than `max_wait`."""
    text = str(e)
    if "per day" in text or "(TPD)" in text or "(RPD)" in text:
        return None
    m = _RETRY_IN.search(text)
    if not m:
        return 15.0
    h, mins, secs = m.groups()
    wait = int(h or 0) * 3600 + int(mins or 0) * 60 + float(secs) + 2
    return wait if wait <= max_wait else None


async def run_one(agent_factory, item: dict, org_id: UUID, allowed_tables) -> dict:
    agent, recorder = agent_factory()
    started = time.perf_counter()
    res = await agent.ask(item["question"], org_id, None, allowed_tables)
    messages = conversation(recorder, res.answer)
    return {
        **item,
        "messages": messages,
        "answer": res.answer,
        "sql": res.sql,
        "columns": res.columns,
        "rows": res.rows,
        "steps": res.steps,
        "clean": is_clean(messages, res.answer),
        "seconds": round(time.perf_counter() - started, 2),
    }


async def main() -> None:
    import groq
    from app.agent import NL2SQLAgent
    from app.sql_guard import ALLOWED_TABLES

    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--org-id", type=UUID, default=DEMO_ORG)
    ap.add_argument("--teacher-model", default=None, help="Groq model (default GROQ_MODEL)")
    ap.add_argument("--concurrency", type=int, default=1, help="1 on Groq's free tier (8k tokens/min)")
    ap.add_argument("--rows-to-model", type=int, default=20, help="rows the model sees per query (shorter examples)")
    ap.add_argument("--limit", type=int, default=0, help="only the first N new questions (0 = all)")
    ap.add_argument("--rate-limit-retries", type=int, default=8,
                    help="per question: wait out Groq's per-minute limit this many times before skipping it")
    args = ap.parse_args()

    s = settings()
    if not s.groq_api_key:
        raise SystemExit("GROQ_API_KEY is empty in ai-service/.env: the teacher needs Groq.")
    questions = read_jsonl(QUESTIONS)
    if not questions:
        raise SystemExit(f"No questions yet: run `python -m erp_ml.questions` first ({QUESTIONS}).")
    done = {norm_question(r["question"]) for r in read_jsonl(CONVERSATIONS)}
    todo = [q for q in questions if norm_question(q["question"]) not in done]
    if args.limit:
        todo = todo[:args.limit]
    print(f"{len(done)} already recorded, {len(todo)} to go")

    client = groq.AsyncGroq(api_key=s.groq_api_key, max_retries=6, timeout=90)
    executor = await connect()
    model = args.teacher_model or s.groq_model

    def factory():
        recorder = RecordingClient(client)
        return NL2SQLAgent(recorder, executor, model=model, max_tokens=s.llm_max_tokens,
                           max_steps=s.agent_max_steps, rows_to_model=args.rows_to_model), recorder

    # The chat always tells the model which tables the user may read; an admin sees all of them.
    allowed = ALLOWED_TABLES
    sem = asyncio.Semaphore(args.concurrency)
    stats = {"clean": 0, "unclean": 0, "failed": 0}
    out_of_quota = asyncio.Event()  # daily limit: no point asking about the remaining questions today

    async def worker(item):
        async with sem:
            if out_of_quota.is_set():
                return
            for attempt in range(args.rate_limit_retries + 1):
                try:
                    row = await run_one(factory, item, args.org_id, allowed)
                    break
                except groq.RateLimitError as e:
                    wait = retry_after_seconds(e)
                    if wait is None or attempt == args.rate_limit_retries:  # daily limit, or gave up
                        stats["failed"] += 1
                        if not out_of_quota.is_set():
                            print(f"  ! Groq rate limit ({'daily' if wait is None else 'retries used up'}): {e}\n"
                                  "    Stopping. Re-run later (e.g. tomorrow); it resumes where it stopped.")
                        out_of_quota.set()
                        return
                    print(f"  ~ Groq per-minute limit, waiting {wait:.0f}s ({item['question'][:40]})")
                    await asyncio.sleep(wait)
                except Exception as e:  # network, bad request: skip, a re-run picks it up
                    stats["failed"] += 1
                    print(f"  ! {item['question'][:60]}: {type(e).__name__}: {e}")
                    return
            append_jsonl(CONVERSATIONS, row)
            stats["clean" if row["clean"] else "unclean"] += 1
            total = sum(stats.values())
            if total % 10 == 0 or total == len(todo):
                print(f"  {total}/{len(todo)}  {stats}")

    try:
        await asyncio.gather(*(worker(q) for q in todo))
    finally:
        await executor.close()
        await client.close()
    total = len(read_jsonl(CONVERSATIONS))
    print(f"{'Stopped (rate limit)' if out_of_quota.is_set() else 'Done'}: {stats}. "
          f"{total} conversations in {CONVERSATIONS}")


if __name__ == "__main__":
    asyncio.run(main())
