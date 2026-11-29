"""Step 3: conversations -> chat-format training data (data/train.jsonl, data/val.jsonl).

Input: data/gold.jsonl (from `synth`: your own answer key, no Groq). `--with-teacher` also adds the Groq
conversations in data/conversations.jsonl (from the old `collect` step) for questions the answer key doesn't
cover; for the same question the gold version wins. Only clean conversations are used (every SQL ran, the agent
finished). Validation holds out whole *templates*, so it measures whether the model handles a kind of question
it never trained on.

    python -m erp_ml.dataset --val-fraction 0.15
"""
import argparse
import json
import random
from collections.abc import Callable
from typing import Any

from .common import CONVERSATIONS, GOLD_CONVERSATIONS, TRAIN, VAL, norm_question, read_jsonl, write_jsonl


def to_training_messages(messages: list[dict]) -> list[dict]:
    """The agent's OpenAI-style messages -> what Hugging Face chat templates expect.

    Tool-call arguments become dicts: Qwen's template writes them with `tojson`, and a JSON *string* there
    would be encoded twice ("{\\"sql\\": ...}"), teaching the model a format nobody parses.
    """
    out = []
    for m in messages:
        m = {k: v for k, v in m.items() if k in ("role", "content", "tool_calls", "tool_call_id")}
        if m.get("tool_calls"):
            calls = []
            for tc in m["tool_calls"]:
                fn = tc["function"]
                args = fn["arguments"]
                if isinstance(args, str):
                    args = json.loads(args or "{}")
                calls.append({"id": tc.get("id"), "type": "function",
                              "function": {"name": fn["name"], "arguments": args}})
            m["tool_calls"] = calls
        if m.get("content") is None:
            m["content"] = ""
        out.append(m)
    return out


def split(rows: list[dict], val_fraction: float, rng: random.Random) -> tuple[list[dict], list[dict]]:
    """Hold out whole templates (at least one) for validation."""
    templates = sorted({r["template"] for r in rows})
    rng.shuffle(templates)
    n_val = max(1, round(len(templates) * val_fraction)) if len(templates) > 1 else 0
    held_out = set(templates[:n_val])
    return [r for r in rows if r["template"] not in held_out], [r for r in rows if r["template"] in held_out]


def build(conversations: list[dict], val_fraction: float, seed: int) -> tuple[list[dict], list[dict], dict]:
    from app.agent import RUN_SQL_TOOL

    clean, seen = [], set()
    for c in conversations:
        key = norm_question(c["question"])
        if not c.get("clean") or not c.get("messages") or key in seen:
            continue
        seen.add(key)
        clean.append({
            "template": c["template"],
            "question": c["question"],
            "messages": to_training_messages(c["messages"]),
            "tools": [RUN_SQL_TOOL],
            # expected result for evaluation (the teacher's last query)
            "expected": {"sql": c.get("sql", []), "columns": c.get("columns", []), "rows": c.get("rows", [])},
        })
    train, val = split(clean, val_fraction, random.Random(seed))
    stats = {"conversations": len(conversations), "clean_unique": len(clean), "train": len(train), "val": len(val),
             "val_templates": sorted({r["template"] for r in val})}
    return train, val, stats


def assistant_spans(render: Callable[..., str], messages: list[dict]) -> tuple[str, list[tuple[int, int]]]:
    """Text of the whole conversation and the character spans the model should learn to produce.

    `render(messages, add_generation_prompt)` = the tokenizer's chat template. For each assistant turn i, the
    text between render(messages[:i], add_generation_prompt=True) (everything up to "<|im_start|>assistant\\n")
    and render(messages[:i+1]) is what the model wrote: SQL tool calls and the final answer, incl. the end token.
    The system prompt, question and tool results are context only (no loss).
    """
    full = render(messages, False)
    spans = []
    for i, m in enumerate(messages):
        if m["role"] != "assistant":
            continue
        start_text = render(messages[:i], True)
        end_text = render(messages[:i + 1], False)
        if not (full.startswith(end_text) and end_text.startswith(start_text)):
            raise ValueError("chat template is not prefix-stable; can't locate assistant turns")
        spans.append((len(start_text), len(end_text)))
    return full, spans


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--val-fraction", type=float, default=0.15)
    ap.add_argument("--seed", type=int, default=7)
    ap.add_argument("--with-teacher", action="store_true",
                    help=f"also use Groq's conversations from `collect` ({CONVERSATIONS.name})")
    args = ap.parse_args()

    conversations = read_jsonl(GOLD_CONVERSATIONS)  # first, so it wins over a teacher run of the same question
    if args.with_teacher:
        conversations += read_jsonl(CONVERSATIONS)
    if not conversations:
        raise SystemExit(f"No conversations yet: run `python -m erp_ml.synth` first ({GOLD_CONVERSATIONS}).")
    train, val, stats = build(conversations, args.val_fraction, args.seed)
    write_jsonl(TRAIN, train)
    write_jsonl(VAL, val)
    print(json.dumps(stats, indent=2))
    if stats["train"] < 100:
        print("Tip: under ~100 examples LoRA learns little; add --per-template / --paraphrases in step 1.")


def _render_with(tokenizer, tools: list[dict[str, Any]]):
    def render(msgs: list[dict], add_generation_prompt: bool) -> str:
        return tokenizer.apply_chat_template(msgs, tools=tools, tokenize=False,
                                             add_generation_prompt=add_generation_prompt)
    return render


if __name__ == "__main__":
    main()
