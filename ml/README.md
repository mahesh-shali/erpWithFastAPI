# ml/: train your own model on this ERP's data

Fine-tunes a small open LLM (Qwen2.5 1.5B Instruct) so it answers questions about **your** database by
writing SQL for **your** schema, then serves it with Ollama as the chat's **Local model**.

## What the model learns (and what it doesn't)

The model learns **how to ask your database**: table and column names, joins, business rules
("revenue excludes Cancelled orders"), your vocabulary ("items" = `products`), and the `run_sql` tool format.
It does **not** memorise rows. Data changes every day, so the facts always come from running the SQL, under
the same read-only role, row-level security and SQL guard as the chat.

Training data comes from **your own answer key**, not from another company's model: every question template
has one hand-written, correct SQL query in `gold.py`. `synth` runs each question through the real chat agent with
that query, on your database, under the same read-only role, RLS and SQL guard, and writes the answer from the
returned rows. Nothing leaves your machine, there's no API key or daily limit, and every example is right by
construction. (Earlier versions asked Groq instead; its answers had wrong queries marked as good, e.g. hard-coded
item ids, which is why "units of Product X sold" failed. That path still exists as an option: `--teacher`.)

```
questions.py      templates + real values from your DB (+ rewordings by your Ollama model)  data/questions.jsonl
gold.py           the answer key: correct SQL + answer wording per template
synth.py          runs each question's gold SQL through the real agent on your DB        data/gold.jsonl
collect.py        optional: Groq answers the questions too (--teacher)                   data/conversations.jsonl
dataset.py        clean conversations -> chat format; hold out whole templates           data/train.jsonl, val.jsonl
train_lora.py     LoRA on Qwen2.5-1.5B (4-bit base, GPU)                          outputs/erp-sql-lora/
export_ollama.py  merge -> Ollama model `erp-sql` (q4_K_M, ~1 GB)                 ollama list
evaluate.py       base vs fine-tuned: do their SQL results match the teacher's?  outputs/evaluation.json
publish.py        quality gate, then upload weights to a private Hugging Face repo  MODEL_URL for Render
pipeline.py       runs the steps above in order (--from / --to / --publish)
deploy/           the production model server (Ollama behind an authenticating proxy) for Render
```

## Install (once)

| What | Why | How |
|---|---|---|
| NVIDIA driver 550+ | GPU training (this repo was set up on an RTX 3060 Laptop, 6 GB) | `nvidia-smi` shows the driver version |
| [uv](https://docs.astral.sh/uv/) | Python 3.12 + packages (already installed here) | `pip install uv` |
| Python packages | PyTorch (CUDA 12.4), Transformers, PEFT, bitsandbytes + the AI service's packages | below |
| [Ollama](https://ollama.com/download) | Runs the trained model locally; the chat talks to it | installer, then `ollama --version` |
| The dev stack | Questions and SQL run against your Postgres | `./dev.sh`, or just `docker compose --profile localdb up -d postgres` |
| `ollama pull qwen2.5:1.5b` | Rewordings of the questions, and the base model to compare against | once |

```bash
cd ml
uv venv --python 3.12 .venv
uv pip install --python .venv -r requirements.txt --index-strategy unsafe-best-match   # ~3 GB (PyTorch)
.venv/Scripts/python -c "import torch; print(torch.cuda.is_available(), torch.cuda.get_device_name(0))"
.venv/Scripts/python -m pytest -q                                                       # pipeline tests
```

The scripts read `ai-service/.env` (DATABASE_URL; LOCAL_LLM_BASE_URL if Ollama isn't on localhost:11434), so make
sure it points at your **local** database, not production. Groq isn't needed.

## Run it

All commands from `ml/` with the venv's Python (`.venv/Scripts/python` on Windows, or activate it).

**One command** for everything up to the evaluation (stops at the first failing step; resume with `--from <step>`):

```bash
python -m erp_ml.pipeline --list                 # what each step does
python -m erp_ml.pipeline                        # questions, synth, dataset, train, export, evaluate
python -m erp_ml.pipeline --from train           # data already collected: retrain, export, evaluate
python -m erp_ml.pipeline --from train --publish <hf-user>/erp-sql   # ... and ship it if it passes the gate
```

**New data later** (new customers, items, invoices, or new templates in `questions.py`): run the pipeline again.
`questions` samples fresh values, `synth` re-runs the gold SQL on today's data (seconds), and the model is retrained.

Or step by step:

```bash
# 1. questions on the demo data (68 templates, ~170 wordings x up to 10 sampled values), + up to 2 rewordings
#    each by your local model (those that change a name, add a number or switch language are dropped) -> ~570
python -m erp_ml.questions --per-template 10 --paraphrases 2

# 2. The correct SQL for each, run through the real agent on your DB (seconds; fails loudly if a gold query breaks)
python -m erp_ml.synth                         # --answer-with local: let your Ollama model word the answers

# 3. Training/validation split
python -m erp_ml.dataset

# 4. Fine-tune (RTX 3060 6 GB: roughly 20-40 min for ~500 examples x 3 epochs)
python -m erp_ml.train_lora

# 5. Into Ollama as `erp-sql`
python -m erp_ml.export_ollama

# 6. Before vs after
python -m erp_ml.evaluate --model qwen2.5:1.5b --model erp-sql
```

Then use it in the app locally: in `ai-service/.env` set `LOCAL_LLM_BASE_URL=http://localhost:11434/v1` and
`LOCAL_LLM_MODEL=erp-sql`, restart `./dev.sh`, and pick **Local model** in the AI Assistant.

## Reading the results

- **Training log** (`outputs/erp-sql-lora/training.json`): `loss` should fall each epoch. If `eval_loss` starts
  rising while `loss` keeps falling, the model is memorising (overfitting): use fewer epochs or more questions.
- **Execution accuracy** (`evaluate`): the share of held-out questions where the model's SQL returned the same
  rows as the teacher's. The held-out questions are whole *kinds* of question the model never trained on, so
  this measures generalisation. Compare `qwen2.5:1.5b` (before) with `erp-sql` (after).
- `outputs/evaluation.json` has the SQL and answer for every question, which is where you learn the most.

## Knobs to experiment with

| Want | Try |
|---|---|
| More / more varied data | `questions --per-template 20 --paraphrases 3`; more wordings in `questions.py` |
| A new kind of question | add `(id, text)` to `TEMPLATES` in `questions.py` **and** its SQL + intro to `GOLD` in `gold.py` (a test checks both exist and pass the SQL guard) |
| Also learn from Groq | `pipeline --teacher` (runs `collect`, then `dataset --with-teacher`; gold wins for the same question) |
| Out of GPU memory | `train_lora --max-len 2048` or `--base Qwen/Qwen2.5-0.5B-Instruct` |
| Smarter student | `--base Qwen/Qwen2.5-3B-Instruct` (4-bit fits in 6 GB, slower) |
| Adapter capacity | `--rank 8` (less) / `--rank 32` (more) |
| Learning speed | `--lr 1e-4` (gentler) / `--epochs 2` |
| Your own organization | `--org-id <uuid>` on `questions` and `collect` (default: Demo Corp) |

Rewordings use `--paraphrase-model` (default `qwen2.5:1.5b` on Ollama; a bigger local model such as `qwen2.5:7b`
rewords better). `--paraphrase-with groq` uses Groq instead. The optional Groq teacher (`collect`) has daily token
limits and resumes where it stopped.

`data/` and `outputs/` are gitignored: they contain your business data and model weights.

## Deploy to Render (production)

Groq keeps working exactly as before; this adds your model as a second choice ("Local model") in production.

```
browser -> erpwithfastapi-ai (free) --HTTPS + Bearer key--> erpwithfastapi-llm (Standard, 2 GB)
                                                              Caddy: checks the key, allows only /v1/chat/completions
                                                              Ollama: erp-sql, downloaded from your private HF repo
```

**What it costs and how fast it is.** The 1.5B model uses ~1.4 GB of RAM, so it does not fit in Render's free
or Starter instances (512 MB): it needs **Standard (2 GB)**, a paid plan, always on. Render has no GPUs, so it runs
on CPU: measured in this image, ~25 s for the first question (reading the ~2.5k-token schema prompt) and a few
seconds per step after that. Groq stays faster; the point of your model is that it's yours. A `0.5B` base
(`train_lora --base Qwen/Qwen2.5-0.5B-Instruct`) is ~3x faster and smaller, but less accurate.

**1. Publish the model** (after `evaluate` shows `erp-sql` beating the base model):

```bash
# once: huggingface.co > Settings > Access Tokens > "Write" token
set HF_TOKEN=hf_...                                    # PowerShell: $env:HF_TOKEN="hf_..."
python -m erp_ml.publish --repo <hf-user>/erp-sql      # private repo; prints MODEL_URL=.../resolve/<commit>
```

The quality gate refuses a model that's worse than the base or below `--min-accuracy` (default 50%).
The repo is created **private**: the weights were trained on your data and can repeat names and values from it.

**2. Test the production image on your PC** (optional, needs Docker Desktop):

```bash
python -m erp_ml.publish --dry-run                     # bundle in outputs/bundle, no upload
docker build -t erp-llm deploy
docker run --rm -p 10000:10000 -m 2g -e OLLAMA_API_KEY=local-test-key-123 -e MODEL_DIR=/bundle   -v "%cd%/outputs/bundle:/bundle:ro" erp-llm             # PowerShell: ${PWD}; Git Bash: $(pwd -W)
curl -H "Authorization: Bearer local-test-key-123" localhost:10000/v1/models
```

**3. Create the service on Render.** In `render.yaml`, uncomment the `erpwithfastapi-llm` service and the
`LOCAL_LLM_*` lines under `erpwithfastapi-ai`, push, and sync the Blueprint (Render dashboard > Blueprints). It asks for:
- `MODEL_URL`: the line `publish` printed.
- `HF_TOKEN`: a **Read** token (separate from your write token).

`OLLAMA_API_KEY` is generated by Render and handed to the AI service as `LOCAL_LLM_API_KEY`. The first deploy
downloads ~1 GB, then `/health` turns green. Then redeploy `erpwithfastapi-ai` (deploy hook or dashboard) so it
picks up `LOCAL_LLM_*`.

**4. Check it.** Sign in to production > AI Assistant: the model picker shows **Groq (cloud)** and
**Local model**. `GET /api/ai/providers` lists both.

**Shipping a retrained model:** run `publish` again and set the new `MODEL_URL` on `erpwithfastapi-llm`;
saving redeploys it. **Rollback:** set `MODEL_URL` back to the previous commit (listed on the HF repo's *Files and
versions* tab). **Turning it off:** clear `LOCAL_LLM_BASE_URL` on the AI service (users then only see Groq) and
suspend `erpwithfastapi-llm` to stop paying for it.

Cheaper alternative: keep Ollama on your own PC and expose it with a tunnel (e.g. Cloudflare Tunnel) behind the same
Caddy image. It's free, but the model only answers while your PC is on.

## From scratch: erp-tiny (no downloaded model at all)

`erp_ml/scratch/` builds a model with **no pre-trained weights**: its own tokenizer (byte-level BPE, 8,192 tokens,
digits one per token), its own Transformer (a 17.3M-parameter decoder in plain PyTorch, `scratch/model.py`: rotary position embeddings and RMSNorm since
2026-12-11; checkpoints without `pos`/`norm` in their config load as the earlier GPT-2 layout, learned positions + LayerNorm) and
random starting weights. It learns in two stages, all on the RTX 3060 Laptop (6 GB):

```
1. pretrain   ~440M tokens of public English: TinyStories (simple grammatical text, CDLA-Sharing-1.0) and SODA
              (everyday conversations, CC BY 4.0), both written by other AI models for research    ~2 h
2. fine-tune  your ERP: question -> SQL (gold.py), small talk, basic maths -> calculator expression,
              each example with 0-2 random earlier turns, plus 25% English replay so it keeps its grammar    ~10 min
```

```bash
python -m erp_ml.scratch                    # data -> corpus (download ~1.8 GB once) -> pretrain -> train -> evaluate
python -m erp_ml.scratch --from train       # new ERP data, same English model: minutes
python -m erp_ml.scratch --erp-only         # no English at all (the first version: 5M parameters, minutes)
python -m erp_ml.scratch.generate "hello" "what is 18% GST on 2,500" "revenue this year"
python -m erp_ml.scratch.serve              # OpenAI-compatible server on http://127.0.0.1:8001/v1
```

To use it in the chat, set `LOCAL_LLM_BASE_URL=http://localhost:8001/v1` and `LOCAL_LLM_MODEL=erp-tiny` in
`ai-service/.env` and pick **Local model**. The agent, SQL guard and RLS work exactly as with Ollama.

What it writes decides what happens (`serve.py`):

| It writes | Then |
|---|---|
| `<sql> SELECT ... <intro> Customers in Pune` | a `run_sql` tool call; the answer is built from the rows by Python (`gold.answer_from_result`) |
| `<calc> 2500 * 18 / 100` | Python computes it (`maths.py`: AST-based, numbers and `+ - * / % **` only) -> `2500 × 18 / 100 = **450**` |
| plain text | a conversational reply, sampled at `--temperature 0.7` (SQL and maths are always greedy) |

**Measured 2026-11-29** (`evaluate`, held-out questions, demo data):

| | |
|---|---|
| Data questions in wordings it never saw: execution accuracy | **94.2%** (ERP-only model: ~80%) |
| "this year" / "last year" | 11 of 12 |
| Maths, new numbers | 104 of 108 |
| Off-topic subjects it never saw, declined | 34 of 48 |
| Right with earlier turns in the prompt | 177 of 200 |
| Question *kinds* it was never taught (`--strict` + `--lora-val`, ERP-only model) | 0% (erp-sql: 47.8%) |

English replies read like this ("I'm feeling a bit tired today." -> "That's understandable. Why don't you go take a
deep breath and focus on your breathing?"). It writes fluent, simple English, but it has no knowledge of the world
and can say odd things ("I'm a student, studying to be a doctor": SODA's characters), so the server only lets it
chat; facts always come from SQL or the calculator.

**Guard rails, because a small model is confidently wrong.** Its confidence is ~0.95 even when wrong, so the
server refuses (answers "I'm not sure", never a wrong number) when: the SQL searches for a name or year the user
didn't type (`grounded`: "Customer 5" for "Customer 55"), the SQL doesn't pass the chat's SQL guard (`parses`),
the calculator expression has a number the user didn't type (`maths.grounded`: 4500 for "45,000"), or the answer's
first words contain such a number (`intro_ok`). What to do (SQL, maths or chat) is decided from the latest question
alone, so earlier turns can't derail a data question (they did, before the history training).

**It only knows words it was taught.** A from-scratch model can't guess what a new word means: with "yo" held out,
small talk on unseen wordings was 36 of 78; with "product of" and "cubed" held out, maths on unseen wordings was
40 of 73. So the served model trains on *every* `CHAT` and maths wording (`data --holdout-chat` / `--holdout-maths`
measure unseen ones instead). A new greeting, maths phrasing or data wording = one more string in `CHAT`,
`maths.TEMPLATES` or `EXTRA_WORDINGS`, then `--from train` (10 minutes). Every data question is also trained
in everyday chat form (`casual` in `scratch/data.py`: "can you list the items please", "hey, invoice list?"), so
the polite or casual words around a request don't push it to "I'm not sure". Validation holds out some data
wordings; once the score is good, retrain the model you serve on all of them: `python -m erp_ml.scratch.data
--train-on-all`, then `--from train` (its validation score is then optimistic).

Knobs: `pretrain --steps` (27,000 used: ~440M tokens), `--d 512 --layers 8` (bigger, slower), `--mix`;
`train --replay` (English kept during fine-tuning); `data --per-wording`, `--maths-per-wording`, `--synthetic-share`;
`serve --temperature`, `--min-confidence`. `data/corpus/` (~2.7 GB with the .bin files) can be deleted after
pretraining unless you want to pretrain again or use `--replay`.

### erp-tiny on Render (production, free plan)

```
browser -> API -> erpwithfastapi-ai (free) --HTTPS + Bearer key--> erpwithfastapi-tiny (free, 512 MB, 0.1 CPU)
                                                                     erp_ml.scratch.serve, weights from your
                                                                     private Hugging Face repo
```

Measured in the image with the free plan's limits (`docker run -m 512m --cpus 0.1`): 230 MB of RAM, ready ~20 s
after start, chat ~5 s, maths ~1.5 s, a data question ~1.5 s (the second turn comes from a cache: SQL and maths
are deterministic). A free instance sleeps after 15 minutes idle; the first question after that waits about a
minute (the API's `AiService__TimeoutSeconds` is 180 for that). Free instance hours are shared by all your free
services (750 a month), and sleeping ones don't use any.

1. **Publish the weights** (once per retrain). The repo is created private, and publishing to a public one is
   refused: the weights contain names from your data.
   ```bash
   $env:HF_TOKEN="hf_..."                                   # a WRITE token (PowerShell)
   python -m erp_ml.scratch.publish --repo <hf-user>/erp-tiny
   ```
   It checks the quality gate (`evaluate` at 80%+ execution accuracy), uploads `model.pt` (fp16, 42 MB) and
   `tokenizer.json`, and prints `MODEL_URL=https://huggingface.co/<hf-user>/erp-tiny/resolve/<commit>`.
2. **Optional: test the image** with the free plan's limits (Docker Desktop):
   ```bash
   python -m erp_ml.scratch.publish --dry-run              # bundle only
   docker build -f ml/deploy-tiny/Dockerfile -t erp-tiny .  # from the repository root
   docker run --rm -p 10000:10000 -m 512m --cpus 0.1 -e ERP_TINY_API_KEY=local-test-key-123456 \
     -v "$PWD/ml/outputs/erp-tiny/bundle:/model:ro" erp-tiny
   ```
3. **Create the service**: `render.yaml` has `erpwithfastapi-tiny` and the AI service's `LOCAL_LLM_*` pointing at
   it. Render dashboard > Blueprints > sync. It asks for `MODEL_URL` (step 1) and `HF_TOKEN` (a separate **read**
   token). `ERP_TINY_API_KEY` is generated and handed to the AI service as `LOCAL_LLM_API_KEY`.
4. **Redeploy the AI service and the API** so they pick up `LOCAL_LLM_*` and the longer timeout, then check
   `GET /api/ai/providers` lists two providers; the AI Assistant then shows the model picker.

New model: retrain, publish, set the new `MODEL_URL` on `erpwithfastapi-tiny` (saving redeploys it). Rollback:
the previous `MODEL_URL` (Hugging Face > Files and versions). Off: clear `LOCAL_LLM_BASE_URL` on the AI service.

## Next

Next: a forecasting model (sales per item, reorder prediction) with pandas + LightGBM on the same database.
