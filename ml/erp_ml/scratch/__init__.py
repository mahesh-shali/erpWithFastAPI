"""erp-tiny: a language model built and trained from random weights, for this ERP.

No downloaded weights: the tokenizer, the Transformer and every parameter are created here. Two stages:

1. pretrain on public English (TinyStories: simple grammatical text; SODA: everyday conversations), so it
   learns grammar and how a conversation goes;
2. fine-tune on your answer key (gold.py: question -> SQL), small talk, and basic maths written as a calculator
   expression, with some English mixed back in so it doesn't forget it.

The final answer to a data question is written from the returned rows by plain Python (gold.answer_from_result)
and maths is computed by Python (maths.py), so it never invents numbers.

    python -m erp_ml.scratch                      # data -> corpus -> pretrain -> train -> evaluate
    python -m erp_ml.scratch --erp-only           # no English pretraining (minutes instead of hours)
    python -m erp_ml.scratch.serve                # OpenAI-compatible server on :8001 for the chat's "Local model"
"""
from ..common import DATA, OUTPUTS

SCRATCH_DATA = DATA / "scratch"
CORPUS_DIR = DATA / "corpus"           # downloaded parquet files + pre-tokenized .bin files
PRETRAINED_PATH = OUTPUTS / "erp-tiny" / "pretrained.pt"
TRAIN_PATH = SCRATCH_DATA / "train.jsonl"
VAL_PATH = SCRATCH_DATA / "val.jsonl"
MODEL_DIR = OUTPUTS / "erp-tiny"
TOKENIZER_PATH = MODEL_DIR / "tokenizer.json"
CHECKPOINT_PATH = MODEL_DIR / "model.pt"
MODEL_NAME = "erp-tiny"
