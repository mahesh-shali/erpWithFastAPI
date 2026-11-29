"""Paths and shared helpers. Imports the AI service's own code (agent, SQL guard, DB access, settings), so
the training data is produced by exactly the prompt, tool and rules the chat uses at inference time."""
import json
import sys
from pathlib import Path
from typing import Any, Iterable
from uuid import UUID

ML_DIR = Path(__file__).resolve().parents[1]
REPO = ML_DIR.parent
AI_SERVICE = REPO / "ai-service"
if str(AI_SERVICE) not in sys.path:
    sys.path.insert(0, str(AI_SERVICE))

DATA = ML_DIR / "data"
OUTPUTS = ML_DIR / "outputs"

QUESTIONS = DATA / "questions.jsonl"        # step 1: generated questions
GOLD_CONVERSATIONS = DATA / "gold.jsonl"    # step 2: synth (gold SQL on your DB): messages, SQL, result rows
CONVERSATIONS = DATA / "conversations.jsonl"  # optional: Groq teacher runs (collect), same format
TRAIN = DATA / "train.jsonl"                # step 3: chat-format training examples
VAL = DATA / "val.jsonl"

DEMO_ORG = UUID("11111111-1111-1111-1111-111111111111")  # Demo Corp from `--seed`


def settings():
    """The AI service's settings from ai-service/.env: DATABASE_URL (read-only AI role), LOCAL_LLM_*, GROQ_API_KEY."""
    from app.config import get_settings

    return get_settings()


async def connect():
    """Read-only, RLS-scoped executor (the same one the chat uses)."""
    from app.db import PostgresExecutor

    return await PostgresExecutor.create(settings().database_url, 1, 4)


def read_jsonl(path: Path) -> list[dict[str, Any]]:
    if not path.exists():
        return []
    with path.open(encoding="utf-8") as f:
        return [json.loads(line) for line in f if line.strip()]


def write_jsonl(path: Path, rows: Iterable[dict[str, Any]]) -> int:
    path.parent.mkdir(parents=True, exist_ok=True)
    n = 0
    with path.open("w", encoding="utf-8") as f:
        for row in rows:
            f.write(json.dumps(row, ensure_ascii=False, default=str) + "\n")
            n += 1
    return n


def append_jsonl(path: Path, row: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("a", encoding="utf-8") as f:
        f.write(json.dumps(row, ensure_ascii=False, default=str) + "\n")


def norm_question(q: str) -> str:
    return " ".join(q.lower().split())

