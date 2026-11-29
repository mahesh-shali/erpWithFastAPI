"""Pipeline logic without a GPU, a database or an LLM: fakes stand in for all three.

    cd ml && .venv/Scripts/python -m pytest -q        # or with ai-service's venv: ../ai-service/.venv/Scripts/python -m pytest -q
"""
import json
import random
import sys
from pathlib import Path
from types import SimpleNamespace
from uuid import uuid4

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from erp_ml.collect import RecordingClient, is_clean, run_one  # noqa: E402
from erp_ml.dataset import assistant_spans, build, split, to_training_messages  # noqa: E402
from erp_ml.evaluate import covers_result, same_result  # noqa: E402
from erp_ml.export_ollama import modelfile  # noqa: E402
from erp_ml.questions import fill, placeholders  # noqa: E402
from erp_ml.train_lora import Collator, encode  # noqa: E402

from app.agent import NL2SQLAgent  # noqa: E402  (ai-service, put on sys.path by erp_ml.common)
from app.db import QueryResult  # noqa: E402


# ---------- fakes ----------
def reply(content=None, sql=None):
    calls = None
    if sql is not None:
        calls = [SimpleNamespace(id=f"call_{uuid4().hex[:6]}", type="function",
                                 function=SimpleNamespace(name="run_sql", arguments=json.dumps({"sql": sql})))]
    return SimpleNamespace(choices=[SimpleNamespace(message=SimpleNamespace(content=content, tool_calls=calls))])


class FakeLLM:
    def __init__(self, script):
        self.script = list(script)
        self.chat = SimpleNamespace(completions=self)

    async def create(self, **kw):
        return self.script.pop(0)


class FakeDb:
    async def run(self, sql, org_id):
        return QueryResult(["n"], [[42]])


# ---------- step 1: questions ----------
def test_fill_uses_sampled_values_and_skips_templates_without_data():
    templates = [("a", "How many customers in {city}?"), ("b", "Revenue in {year}?"), ("c", "Hello"),
                 ("d", "Top {n} items")]
    out = fill(templates, {"city": ["Pune", "Delhi"], "year": []}, per_template=5, rng=random.Random(1))
    by = {}
    for q in out:
        by.setdefault(q["template"], []).append(q["question"])
    assert sorted(by["a"]) == ["How many customers in Delhi?", "How many customers in Pune?"]
    assert "b" not in by                      # no years sampled
    assert by["c"] == ["Hello"]
    assert set(by["d"]) <= {"Top 3 items", "Top 5 items", "Top 10 items"}
    assert all(q["params"] == {"city": q["question"].split()[-1][:-1]} for q in out if q["template"] == "a")
    assert placeholders("x {city} {n}") == ["city", "n"]


# ---------- step 2: teacher runs ----------
async def test_run_one_records_the_whole_conversation():
    llm = FakeLLM([reply(sql="SELECT count(*) AS n FROM customers"), reply("You have 42 customers.")])

    def factory():
        rec = RecordingClient(llm)
        return NL2SQLAgent(rec, FakeDb(), model="teacher"), rec

    row = await run_one(factory, {"template": "cust_count", "question": "How many customers?"}, uuid4(),
                        frozenset({"customers"}))
    roles = [m["role"] for m in row["messages"]]
    assert roles == ["system", "system", "user", "assistant", "tool", "assistant"]
    assert row["messages"][-1] == {"role": "assistant", "content": "You have 42 customers."}
    assert row["rows"] == [[42]] and row["clean"] is True and "LIMIT" in row["sql"][0]


def test_unclean_conversations_are_detected():
    msgs = [{"role": "tool", "content": "REJECTED: only SELECT"}]
    assert not is_clean(msgs, "ok")
    assert not is_clean([], "")
    assert not is_clean([], "I couldn't complete that analysis")
    assert is_clean([{"role": "tool", "content": '{"columns": []}'}], "Done")


# ---------- step 3: dataset ----------
def conv(template, question, clean=True):
    return {"template": template, "question": question, "clean": clean, "sql": ["SELECT 1"], "columns": ["n"],
            "rows": [[1]], "messages": [
                {"role": "system", "content": "S"}, {"role": "user", "content": question},
                {"role": "assistant", "content": None, "tool_calls": [
                    {"id": "c1", "type": "function", "function": {"name": "run_sql", "arguments": '{"sql": "SELECT 1"}'}}]},
                {"role": "tool", "tool_call_id": "c1", "content": '{"rows": [[1]]}'},
                {"role": "assistant", "content": "One."}]}


def test_tool_call_arguments_become_dicts():
    msgs = to_training_messages(conv("t", "q")["messages"])
    assert msgs[2]["tool_calls"][0]["function"]["arguments"] == {"sql": "SELECT 1"}
    assert msgs[2]["content"] == ""


def test_build_keeps_clean_unique_and_holds_out_whole_templates():
    convs = [conv(f"t{i % 5}", f"question {i}") for i in range(20)]
    convs += [conv("t0", "QUESTION 0"), conv("t1", "bad", clean=False)]
    train, val, stats = build(convs, 0.2, seed=3)
    assert stats["clean_unique"] == 20 and len(train) + len(val) == 20
    assert not {r["template"] for r in train} & {r["template"] for r in val}
    assert val and train[0]["tools"][0]["function"]["name"] == "run_sql"
    assert train[0]["expected"]["rows"] == [[1]]


def test_split_with_one_template_puts_everything_in_train():
    train, val = split([{"template": "x"}] * 3, 0.5, random.Random(0))
    assert len(train) == 3 and val == []


def fake_render(msgs, add_generation_prompt):
    """A tiny ChatML-like template, prefix-stable like Qwen's."""
    text = "".join(f"<{m['role']}>{m.get('content') or json.dumps(m.get('tool_calls'))}</>" for m in msgs)
    return text + ("<assistant>" if add_generation_prompt else "")


def test_assistant_spans_cover_exactly_what_the_model_wrote():
    msgs = to_training_messages(conv("t", "q")["messages"])
    full, spans = assistant_spans(fake_render, msgs)
    learned = [full[s:e] for s, e in spans]
    assert learned[0].startswith('[{"id": "c1"') and learned[0].endswith("</>")
    assert learned[1] == "One.</>"
    assert all("<user>" not in t and "<tool>" not in t for t in learned)


def test_non_prefix_stable_templates_are_refused():
    def unstable(msgs, add_generation_prompt):
        return fake_render(msgs, add_generation_prompt) + ("" if add_generation_prompt else f"#{len(msgs)}")

    with pytest.raises(ValueError, match="prefix-stable"):
        assistant_spans(unstable, to_training_messages(conv("t", "q")["messages"]))


# ---------- step 4: training encoding (char-level fake tokenizer) ----------
class CharTokenizer:
    pad_token_id = 0

    def apply_chat_template(self, msgs, tools=None, tokenize=False, add_generation_prompt=False):
        return fake_render(msgs, add_generation_prompt)

    def __call__(self, text, add_special_tokens=False, return_offsets_mapping=False):
        return {"input_ids": [ord(c) for c in text], "offset_mapping": [(i, i + 1) for i in range(len(text))]}


def test_encode_learns_only_assistant_tokens_and_skips_long_examples():
    ex = {"messages": to_training_messages(conv("t", "q")["messages"]), "tools": []}
    enc = encode(CharTokenizer(), ex, max_len=10_000)
    learned = "".join(chr(t) for t in enc["labels"] if t != -100)
    assert "One.</>" in learned and "<user>" not in learned and '"rows"' not in learned
    assert encode(CharTokenizer(), ex, max_len=10) is None


def test_collator_pads_and_masks():
    torch = pytest.importorskip("torch")
    batch = Collator(0)([{"input_ids": [5, 6, 7], "labels": [-100, 6, 7]}, {"input_ids": [8], "labels": [8]}])
    assert batch["input_ids"].tolist() == [[5, 6, 7], [8, 0, 0]]
    assert batch["labels"].tolist() == [[-100, 6, 7], [8, -100, -100]]
    assert batch["attention_mask"].dtype == torch.long and batch["attention_mask"].tolist() == [[1, 1, 1], [1, 0, 0]]


# ---------- steps 5 and 6 ----------
def test_modelfile_points_at_the_merged_weights_with_a_larger_context():
    text = modelfile(Path("C:/x/erp-sql-merged"), "{{ .Prompt }}", 8192)
    assert text.startswith("FROM C:/x/erp-sql-merged\n")
    assert 'TEMPLATE """{{ .Prompt }}"""' in text and "PARAMETER num_ctx 8192" in text


def test_same_result_ignores_order_aliases_and_float_noise():
    assert same_result([["Pune", 40], ["Delhi", 12.004]], [[12.0, "delhi"], [40, "Pune "]])
    assert not same_result([["Pune", 40]], [["Pune", 41]])
    assert not same_result([["Pune", 40]], [["Pune", 40], ["Delhi", 1]])


# ---------- collect: rate limits ----------
def test_retry_after_waits_per_minute_limits_but_not_daily_ones():
    from erp_ml.collect import retry_after_seconds

    tpm = Exception("Rate limit reached ... on tokens per minute (TPM): Limit 8000 ... Please try again in 11.1375s.")
    assert retry_after_seconds(tpm) == pytest.approx(13.1375)
    assert retry_after_seconds(Exception("try again in 1m30.5s")) == pytest.approx(92.5)
    assert retry_after_seconds(Exception("try again in 7m12s")) is None           # too long to wait in-process
    assert retry_after_seconds(Exception("tokens per day (TPD): ... try again in 3.2s")) is None
    assert retry_after_seconds(Exception("rate limited")) == 15.0


# ---------- publish ----------
def test_quality_gate():
    from erp_ml.publish import check_quality

    reports = [{"model": "qwen2.5:1.5b", "execution_accuracy": 0.40}, {"model": "erp-sql", "execution_accuracy": 0.72}]
    assert check_quality(reports, "erp-sql", "qwen2.5:1.5b", 0.5)[0]
    assert not check_quality(reports, "erp-sql", "qwen2.5:1.5b", 0.8)[0]           # below the minimum
    worse = [{**reports[0], "execution_accuracy": 0.9}, reports[1]]
    ok, reason = check_quality(worse, "erp-sql", "qwen2.5:1.5b", 0.5)
    assert not ok and "worse than the base" in reason
    ok, reason = check_quality([], "erp-sql", "qwen2.5:1.5b", 0.5)
    assert not ok and "erp_ml.evaluate" in reason


def test_deployable_modelfile_points_at_the_bundled_weights():
    from erp_ml.publish import deployable_modelfile, gguf_blob

    src = ('# Modelfile generated by "ollama show"\n# To build a new Modelfile based on this, replace FROM with:\n'
           '# FROM erp-sql:latest\n\nFROM C:/Users/me/.ollama/models/blobs/sha256-abc\n'
           'TEMPLATE """{{ if .System }}FROM x{{ end }}"""\nPARAMETER num_ctx 8192\n')
    out = deployable_modelfile(src)
    assert out.startswith("FROM ./model.gguf\n")
    assert "sha256-abc" not in out and "#" not in out
    assert 'TEMPLATE """{{ if .System }}FROM x{{ end }}"""' in out and "PARAMETER num_ctx 8192" in out
    with pytest.raises(ValueError):
        deployable_modelfile("TEMPLATE x")
    with pytest.raises(SystemExit):
        gguf_blob(src)                                                             # blob not on this machine


# ---------- pipeline ----------
def test_pipeline_plan():
    from erp_ml.pipeline import plan

    assert [s[0] for s in plan("questions", "evaluate", None)] == [
        "questions", "synth", "dataset", "train", "export", "evaluate"]          # no Groq by default
    with_teacher = plan("questions", "dataset", None, teacher=True)
    assert [s[0] for s in with_teacher] == ["questions", "synth", "collect", "dataset"]
    assert with_teacher[-1][2] == ["--with-teacher"]
    assert [s[0] for s in plan("collect", "dataset", None)] == ["collect", "dataset"]  # named explicitly
    steps = plan("train", "evaluate", "me/erp-sql")
    assert [s[0] for s in steps] == ["train", "export", "evaluate", "publish"]
    assert steps[-1][2] == ["--repo", "me/erp-sql"]
    with pytest.raises(SystemExit):
        plan("dataset", "publish", None)                                           # publish needs a repo
    with pytest.raises(SystemExit):
        plan("export", "dataset", None)


def test_assistant_loss_equals_the_standard_loss_on_learned_tokens():
    import torch
    from peft import LoraConfig, get_peft_model
    from transformers import Qwen2Config, Qwen2ForCausalLM

    from erp_ml.train_lora import assistant_loss

    torch.manual_seed(0)
    cfg = Qwen2Config(vocab_size=97, hidden_size=32, intermediate_size=64, num_hidden_layers=2,
                      num_attention_heads=4, num_key_value_heads=2, max_position_embeddings=64)
    model = get_peft_model(Qwen2ForCausalLM(cfg), LoraConfig(r=4, target_modules=["q_proj", "v_proj"]))
    ids = torch.randint(0, 97, (2, 12))
    mask = torch.ones_like(ids)
    mask[1, 9:] = 0
    labels = torch.full_like(ids, -100)
    labels[0, 5:9] = ids[0, 5:9]
    labels[1, 3:7] = ids[1, 3:7]

    expected = model(input_ids=ids, attention_mask=mask, labels=labels).loss   # HF: mean over learned tokens
    got = assistant_loss(model.get_base_model(), ids, mask, labels)
    assert torch.allclose(got, expected, atol=1e-5)
    # Trainer with gradient accumulation passes the learned-token count of the whole accumulated batch
    n = int((labels[:, 1:] != -100).sum())
    assert torch.allclose(assistant_loss(model.get_base_model(), ids, mask, labels, n * 2), expected / 2, atol=1e-5)
    got.backward()                                                              # gradients reach the LoRA weights
    assert any(p.grad is not None for n_, p in model.named_parameters() if "lora_" in n_)


def test_covers_result_accepts_extra_columns_but_not_other_rows():
    expected = [["Laptop", 999.0], ["Desk", 450.5]]
    assert covers_result(expected, [["SKU-2", "desk", 450.50], ["SKU-1", "Laptop", 999]])  # extra sku, any order
    assert not covers_result(expected, [["SKU-1", "Laptop", 999]])                          # a row missing
    assert not covers_result(expected, [["Laptop", 999.0], ["Chair", 450.5]])               # a different row
    assert not covers_result([[3], [3]], [[3, "a"], [4, "b"]])                              # each row matched once
    assert covers_result([], [])


# ---------- step 2: gold answer key (no Groq) ----------
from erp_ml.gold import GOLD, NO_SQL, answer_from_result, format_value, render_sql  # noqa: E402
from erp_ml.questions import TEMPLATES, usable_rewording  # noqa: E402
from erp_ml.synth import mentions_result, run_one as synth_one  # noqa: E402


def test_every_template_has_gold_sql_that_passes_the_guard():
    from app.sql_guard import ALLOWED_TABLES, validate_sql

    ids = {tid for tid, _ in TEMPLATES}
    assert ids == set(GOLD) | set(NO_SQL), "add the missing template to gold.py (or remove the stale entry)"
    sample = {"city": "Pune", "category": "Apparel", "customer": "Customer 1", "product": "Product 2",
              "status": "Paid", "year": 2026, "n": 5}
    for tid in GOLD:
        validate_sql(render_sql(tid, sample), 500, ALLOWED_TABLES)       # raises if the guard would reject it


def test_gold_sql_escapes_values_and_never_uses_ids():
    sql = render_sql("prod_price", {"product": "O'Brien's Valve"})
    assert "ILIKE 'O''Brien''s Valve'" in sql
    assert all("_id = '" not in g.sql and "id = {" not in g.sql for g in GOLD.values())


def test_plain_answers():
    assert answer_from_result("Customers in Pune", ["customers"], [[40]]) == "Customers in Pune: **40**."
    assert answer_from_result("Revenue", ["revenue"], [[12345678.9]]) == "Revenue: **₹1,23,45,678.90**."
    assert answer_from_result("Price of Product 7", ["name", "unit_price"], [["Product 7", 10.0]]) ==         "Price of Product 7: **₹10.00**."
    assert answer_from_result("Admins", ["full_name"], []) == "Admins: none found."
    table = answer_from_result("Top", ["name", "units_sold"], [[f"P{i}", i] for i in range(25)], 25)
    assert table.startswith("Top (25):") and "| P19 | 19 |" in table and "P20" not in table
    assert "first 20 of 25" in table
    assert format_value("ordered_at", "2026-01-05T10:30:00+00:00") == "2026-01-05 10:30"
    assert format_value("payment_terms_days", 45) == "45"


async def test_synth_records_the_real_agent_conversation_with_gold_sql():
    class Db:
        sql = None

        async def run(self, sql, org_id):
            Db.sql = sql
            return QueryResult(["customers"], [[40]])

    item = {"template": "cust_city", "question": "How many customers in Pune?", "params": {"city": "Pune"}}
    row = await synth_one(item, Db(), uuid4(), frozenset({"customers"}))
    assert [m["role"] for m in row["messages"]] == ["system", "system", "user", "assistant", "tool", "assistant"]
    call = row["messages"][3]["tool_calls"][0]["function"]
    assert json.loads(call["arguments"])["sql"] == render_sql("cust_city", {"city": "Pune"})
    assert "ILIKE 'Pune'" in Db.sql and row["clean"] and row["answer"] == "Customers in Pune: **40**."


async def test_synth_answers_no_sql_questions_directly_and_flags_failing_sql():
    row = await synth_one({"template": "meta_orders_per_user", "question": "Orders per user?"}, FakeDb(), uuid4(),
                          None)
    assert row["sql"] == [] and row["answer"] == NO_SQL["meta_orders_per_user"] and row["clean"]

    class Broken:
        async def run(self, sql, org_id):
            from app.db import QueryError
            raise QueryError('column "nope" does not exist')

    bad = await synth_one({"template": "cust_count", "question": "How many customers?", "params": {}}, Broken(),
                          uuid4(), None)
    assert not bad["clean"]


def test_rewordings_must_keep_every_value():
    q = "How many customers in Pune?"
    assert usable_rewording(q, "How many clients are based in pune?", {"city": "Pune"})
    assert not usable_rewording(q, "How many clients are based in Mumbai?", {"city": "Pune"})
    assert not usable_rewording("Top 5 items", "Show the best items", {"n": 5})
    assert not usable_rewording("How many orders has Customer 86 placed?", "Customer 86 has placed 25 orders.",
                                {"customer": "Customer 86"})                            # invented number
    assert not usable_rewording("List the admins.", "列出管理员。", {})                   # switched language
    assert mentions_result("We have 1,234 customers.", ["n"], [[1234]])
    assert mentions_result("Revenue was ₹1,23,456.70", ["revenue"], [[123456.7]])
    assert not mentions_result("We have 99 customers.", ["n"], [[1234]])
