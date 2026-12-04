"""Fine-tuning data (stage 2): ERP question -> SQL, small talk, and maths -> calculator expression.

A model that starts knowing nothing needs far more examples than a fine-tune, so this makes thousands, all
correct by construction:

- wordings: every template in questions.py, plus each reworded question in data/questions.jsonl turned back
  into a template ("How many clients are in Pune?" -> "How many clients are in {city}?");
- values: real ones from your database (cities, customer and item names, years) mixed with made-up ones,
  so it learns to *copy* a name from the question into the SQL instead of memorising your current names;
- SQL and the answer's intro from the answer key (gold.py);
- small talk (CHAT) with several natural replies each, off-topic questions it should decline, and basic maths
  (maths.py) written as a calculator expression that Python computes.

Validation holds out whole *wordings* (sentences the model never saw, about kinds of question it did learn).
`--strict` also leaves out the templates of the LoRA's data/val.jsonl, for a like-for-like comparison with erp-sql.

    python -m erp_ml.scratch.data                   # needs the database for real values (or --no-db)
"""
import argparse
import asyncio
import json
import random
import re
from collections import Counter, defaultdict
from typing import Any, Callable
from uuid import UUID

from ..common import DEMO_ORG, QUESTIONS, VAL, connect, norm_question, read_jsonl, write_jsonl
from ..gold import GOLD, NO_SQL, intro_text, placeholder_names, render_sql, sql_literal
from ..questions import TEMPLATES, placeholders, sample_values
from . import SCRATCH_DATA, TRAIN_PATH, VAL_PATH
from . import maths

CITIES = ["Ahmedabad", "Hyderabad", "Kolkata", "Jaipur", "Surat", "Lucknow", "Nagpur", "Indore", "Kochi", "Nashik",
          "Coimbatore", "Vadodara", "Ludhiana", "Mysuru", "Thane", "Bhopal", "Patna", "Rajkot", "Goa", "Noida"]
FIRMS = ["Shree Ganesh", "Apex", "Sai", "Bharat", "Kaveri", "Lotus", "Om", "Royal", "Metro", "Sunrise", "Global",
         "Prime", "Vardhman", "Krishna", "Nova", "D'Souza", "Patel", "Iyer", "Mehta", "Agarwal"]
FIRM_TYPES = ["Traders", "Industries", "Enterprises", "Pvt Ltd", "Engineering", "Exports", "Agencies", "& Co"]
ITEM_WORDS = ["Steel", "Brass", "Copper", "Plastic", "Oak", "Cotton", "Leather", "Glass", "Rubber", "Aluminium"]
ITEM_NOUNS = ["Bracket", "Bolt", "Chair", "Desk", "Cable", "Notebook", "Shirt", "Valve", "Bearing", "Panel"]
CATEGORIES = ["Hardware", "Tools", "Chemicals", "Packaging", "Spares", "Textiles", "Consumables"]


def _customer(rng: random.Random) -> str:
    if rng.random() < 0.4:
        return f"Customer {rng.randint(1, 999)}"
    return f"{rng.choice(FIRMS)} {rng.choice(FIRM_TYPES)}"


def _product(rng: random.Random) -> str:
    r = rng.random()
    if r < 0.4:
        return f"Product {rng.randint(1, 999)}"
    name = f"{rng.choice(ITEM_WORDS)} {rng.choice(ITEM_NOUNS)}"
    return f"{name} {rng.choice([10, 20, 25, 40, 50, 100])}mm" if r < 0.6 else name


SYNTHETIC: dict[str, Callable[[random.Random], Any]] = {
    "city": lambda rng: rng.choice(CITIES),
    "customer": _customer,
    "product": _product,
    "category": lambda rng: rng.choice(CATEGORIES),
    "year": lambda rng: rng.randint(2018, 2030),
    # no synthetic order statuses: `status = 'Shipped'` is case-sensitive and only real values make sense
}


# Questions outside what the answer key covers: general knowledge, chit-chat, and ERP-sounding data this database
# doesn't have (salaries, suppliers). Without them a from-scratch model maps *everything* to some SQL, confidently.
OFF_TOPIC = "off_topic"
OFF_TOPIC_REPLY = ("I can't answer that from your ERP data: I only know about customers, items and stock, orders, "
                   "customer P.O.s, work orders, sales invoices and users.")
OFF_TOPIC_SUBJECTS = [
    "the weather today", "the capital of France", "the cricket score", "how to cook biryani",
    "Python programming", "the stock market", "today's news", "my horoscope", "the share price of Tata",
    "fixing my laptop", "the meaning of life", "the best movie this year", "the time in London",
    "translating hello into Hindi", "the price of gold", "booking a flight", "the election results", "football",
    "employee salaries", "staff attendance", "leave balances", "supplier payments", "vendor bills",
    "our bank balance", "purchase orders to suppliers", "the payroll", "employee birthdays", "office rent",
]
OFF_TOPIC_FORMS = ["What about {s}?", "Tell me about {s}.", "Can you help me with {s}?", "{s}?", "I need info on {s}",
                   "Explain {s} to me.", "What do you know about {s}?", "Show me {s}."]


HELP = NO_SQL["meta_hello"]
# Small talk: intent -> (replies, wordings). Each example gets one of the replies, so the model learns to answer
# naturally instead of one canned sentence. "meta_hello" (what can you do) keeps gold.py's reply.
CHAT: dict[str, tuple[list[str], list[str]]] = {
    "chat_greet": (["Hello! " + HELP, "Hi there! How can I help you with your data today?",
                    "Hello! Ask me about your customers, items, orders or invoices.",
                    "Hi! What would you like to know about your business today?"], [
        "hello", "hi", "hey", "hi there", "hello there", "hey there", "good morning", "good afternoon",
        "good evening", "namaste", "greetings", "hii", "helo", "hey assistant", "hello bot", "morning",
        "hi team", "yo", "hi, good morning"]),
    "chat_how": (["I'm doing well, thanks for asking! How can I help you today?",
                  "I'm good, thank you! What would you like to know about your data?",
                  "All good here! Ask me anything about your customers, orders or stock."], [
        "how are you", "how are you doing", "how's it going", "what's up", "how do you do", "how are things",
        "hello, how are you", "hi, how are you doing today", "are you doing ok", "how have you been"]),
    "chat_who": (["I'm erp-tiny, a small language model trained from scratch for this ERP. " + HELP,
                  "I'm erp-tiny, your ERP assistant. I can look up your business data and do basic maths."], [
        "who are you", "what are you", "what's your name", "are you a bot", "what model are you",
        "who made you", "are you human", "introduce yourself", "tell me about yourself", "what is erp-tiny"]),
    "meta_hello": ([HELP, HELP + ' I can also do basic maths, like "18% GST on 2,500".'], [
        "what can you do", "help", "what can I ask you", "how do I use this", "show me some examples",
        "what questions can you answer", "I need help", "what do you know", "how does this work",
        "what kind of questions do you understand", "can you help me"]),
    "chat_thanks": (["You're welcome! Ask me anything else about your data.", "Happy to help!",
                     "You're welcome. Anything else you'd like to know?", "Glad I could help!"], [
        "thanks", "thank you", "thx", "great, thanks", "perfect", "awesome", "ok thanks", "cool", "thank you so much",
        "nice", "that's helpful", "got it, thanks", "many thanks", "ty", "brilliant"]),
    "chat_bye": (["Goodbye! Come back any time you have a question about your data.", "Bye! Have a great day.",
                  "See you later! Have a good one."], [
        "bye", "goodbye", "see you", "that's all", "I'm done", "see you later", "bye bye", "good night", "cya",
        "talk to you later", "that's it for today"]),
}


def chat(val_fraction: float, rng: random.Random) -> tuple[list[dict], list[dict]]:
    """Each wording as typed, lower/upper-cased and with ! or ?; held out by wording."""
    train, val = [], []
    for rid, (replies, words) in CHAT.items():
        words = words[:]
        rng.shuffle(words)
        k = min(len(words) - 1, round(len(words) * val_fraction))
        for i, w in enumerate(words):
            forms = {w, w.capitalize(), w.capitalize() + "!", w + "?", w + ".", w.upper() if len(w) < 8 else w}
            (val if i < k else train).extend({"template": rid, "question": f, "params": {},
                                              "reply": rng.choice(replies)} for f in sorted(forms))
    return train, val


# Wordings the answer key lacks, in the way people type them ("revenue of this year").
EXTRA_WORDINGS: list[tuple[str, str]] = [
    ("ord_revenue_year", "What is revenue of {year}?"), ("ord_revenue_year", "{year} revenue"),
    ("ord_revenue_year", "revenue for {year}"), ("ord_revenue_year", "How much did we sell in {year}?"),
    ("ord_revenue_year", "sales of {year}"), ("ord_revenue_year", "total revenue {year}"),
    ("ord_revenue_month", "monthly sales {year}"), ("ord_revenue_month", "revenue per month of {year}"),
    ("cust_new_year", "new customers {year}"), ("cust_new_year", "customers added in {year}"),
    ("si_month", "invoices per month {year}"), ("si_month", "monthly invoiced amount for {year}"),
    ("ord_revenue", "revenue"), ("ord_revenue", "total sales"), ("ord_revenue", "what is our revenue"),
]

# "this year" / "last year" in place of a year: the SQL uses today's date, not a number.
REL_SQL = {"this": "EXTRACT(YEAR FROM CURRENT_DATE)", "last": "(EXTRACT(YEAR FROM CURRENT_DATE) - 1)"}
REL_PHRASES = {"this": ["this year", "the current year", "current year"], "last": ["last year", "the previous year",
                                                                                   "previous year"]}
_PREP_YEAR = re.compile(r"\b(?:in|for|during|of)\s+\{year\}", re.I)


def relative_year(tid: str, wording: str, params: dict[str, Any], rel: str, rng: random.Random) -> dict:
    phrase = rng.choice(REL_PHRASES[rel])
    if rng.random() < 0.4 and _PREP_YEAR.search(wording):  # "revenue in {year}" -> "revenue this year"
        wording = _PREP_YEAR.sub(f"{rel} year", wording, count=1)
    question = wording.replace("{year}", phrase).format(**params)
    g = GOLD[tid]
    sql = g.sql.format(**{k: sql_literal(params[k]) for k in placeholder_names(g.sql) if k != "year"},
                       year=REL_SQL[rel])
    intro = g.intro.format(**{k: params[k] for k in placeholder_names(g.intro) if k != "year"}, year=f"{rel} year")
    intro = re.sub(r"\bin (this|last) year", r"\1 year", intro)  # "Revenue this year", not "in this year"
    return {"template": tid, "question": question, "params": {**params, "year": f"{rel} year"},
            "sql": sql, "intro": intro}


def off_topic(val_fraction: float, rng: random.Random) -> tuple[list[dict], list[dict]]:
    """Held out by subject, so validation checks it declines subjects it never saw."""
    subjects = OFF_TOPIC_SUBJECTS[:]
    rng.shuffle(subjects)
    k = round(len(subjects) * val_fraction)
    make = lambda subs: [{"template": OFF_TOPIC, "question": f.format(s=s), "params": {}, "reply": OFF_TOPIC_REPLY}  # noqa
                         for s in subs for f in OFF_TOPIC_FORMS]
    return make(subjects[k:]), make(subjects[:k])


def detemplate(question: str, params: dict[str, Any]) -> str | None:
    """A filled-in question back to a template: each value must appear exactly once, as a whole word."""
    if not params:
        return None
    text = question.replace("{", "{{").replace("}", "}}")
    for name, value in sorted(params.items(), key=lambda kv: -len(str(kv[1]))):  # "Customer 10" before 10
        pat = re.compile(r"(?<!\w)" + re.escape(str(value)) + r"(?!\w)", re.I)
        if len(pat.findall(text)) != 1:
            return None
        text = pat.sub(lambda _m, n=name: "{" + n + "}", text)
    return text


def known(tid: str) -> bool:
    return tid in GOLD or tid in NO_SQL


def wordings(questions: list[dict]) -> list[tuple[str, str]]:
    """(template id, wording) from questions.TEMPLATES and the rewordings in data/questions.jsonl."""
    out, seen = [], set()

    def add(tid: str, text: str):
        key = (tid, norm_question(text))
        if known(tid) and key not in seen:
            seen.add(key)
            out.append((tid, text))

    for tid, text in TEMPLATES + EXTRA_WORDINGS:
        add(tid, text)
    for q in questions:
        if not q.get("paraphrase"):
            continue
        params = q.get("params") or {}
        if not params:
            add(q["template"], q["question"].replace("{", "{{").replace("}", "}}"))
        elif (t := detemplate(q["question"], params)) is not None:
            add(q["template"], t)
    return out


def pick(name: str, real: dict[str, list[Any]], rng: random.Random, synthetic_share: float) -> Any:
    if name == "n":
        return rng.choice([3, 5, 10]) if rng.random() < 0.5 else rng.randint(2, 25)
    pool = real.get(name) or []
    if name in SYNTHETIC and (not pool or rng.random() < synthetic_share):
        return SYNTHETIC[name](rng)
    if not pool:
        raise LookupError(name)
    return rng.choice(pool)


def make_example(tid: str, question: str, params: dict[str, Any]) -> dict:
    if tid in NO_SQL:
        return {"template": tid, "question": question, "params": params, "reply": NO_SQL[tid]}
    return {"template": tid, "question": question, "params": params,
            "sql": render_sql(tid, params), "intro": intro_text(tid, params)}


# How people wrap a request in a chat box: "can you list the items", "which items are low, thanks".
# A command takes "can you ..."; a question doesn't ("could you which products ..." is not English).
COMMAND_OPENERS = ["can you ", "could you ", "please ", "pls ", "hey, can you ", "I need you to "]
QUESTION_OPENERS = ["hey, ", "hi, ", "quick question: ", "tell me, ", "ok, "]
SHORT_OPENERS = ["hey, ", "hi, ", "ok, "]   # before a bare phrase: "hey, customer list"
CLOSERS = [" please", " for me", ", thanks", " pls", " from the database", " in the system", " right now"]
_COMMAND = re.compile(r"^(list|show|give|display|count|break|tell|get|find|send)\b", re.I)
_QUESTION = re.compile(r"^(what|which|who|whom|how|when|where|why|is|are|do|does|did|has|have)\b", re.I)
_ALREADY = re.compile(r"^(can|could|would|please|pls|hey|hi|hello|ok|i want|i need|tell me)\b", re.I)


def casual(question: str, rng: random.Random, lower_first: bool = True) -> str:
    """The same request in everyday chat form; the words that carry the meaning are unchanged (a name at the
    start keeps its capital: the SQL copies it as typed)."""
    q = question.rstrip("?.! ")
    if rng.random() < 0.6 and not _ALREADY.match(q):
        opener = rng.choice(COMMAND_OPENERS if _COMMAND.match(q) else
                            QUESTION_OPENERS if _QUESTION.match(q) else SHORT_OPENERS)
        q = opener + (q[:1].lower() + q[1:] if lower_first else q)
    if rng.random() < 0.5:
        closer = rng.choice(CLOSERS)
        if not any(c.strip(" ,") in q.lower() for c in (closer, "database", "system")) or closer in (
                " please", ", thanks", " pls"):
            q += closer
    return q + rng.choice(["", "?", "?", "."])


def variants(tid: str, wording: str, real: dict[str, list[Any]], n: int, rng: random.Random,
             synthetic_share: float, relative_share: float = 0.35, fixed: int = 12) -> list[dict]:
    """Up to `n` distinct questions from one wording (`fixed` for a wording without placeholders), some
    lower-cased, without the final '?', or wrapped in everyday chat ("can you ... please")."""
    names = placeholders(wording)
    out, seen = [], set()
    for _ in range(n * 4 if names else fixed * 4):
        if len(out) >= (n if names else fixed):
            break
        try:
            params = {k: pick(k, real, rng, synthetic_share) for k in dict.fromkeys(names) if k != "year"}
        except LookupError:
            return []  # e.g. no orders yet, so no statuses
        r = rng.random()
        if r < 0.15 and "status" not in params:  # ILIKE ignores case; `status =` doesn't
            params = {k: v.lower() if isinstance(v, str) else v for k, v in params.items()}
        if "year" in names and tid in GOLD and rng.random() < relative_share:
            ex = relative_year(tid, wording, params, rng.choice(["this", "last"]), rng)
        else:
            if "year" in names:
                params["year"] = pick("year", real, rng, synthetic_share)
            ex = make_example(tid, wording.format(**params), params)
        if r < 0.15 and "status" not in params:
            ex["question"] = ex["question"].lower()
        elif r < 0.3:
            ex["question"] = ex["question"].rstrip("?.! ")
        elif r < (0.75 if not names else 0.5):
            ex["question"] = casual(ex["question"], rng, lower_first=not wording.startswith("{"))
        key = norm_question(ex["question"])
        if key not in seen:
            seen.add(key)
            out.append(ex)
    return out


def split_wordings(items: list[tuple[str, str]], val_fraction: float, rng: random.Random
                   ) -> tuple[list[tuple[str, str]], list[tuple[str, str]]]:
    """Hold out a share of each template's wordings; every template keeps at least one for training."""
    by_tid: dict[str, list[tuple[str, str]]] = defaultdict(list)
    for item in items:
        by_tid[item[0]].append(item)
    train, val = [], []
    for tid in sorted(by_tid):
        group = by_tid[tid][:]
        rng.shuffle(group)
        k = min(len(group) - 1, round(len(group) * val_fraction))
        val += group[:k]
        train += group[k:]
    return train, val


def build(questions: list[dict], real: dict[str, list[Any]], *, per_wording: int, val_fraction: float,
          synthetic_share: float, exclude: set[str], seed: int, holdout_chat: bool = False,
          maths_per_wording: int = 60, holdout_maths: bool = False,
          train_on_all: bool = False) -> tuple[list[dict], list[dict], dict]:
    rng = random.Random(seed)
    items = [w for w in wordings(questions) if w[0] not in exclude]
    train_w, val_w = split_wordings(items, val_fraction, rng)
    train = [ex for tid, w in train_w for ex in variants(tid, w, real, per_wording, rng, synthetic_share)]
    seen = {norm_question(ex["question"]) for ex in train}
    val = [ex for tid, w in val_w for ex in variants(tid, w, real, max(2, per_wording // 8), rng, synthetic_share)
           if norm_question(ex["question"]) not in seen]
    ot_train, ot_val = off_topic(max(val_fraction, 0.2) if val_fraction else 0.0, rng)
    if train_on_all:  # the model to serve: it also learns the held-out wordings (val then only tracks progress)
        train += [ex for tid, w in val_w for ex in variants(tid, w, real, per_wording, rng, synthetic_share)]
        ot_train = ot_train + ot_val
    # Small talk: by default every wording is trained on (a from-scratch model can't guess an unseen word like
    # "yo"); holdout_chat measures how it does on wordings it never saw instead.
    chat_train, chat_val = chat(max(val_fraction, 0.2) if val_fraction and holdout_chat else 0.0, rng)
    calc_train, calc_val = maths.examples(maths_per_wording, max(val_fraction, 0.15) if val_fraction else 0.0, rng,
                                          holdout_wordings=holdout_maths)
    train, val = train + ot_train + chat_train + calc_train, val + ot_val + chat_val + calc_val
    add_history(train, rng)
    add_history(val, rng)
    rng.shuffle(train)
    stats = {"wordings": len(items), "train_wordings": len(train_w), "val_wordings": len(val_w),
             "templates": len({t for t, _ in items}), "train": len(train), "val": len(val),
             "excluded_templates": sorted(exclude), "train_on_all": train_on_all}
    return train, val, stats


def assistant_text(ex: dict, rng: random.Random) -> str:
    """What the chat showed for an earlier turn (the final answer, not the SQL)."""
    if ex.get("sql"):
        return f"{ex['intro']}: **{rng.randint(1, 99999):,}**."
    if ex.get("calc"):
        return maths.answer(ex["calc"])
    return ex["reply"]


def add_history(examples: list[dict], rng: random.Random, share: float = 0.5, max_turns: int = 2) -> None:
    """Give `share` of the examples 1-`max_turns` random earlier turns, so the model learns that the latest
    question decides what to do, whatever came before (without this, any history derails it into chit-chat)."""
    pool = examples[:]
    for ex in examples:
        if rng.random() < share:
            ex["history"] = [(o["question"], assistant_text(o, rng))
                             for o in rng.sample(pool, rng.randint(1, max_turns))]


def real_values_from_questions(questions: list[dict]) -> dict[str, list[Any]]:
    pools: dict[str, set] = defaultdict(set)
    for q in questions:
        for k, v in (q.get("params") or {}).items():
            if k != "n":
                pools[k].add(v)
    return {k: sorted(v, key=str) for k, v in pools.items()}


async def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--org-id", type=UUID, default=DEMO_ORG)
    ap.add_argument("--per-wording", type=int, default=40, help="questions per wording that has placeholders")
    ap.add_argument("--val-fraction", type=float, default=0.15)
    ap.add_argument("--synthetic-share", type=float, default=0.4, help="share of made-up names/cities/years")
    ap.add_argument("--maths-per-wording", type=int, default=60)
    ap.add_argument("--holdout-maths", action="store_true",
                    help="hold out whole maths wordings to measure them (the served model then lacks them)")
    ap.add_argument("--strict", action="store_true",
                    help="leave out the LoRA validation templates (data/val.jsonl) to compare with erp-sql")
    ap.add_argument("--no-db", action="store_true", help="take real values from data/questions.jsonl instead")
    ap.add_argument("--holdout-chat", action="store_true",
                    help="hold out some small-talk wordings to measure them (the served model then lacks them)")
    ap.add_argument("--train-on-all", action="store_true",
                    help="also train on the held-out wordings: for the model you serve (its val score is then "
                         "optimistic, so measure without this flag first)")
    ap.add_argument("--seed", type=int, default=13)
    args = ap.parse_args()

    questions = read_jsonl(QUESTIONS)
    if args.no_db:
        real = real_values_from_questions(questions)
    else:
        executor = await connect()
        try:
            real = await sample_values(executor, args.org_id)
        finally:
            await executor.close()
    print("Real values:", {k: len(v) for k, v in real.items()})

    exclude = {r["template"] for r in read_jsonl(VAL)} if args.strict else set()
    if args.strict and not exclude:
        raise SystemExit(f"--strict needs {VAL}: run `python -m erp_ml.dataset` first.")
    train, val, stats = build(questions, real, per_wording=args.per_wording, val_fraction=args.val_fraction,
                              synthetic_share=args.synthetic_share, exclude=exclude, seed=args.seed,
                              holdout_chat=args.holdout_chat, maths_per_wording=args.maths_per_wording,
                              holdout_maths=args.holdout_maths, train_on_all=args.train_on_all)
    SCRATCH_DATA.mkdir(parents=True, exist_ok=True)
    write_jsonl(TRAIN_PATH, train)
    write_jsonl(VAL_PATH, val)

    stats["per_template"] = dict(Counter(ex["template"] for ex in train))
    (SCRATCH_DATA / "stats.json").write_text(json.dumps(stats, indent=2), encoding="utf-8")
    print(f"{stats['wordings']} wordings of {stats['templates']} templates "
          f"({stats['train_wordings']} train / {stats['val_wordings']} held out)")
    print(f"Wrote {len(train)} training and {len(val)} validation examples to {SCRATCH_DATA} "
          f"({sum(1 for ex in train if ex.get('calc'))} maths, {sum(1 for ex in train if ex.get('reply'))} replies)")


if __name__ == "__main__":
    asyncio.run(main())
