"""Serve erp-tiny to the chat as an OpenAI-compatible "Local model" (no Ollama needed).

The AI service's agent talks to it like to any local LLM. What erp-tiny writes decides what happens:

    <sql> ...   -> a `run_sql` tool call; the agent checks it with the SQL guard and runs it under RLS, then
                   erp-tiny answers from the returned rows (gold.answer_from_result: plain Python, no invented numbers)
    <calc> ...  -> Python computes the expression exactly (maths.py) and that is the answer
    plain text  -> a conversational reply, sampled at --temperature

The conversation so far (earlier user/assistant turns) goes into the prompt, so follow-ups like "thanks" work.
SQL or maths it isn't sure about, or that uses a name or number the user didn't type, gets "I'm not sure"
instead of a guess.

    python -m erp_ml.scratch.serve                      # http://127.0.0.1:8001/v1
    # ai-service/.env:  LOCAL_LLM_BASE_URL=http://localhost:8001/v1   LOCAL_LLM_MODEL=erp-tiny
"""
import argparse
import hmac
import json
import os
import re
import threading
import time
import uuid
from collections import OrderedDict
from pathlib import Path
from typing import Any, Callable

from .. import common  # noqa: F401  (puts ai-service on sys.path for app.sql_guard)
from ..gold import NO_SQL, answer_from_result
from . import MODEL_NAME, maths

NOT_SURE = ("I'm not sure I understood that question, so I'd rather not guess. " + NO_SQL["meta_hello"])
QUERY_FAILED = "I couldn't answer that: the query I wrote didn't work. Try asking it a different way."

_SEARCHED = re.compile(r"ILIKE\s+'((?:[^']|'')*)'", re.I)
_YEAR = re.compile(r"=\s*(\d{4})\b")

Predict = Callable[[str, list[tuple[str, str]]], Any]   # (question, history) -> Prediction


def grounded(sql: str, question: str) -> bool:
    """Every name it searches for (ILIKE '...') and every year must come from the question. The model was taught to
    copy them, so one that isn't there is invented ("staff on leave" -> customers in 'Rajkot'), however confident."""
    def said(value: str) -> bool:  # as a whole word: 'Customer 5' is not in "Customer 55"
        return re.search(r"(?<!\w)" + re.escape(value) + r"(?!\w)", question, re.I) is not None

    names = [m.replace("''", "'") for m in _SEARCHED.findall(sql)]
    return all(said(n) for n in names) and all(said(y) for y in _YEAR.findall(sql))


def parses(sql: str) -> bool:
    """The chat's own SQL guard accepts it (one valid SELECT on allowed tables). A query that falls apart
    ("... ILIKE 'brass ORDER BY ...", an unclosed quote) is a sign the model didn't understand the question."""
    from app.sql_guard import SqlRejected, validate_sql

    try:
        validate_sql(sql)
    except SqlRejected:
        return False
    return True


def intro_ok(intro: str, question: str) -> bool:
    """The answer's first words are written separately from the SQL and can miscopy a number
    ("Customer 5 has spent" for Customer 55): every number in them must be one the user typed."""
    asked = set(re.findall(r"\d+", question))
    return all(n in asked for n in re.findall(r"\d+", intro))


def _text(content: Any) -> str:
    if isinstance(content, list):  # [{"type": "text", "text": "..."}]
        return " ".join(p.get("text", "") for p in content if isinstance(p, dict))
    return str(content or "")


def history_of(messages: list[dict]) -> list[tuple[str, str]]:
    """Earlier (user, final assistant answer) pairs; system prompts, tool calls and tool results are left out."""
    pairs, user = [], None
    for m in messages:
        role, text = m.get("role"), _text(m.get("content")).strip()
        if role == "user":
            user = text
        elif role == "assistant" and text and user is not None and not m.get("tool_calls"):
            pairs.append((user, text))
            user = None
    return pairs


def completion(content: str | None = None, sql: str | None = None) -> dict:
    message: dict[str, Any] = {"role": "assistant", "content": content}
    if sql is not None:
        message["content"] = ""
        message["tool_calls"] = [{"id": f"call_{uuid.uuid4().hex[:12]}", "type": "function",
                                  "function": {"name": "run_sql", "arguments": json.dumps({"sql": sql})}}]
    return {"id": f"chatcmpl-{uuid.uuid4().hex}", "object": "chat.completion", "created": int(time.time()),
            "model": MODEL_NAME,
            "choices": [{"index": 0, "message": message, "finish_reason": "tool_calls" if sql else "stop"}],
            "usage": {"prompt_tokens": 0, "completion_tokens": 0, "total_tokens": 0}}


def respond(messages: list[dict], predict: Predict, min_confidence: float) -> dict:
    """Pure function of the conversation so far."""
    users = [i for i, m in enumerate(messages) if m.get("role") == "user"]
    if not users:
        return completion(NOT_SURE)
    question = _text(messages[users[-1]].get("content"))
    history = history_of(messages[:users[-1]])
    # What to do (SQL, maths or chat) is decided from the question alone, so earlier turns can't derail a data or
    # maths question; the conversation so far is only used to word a chat reply.
    p = predict(question, [])
    if p.kind == "text" and history:
        with_history = predict(question, history)
        if with_history.kind == "text" and with_history.text:
            p = with_history
    tools = [m for m in messages[users[-1] + 1:] if m.get("role") == "tool"]
    if tools:  # turn 2: the agent ran our SQL
        try:
            result = json.loads(_text(tools[-1].get("content")))
        except json.JSONDecodeError:
            return completion(QUERY_FAILED)  # "REJECTED: ..." / "DATABASE ERROR: ..."
        if not isinstance(result, dict) or "columns" not in result:
            return completion(QUERY_FAILED)
        intro = p.intro if p.kind == "sql" and p.intro and intro_ok(p.intro, question) else "Here's what I found"
        return completion(answer_from_result(intro, result["columns"], result.get("rows", []), result.get("row_count")))
    if p.kind == "text" and p.text:
        return completion(p.text)
    if p.kind == "calc" and p.confidence >= min_confidence and maths.grounded(p.expr, question):
        try:
            return completion(maths.answer(p.expr))
        except maths.CalcError as e:
            return completion(f"I couldn't work that out: {e}.")
    if p.kind == "sql" and p.confidence >= min_confidence and grounded(p.sql, question) and parses(p.sql):
        return completion(sql=p.sql)
    return completion(NOT_SURE)


def cached(predict: Predict, size: int = 256) -> Predict:
    """The agent asks twice per data question (write the SQL; then answer from its rows), and both turns need the
    same prediction. SQL and maths are greedy, so the same prompt gives the same output: keep the last `size` of
    those. Chat replies are sampled and not cached."""
    memo: OrderedDict[tuple, Any] = OrderedDict()
    lock = threading.Lock()

    def run(question: str, history: list[tuple[str, str]]):
        key = (question, tuple(history))
        with lock:
            if key in memo:
                memo.move_to_end(key)
                return memo[key]
        p = predict(question, history)
        if p.kind in ("sql", "calc"):
            with lock:
                memo[key] = p
                while len(memo) > size:
                    memo.popitem(last=False)
        return p
    return run


def create_app(predict: Predict, min_confidence: float = 0.6, api_key: str | None = None):
    from fastapi import FastAPI, HTTPException, Request
    from fastapi.concurrency import run_in_threadpool

    app = FastAPI(title="erp-tiny")

    def check(request: Request):
        given = request.headers.get("authorization", "").encode()
        if api_key and not hmac.compare_digest(given, f"Bearer {api_key}".encode()):
            raise HTTPException(401, "invalid API key")

    @app.get("/health")
    def health():
        return {"ok": True, "model": MODEL_NAME}

    @app.get("/v1/models")
    def models(request: Request):
        check(request)
        return {"object": "list", "data": [{"id": MODEL_NAME, "object": "model", "owned_by": "you"}]}

    @app.post("/v1/chat/completions")
    async def chat(request: Request):
        check(request)
        body = await request.json()
        messages = body.get("messages")
        if not isinstance(messages, list):
            raise HTTPException(400, "messages must be a list")
        return await run_in_threadpool(respond, messages, predict, min_confidence)

    return app


def main() -> None:
    import uvicorn

    from .generate import ScratchModel

    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=int(os.environ.get("PORT", 8001)))
    ap.add_argument("--model-dir", type=Path, default=None,
                    help="folder with model.pt + tokenizer.json (a published bundle); default outputs/erp-tiny")
    ap.add_argument("--device", default="cpu", help="cpu is plenty for ~17M parameters; or cuda")
    ap.add_argument("--temperature", type=float, default=0.7, help="for chat replies (SQL and maths stay greedy)")
    ap.add_argument("--min-confidence", type=float, default=0.6,
                    help="below this, answer 'not sure' instead of running a guess (see evaluate's confidence line)")
    ap.add_argument("--api-key", default=os.environ.get("ERP_TINY_API_KEY") or None,
                    help="require 'Authorization: Bearer <key>' (the AI service's LOCAL_LLM_API_KEY); "
                         "default $ERP_TINY_API_KEY")
    args = ap.parse_args()
    if args.host not in ("127.0.0.1", "localhost") and not (args.api_key and len(args.api_key) >= 16):
        raise SystemExit("Listening beyond this machine needs --api-key / ERP_TINY_API_KEY (16+ characters).")

    model = (ScratchModel(args.model_dir / "model.pt", args.model_dir / "tokenizer.json", device=args.device)
             if args.model_dir else ScratchModel(device=args.device))
    app = create_app(cached(lambda q, h: model.predict([q], [h], args.temperature)[0]), args.min_confidence,
                     args.api_key)
    uvicorn.run(app, host=args.host, port=args.port)


if __name__ == "__main__":
    main()
