"""erp-tiny (the from-scratch model) without a GPU, a database or downloads: tiny models, fake values."""
import json
import random
import re
import sys
from pathlib import Path

import numpy as np
import pytest
import torch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from erp_ml.gold import GOLD, NO_SQL  # noqa: E402
from erp_ml.scratch import maths  # noqa: E402
from erp_ml.scratch.__main__ import plan  # noqa: E402
from erp_ml.scratch.corpus import encode_docs  # noqa: E402
from erp_ml.scratch.data import (  # noqa: E402
    CHAT, OFF_TOPIC, OFF_TOPIC_REPLY, build, chat, detemplate, relative_year, variants, wordings)
from erp_ml.scratch.generate import Prediction, predict_batch  # noqa: E402
from erp_ml.scratch.model import Config, Rotary, TinyGPT  # noqa: E402
from erp_ml.scratch.publish import check_quality  # noqa: E402
from erp_ml.scratch.serve import (  # noqa: E402
    NOT_SURE, QUERY_FAILED, cached, create_app, grounded, history_of, respond)
from erp_ml.scratch.tokenizer import ASSISTANT, CALC, DOC, EOS, INTRO, PAD, SQL, USER, Codec, train_tokenizer  # noqa
from erp_ml.scratch.train import batch_tensors, is_right, loss_of  # noqa: E402

from app.sql_guard import ALLOWED_TABLES, validate_sql  # noqa: E402

REAL = {"city": ["Pune", "Mumbai"], "customer": ["Customer 3", "Customer 116"], "product": ["Product 7"],
        "category": ["Furniture"], "status": ["Shipped", "Pending"], "year": [2024, 2025]}


# ---------- data ----------
def test_detemplate_turns_values_back_into_placeholders():
    assert detemplate("How many clients are in pune?", {"city": "Pune"}) == "How many clients are in {city}?"
    assert detemplate("Orders by Customer 10, top 10", {"customer": "Customer 10", "n": 10}) == \
        "Orders by {customer}, top {n}"


@pytest.mark.parametrize("question,params", [
    ("Customers in Pune and Pune again", {"city": "Pune"}),   # twice: ambiguous
    ("Customers in Mumbai", {"city": "Pune"}),                 # missing
    ("Customers in Punekar", {"city": "Pune"}),                # only inside another word
])
def test_detemplate_rejects_ambiguous_rewordings(question, params):
    assert detemplate(question, params) is None


def test_wordings_include_templates_and_rewordings():
    qs = [{"template": "cust_city", "question": "Clients located in Pune?", "params": {"city": "Pune"},
           "paraphrase": True}]
    found = wordings(qs)
    assert ("cust_city", "Clients located in {city}?") in found
    assert all(tid in GOLD or tid in NO_SQL for tid, _ in found)


def test_variants_copy_values_into_valid_sql():
    exs = variants("ord_customer_total", "How much has {customer} spent?", REAL, 30, random.Random(0), 0.5)
    assert len(exs) >= 20
    for ex in exs:
        assert ex["params"]["customer"].lower() in ex["question"].lower()
        validate_sql(ex["sql"], 500, ALLOWED_TABLES)  # every target passes the chat's guard
    assert any("''" in ex["sql"] for ex in variants("ord_customer_total", "{customer}?", REAL, 300,
                                                     random.Random(1), 1.0)), "apostrophes get escaped"


def test_relative_years_use_todays_date():
    ex = relative_year("ord_revenue_year", "What is revenue of {year}?", {}, "this", random.Random(0))
    assert "year" in ex["question"] and not any(c.isdigit() for c in ex["question"])
    assert "= EXTRACT(YEAR FROM CURRENT_DATE)" in ex["sql"] and ex["intro"].startswith("Revenue this year")
    last = relative_year("cust_new_year", "New customers in {year}", {}, "last", random.Random(1))
    assert "(EXTRACT(YEAR FROM CURRENT_DATE) - 1)" in last["sql"]
    for e in (ex, last):
        validate_sql(e["sql"], 500, ALLOWED_TABLES)


def test_replies_are_text_and_held_out_sets_dont_overlap():
    train, val, _ = build([], REAL, per_wording=4, val_fraction=0.3, synthetic_share=0.4, exclude={"si_tax"},
                          seed=1, holdout_chat=True, maths_per_wording=3)
    assert "si_tax" not in {ex["template"] for ex in train + val}
    assert not {ex["question"].lower() for ex in val} & {ex["question"].lower() for ex in train}
    hello = [ex for ex in train + val if ex["template"] == "chat_greet"]
    assert hello and all(ex["reply"] in CHAT["chat_greet"][0] for ex in hello)
    assert all(ex["reply"] == OFF_TOPIC_REPLY for ex in train if ex["template"] == OFF_TOPIC)
    assert any(ex.get("calc") for ex in train) and any(ex.get("calc") for ex in val)
    assert {"chat_greet"} <= {ex["template"] for ex in val}


def test_small_talk_trains_on_every_wording_by_default():
    train, val = chat(0.0, random.Random(0))
    assert not val and {ex["question"] for ex in train} >= {"hello", "yo", "thanks"}


# ---------- maths ----------
@pytest.mark.parametrize("expr,value", [("2400 * 15 / 100", 360), ("1250 * (100 + 18) / 100", 1475),
                                        ("(3 + 4) * 2", 14), ("2 ** 10", 1024), ("-5 + 2", -3), ("7 % 3", 1)])
def test_calculator(expr, value):
    assert maths.evaluate(expr) == value


@pytest.mark.parametrize("expr", ["__import__('os')", "open('x')", "2 ** 100", "1 / 0", "9" * 300, "a + 1",
                                  "[1, 2]", "lambda: 1"])
def test_calculator_refuses_anything_but_arithmetic(expr):
    with pytest.raises(maths.CalcError):
        maths.evaluate(expr)


def test_calculator_answers_and_grounding():
    assert maths.answer("1250 * (100 + 18) / 100") == "1250 × (100 + 18) / 100 = **1,475**"
    assert maths.format_number(12345678.5) == "1,23,45,678.5" and maths.format_number(0.1 + 0.2) == "0.3"
    assert maths.grounded("2400 * 15 / 100", "what is 15% of 2,400")
    assert not maths.grounded("2400 * 16 / 100", "what is 15% of 2,400")


def test_maths_examples_copy_the_numbers():
    train, val = maths.examples(5, 0.2, random.Random(0))
    assert train and val and not {ex["question"] for ex in train} & {ex["question"] for ex in val}
    for ex in train + val:
        assert maths.grounded(ex["calc"], ex["question"]), ex
        maths.evaluate(ex["calc"])
    shape = lambda q: re.sub(r"[\d,.]+", "N", q.lower())  # noqa: E731
    assert {shape(ex["question"]) for ex in val} <= {shape(ex["question"]) for ex in train}  # new numbers only
    train, val = maths.examples(5, 0.2, random.Random(0), holdout_wordings=True)
    assert {shape(ex["question"]) for ex in val} - {shape(ex["question"]) for ex in train}  # unseen wordings


# ---------- tokenizer + chat format ----------
@pytest.fixture(scope="module")
def codec():
    train, _, _ = build([], REAL, per_wording=3, val_fraction=0.0, synthetic_share=0.4, exclude=set(), seed=0,
                        maths_per_wording=2)
    texts = [t for ex in train for t in (ex["question"], ex.get("sql"), ex.get("intro"), ex.get("reply"),
                                         ex.get("calc")) if t]
    texts += ["Once upon a time there was a little cat.", "How was your weekend? It was lovely, thanks."]
    return Codec(train_tokenizer(texts, 800)), train


@pytest.mark.parametrize("text", ["SELECT COUNT(*) FROM customers WHERE name ILIKE 'D''Souza & Co 987'",
                                  "Total stock value (₹) in 2031?", "  spaces  and\ttabs "])
def test_tokenizer_round_trips_anything(codec, text):
    c, _ = codec
    assert c.decode(c.encode(text)) == text


def test_digits_are_single_tokens(codec):
    c, _ = codec
    assert len(c.encode("Customer 9876")) == len(c.encode("Customer ")) + 4


def test_prompt_keeps_recent_history_within_budget(codec):
    c, _ = codec
    hist = [("hello", "Hi there!"), ("how are you", "I'm good, thank you!")]
    p = c.prompt("thanks", hist)
    assert p.count(c.id[USER]) == 3 and p[-1] == c.id[ASSISTANT]
    short = c.prompt("thanks", hist, max_len=len(c.turn("thanks")) + len(c.turn(*hist[-1])))
    assert short.count(c.id[USER]) == 2  # the oldest turn is dropped first


def test_parse_each_kind(codec):
    c, _ = codec
    assert c.parse(c.target({"sql": "SELECT 1", "intro": "One"})).sql == "SELECT 1"
    assert c.parse(c.target({"calc": "2 + 2"})).expr == "2 + 2"
    assert c.parse(c.target({"reply": "Hello there!"})).text == "Hello there!"
    assert c.parse(c.target({"sql": "SELECT 1", "intro": "x"})[:-1]).kind == "invalid"   # never finished
    assert c.parse([c.id[INTRO], c.id[EOS]]).kind == "invalid"
    assert c.parse([c.id[CALC], c.id[SQL], c.id[EOS]]).kind == "invalid"


def test_corpus_formats_stories_and_conversations(codec):
    c, _ = codec
    story = encode_docs(c, ["Once upon a time"])
    assert story[0] == c.id[DOC] and c.decode(story[1:]) == "Once upon a time"
    talk = encode_docs(c, [["Hi!", "Hello.", "Bye.", "See you.", "unanswered"]])
    assert talk[0] == c.id[DOC]
    assert talk.count(c.id[USER]) == 2 and talk.count(c.id[ASSISTANT]) == 2 and talk.count(c.id[EOS]) == 2
    assert np.asarray(talk, dtype=np.uint16).max() < c.vocab_size


# ---------- model ----------
def test_loss_only_on_what_the_model_writes(codec):
    c, train = codec
    ids, start = c.example(train[0])
    x, y = batch_tensors([(ids, start), (ids[:start + 2], start)], c.id[PAD], "cpu")
    assert (y[0, :start - 1] == -100).all() and y[0, start - 1] == ids[start]
    assert (y[1, start + 1:] == -100).all()


@pytest.mark.parametrize("arch", [{}, {"pos": "learned", "norm": "layer"}], ids=["rope-rms", "legacy"])
def test_kv_cache_matches_full_recompute(codec, arch):
    c, train = codec
    torch.manual_seed(0)
    model = TinyGPT(Config(vocab=c.vocab_size, ctx=128, d=32, layers=2, heads=4, dropout=0.0, **arch)).eval()
    prompt = torch.tensor([c.prompt(train[0]["question"])])
    out, conf = model.generate(prompt, eos=-1, max_new=12)  # never stops early
    seq = prompt
    for _ in range(12):  # no cache: run the whole sequence every step
        nxt = model(seq)[0][:, -1].argmax(-1, keepdim=True)
        seq = torch.cat([seq, nxt], 1)
    assert out[0] == seq[0, prompt.size(1):].tolist()
    assert 0 < conf[0] <= 1


def test_rotary_scores_depend_only_on_distance():
    rope = Rotary(head_dim=8, ctx=64, base=10000.0)
    torch.manual_seed(0)
    q, k = torch.randn(1, 1, 1, 8), torch.randn(1, 1, 1, 8)
    def score(m, n):
        return float((rope(q, m) * rope(k, n)).sum())
    assert score(3, 1) == pytest.approx(score(20, 18), abs=1e-5)
    assert score(3, 1) != pytest.approx(score(3, 2), abs=1e-3)
    assert torch.allclose(rope(q, 0), q)  # position 0 is not rotated


def test_old_checkpoints_load_as_the_gpt2_architecture():
    legacy = {"vocab": 50, "ctx": 32, "d": 16, "layers": 1, "heads": 2, "dropout": 0.0}  # saved before pos / norm
    old = TinyGPT(Config.from_dict(legacy))
    assert old.config.pos == "learned" and old.config.norm == "layer"
    assert "pos.weight" in old.state_dict() and "ln.bias" in old.state_dict()
    old.load_state_dict(TinyGPT(Config(**legacy, pos="learned", norm="layer")).state_dict())  # same weights
    new = TinyGPT(Config(**{k: v for k, v in legacy.items()}))
    keys = set(new.state_dict())
    assert "pos.weight" not in keys and "ln.bias" not in keys and "ln.weight" in keys
    assert not any("rope" in k for k in keys)  # rotary tables are not weights
    assert Config.from_dict(new.config.to_dict()) == new.config
    with pytest.raises(ValueError):
        Config(vocab=50, d=15, heads=3)  # RoPE rotates pairs: the head size (5) must be even
    Config(vocab=50, d=15, heads=3, pos="learned")  # fine without RoPE


def test_sampling_only_for_text_rows(codec):
    c, train = codec
    torch.manual_seed(0)
    model = TinyGPT(Config(vocab=c.vocab_size, ctx=128, d=32, layers=2, heads=4, dropout=0.0)).eval()
    prompt = torch.tensor([c.prompt(train[0]["question"])] * 4)
    greedy, _ = model.generate(prompt, eos=-1, max_new=10)
    everything = frozenset(range(c.vocab_size))  # every first token counts as "structured" -> stays greedy
    same, _ = model.generate(prompt, eos=-1, max_new=10, temperature=1.0, structured=everything)
    assert same == greedy
    torch.manual_seed(1)
    sampled, _ = model.generate(prompt, eos=-1, max_new=10, temperature=5.0)
    assert any(s != greedy[0] for s in sampled) and all(s[0] == greedy[0][0] for s in sampled)


def test_a_tiny_model_learns_a_few_examples(codec):
    c, train = codec
    data = [{**next(ex for ex in train if ex.get(k)), "history": None} for k in ("sql", "calc", "reply")]
    torch.manual_seed(0)
    model = TinyGPT(Config(vocab=c.vocab_size, ctx=256, d=64, layers=2, heads=4, dropout=0.0))
    opt = torch.optim.AdamW(model.parameters(), lr=3e-3)
    x, y = batch_tensors([c.example(ex) for ex in data], c.id[PAD], "cpu")
    for _ in range(150):
        model.train()
        loss = loss_of(model, x, y)
        opt.zero_grad()
        loss.backward()
        opt.step()
    preds = predict_batch(model, c, [ex["question"] for ex in data], "cpu")
    assert [p.kind for p in preds] == ["sql", "calc", "text"]
    assert all(is_right(ex, p) for ex, p in zip(data, preds))


# ---------- server ----------
def pred(kind="sql", conf=0.9, **kw):
    return Prediction(kind, kw.get("sql", ""), kw.get("intro", ""), kw.get("expr", ""), kw.get("text", ""),
                      confidence=conf)


USER_MSGS = [{"role": "system", "content": "schema..."}, {"role": "user", "content": "How many customers in Pune?"}]


def answer(messages, p, min_conf=0.6):
    return respond(messages, lambda q, h: p, min_conf)["choices"][0]["message"]


def test_turn_one_calls_run_sql():
    msg = answer(USER_MSGS, pred(sql="SELECT 1 FROM customers WHERE city ILIKE 'Pune'", intro="Customers in Pune"))
    call = msg["tool_calls"][0]
    assert call["function"]["name"] == "run_sql"
    assert json.loads(call["function"]["arguments"])["sql"].endswith("'Pune'")


def test_turn_two_answers_from_the_rows():
    tool = {"role": "tool", "tool_call_id": "c1",
            "content": json.dumps({"columns": ["customers"], "row_count": 1, "rows": [[12]]})}
    msgs = [*USER_MSGS, {"role": "assistant", "content": "", "tool_calls": [{"id": "c1"}]}, tool]
    assert answer(msgs, pred(sql="SELECT 1", intro="Customers in Pune"))["content"] == "Customers in Pune: **12**."
    miscopied = [{"role": "user", "content": "What has Customer 55 spent?"}, *msgs[2:]]
    assert answer(miscopied, pred(sql="SELECT 1", intro="Customer 5 has spent"))["content"] == \
        "Here's what I found: **12**."
    failed = [*msgs[:-1], {**tool, "content": "REJECTED: not allowed"}]
    assert answer(failed, pred(sql="x"))["content"] == QUERY_FAILED


def test_maths_is_computed_by_python():
    msgs = [{"role": "user", "content": "what is 15% of 2,400?"}]
    assert answer(msgs, pred("calc", expr="2400 * 15 / 100"))["content"] == "2400 × 15 / 100 = **360**"
    assert answer(msgs, pred("calc", expr="2400 * 16 / 100"))["content"] == NOT_SURE   # 16 was never typed
    assert answer([{"role": "user", "content": "1 / 0"}], pred("calc", expr="1 / 0"))["content"].startswith(
        "I couldn't work that out")


def test_text_replies_and_unsure_answers():
    assert answer(USER_MSGS, pred("text", text="Hello there!"))["content"] == "Hello there!"
    assert answer(USER_MSGS, pred(conf=0.3, sql="SELECT 1"))["content"] == NOT_SURE
    assert answer(USER_MSGS, pred("invalid"))["content"] == NOT_SURE
    broken = "SELECT name FROM products WHERE name ILIKE 'brass ORDER BY unit_price DESC LIMIT 10"
    assert answer([{"role": "user", "content": "weather?"}], pred(sql=broken))["content"] == NOT_SURE
    leave = [{"role": "user", "content": "staff on leave"}]
    assert answer(leave, pred(sql="SELECT 1 FROM customers WHERE city ILIKE 'Rajkot'"))["content"] == NOT_SURE


def test_history_skips_system_and_tool_messages():
    msgs = [{"role": "system", "content": "schema"}, {"role": "user", "content": "hello"},
            {"role": "assistant", "content": "Hi!"}, {"role": "user", "content": "customers in Pune"},
            {"role": "assistant", "content": "", "tool_calls": [{"id": "c"}]}, {"role": "tool", "content": "{}"},
            {"role": "assistant", "content": "Customers in Pune: **40**."}]
    assert history_of(msgs) == [("hello", "Hi!"), ("customers in Pune", "Customers in Pune: **40**.")]
    seen = {}
    respond([*msgs, {"role": "user", "content": "thanks"}], lambda q, h: seen.update(q=q, h=h) or pred("text",
                                                                                                    text="ok"), 0.6)
    assert seen == {"q": "thanks", "h": history_of(msgs)}


def test_history_cannot_derail_a_data_question():
    msgs = [{"role": "user", "content": "hello"}, {"role": "assistant", "content": "Hi!"},
            {"role": "user", "content": "customers in Pune"}]
    sql = pred(sql="SELECT 1 FROM customers WHERE city ILIKE 'Pune'")
    r = respond(msgs, lambda q, h: pred("text", text="rambling") if h else sql, 0.6)
    assert r["choices"][0]["message"]["tool_calls"]
    chat_only = respond(msgs[:1] + msgs[1:2] + [{"role": "user", "content": "thanks"}],
                        lambda q, h: pred("text", text="with history" if h else "alone"), 0.6)
    assert chat_only["choices"][0]["message"]["content"] == "with history"


def test_examples_with_history_fit_and_end_with_the_question(codec):
    c, _ = codec
    ex = {"question": "customers in Pune", "sql": "SELECT 1", "intro": "x",
          "history": [["hello", "Hi there! " * 200], ["thanks", "You're welcome!"]]}
    ids, start = c.example(ex, max_prompt=60)
    assert start <= 60 and ids[start - 1] == c.id[ASSISTANT]
    assert c.decode(ids[:start]).count("customers in Pune") == 1


def test_invented_names_are_not_run():
    assert grounded("SELECT 1 FROM customers WHERE city ILIKE 'Pune'", "customers in pune?")
    assert grounded("SELECT 1 FROM customers WHERE name ILIKE 'D''Souza Traders'", "D'Souza Traders orders")
    assert not grounded("SELECT 1 FROM customers c WHERE c.name ILIKE 'Customer 5'", "What has Customer 55 spent?")
    assert not grounded("SELECT 1 FROM orders WHERE EXTRACT(YEAR FROM ordered_at) = 2024", "revenue last year")
    assert grounded("SELECT 1 FROM orders WHERE EXTRACT(YEAR FROM ordered_at) = EXTRACT(YEAR FROM CURRENT_DATE)",
                    "revenue this year")


def test_cache_reuses_sql_and_maths_but_not_chat():
    calls = []

    def predict(q, h):
        calls.append(q)
        return pred("text", text="hi") if q == "hello" else pred(sql="SELECT 1")
    run = cached(predict, size=2)
    run("customers in Pune", [])
    run("customers in Pune", [])            # turn 2 of the same question: no second generation
    run("hello", [])
    run("hello", [])                        # sampled replies are generated every time
    assert calls == ["customers in Pune", "hello", "hello"]
    run("a", [])
    run("b", [])
    run("customers in Pune", [])            # evicted (size 2)
    assert calls[-1] == "customers in Pune"


def test_openai_client_understands_the_server():
    from fastapi.testclient import TestClient
    from openai.types.chat import ChatCompletion

    app = create_app(lambda q, h: pred(sql="SELECT 1", intro="x"), api_key="k")
    client = TestClient(app)
    assert client.post("/v1/chat/completions", json={"messages": USER_MSGS}).status_code == 401
    r = client.post("/v1/chat/completions", json={"model": "erp-tiny", "messages": USER_MSGS},
                    headers={"Authorization": "Bearer k"})
    parsed = ChatCompletion.model_validate(r.json())
    assert parsed.choices[0].message.tool_calls[0].function.name == "run_sql"


def test_publish_quality_gate():
    assert not check_quality(None, 0.8)[0]
    assert not check_quality({"sql_execution_accuracy": None}, 0.8)[0]    # --no-db evaluation
    assert not check_quality({"sql_execution_accuracy": 0.7}, 0.8)[0]
    assert check_quality({"sql_execution_accuracy": 0.942}, 0.8)[0]


def test_pipeline_plan():
    full = [m for _, (m, *_) in plan("data", erp_only=False, no_db=False, strict=False)]
    assert full == ["erp_ml.scratch.data", "erp_ml.scratch.corpus", "erp_ml.scratch.pretrain",
                    "erp_ml.scratch.train", "erp_ml.scratch.evaluate"]
    quick = plan("data", erp_only=True, no_db=True, strict=False)
    assert "erp_ml.scratch.pretrain" not in [m for _, (m, *_) in quick]
    assert ("corpus", ["erp_ml.scratch.corpus", "--erp-only"]) in quick


def test_fixed_wordings_get_casual_variants_and_names_keep_their_case():
    import random as _random

    from erp_ml.scratch.data import COMMAND_OPENERS, casual, variants

    rng = _random.Random(1)
    out = variants("prod_list", "List all items.", {}, 40, rng, 0.0)
    assert len(out) >= 8 and all(ex["sql"].startswith("SELECT sku, name") for ex in out)
    starts = tuple(o.lower() for o in COMMAND_OPENERS)
    assert any(ex["question"].lower().startswith(starts) for ex in out)
    assert not any(ex["question"].lower().startswith(("quick question", "tell me,")) for ex in out)
    for _ in range(50):
        assert "Product 64" in casual("Product 64 price?", rng, lower_first=False)


def test_train_on_all_also_trains_the_held_out_wordings():
    from erp_ml.questions import TEMPLATES
    from erp_ml.scratch.data import build

    kw = dict(per_wording=4, val_fraction=0.15, synthetic_share=1.0, exclude=set(), seed=13, maths_per_wording=2)
    real = {"status": ["Paid"], "year": [2026]}
    _, val, _ = build([], real, **kw)
    train_all, _, stats = build([], real, **kw, train_on_all=True)
    held = {ex["template"] for ex in val if ex.get("sql")}
    trained = {(ex["template"], ex["question"].lower().rstrip("?.! ")) for ex in train_all}
    assert stats["train_on_all"] and held
    assert ("si_list", "list the sales invoices") in trained or all(
        t != "si_list" for t, w in TEMPLATES if w.lower().startswith("list the sales invoices"))
