"""erp-tiny end to end (stops at the first failing step; resume with --from):

    data      ERP questions -> SQL, small talk, maths             data/scratch/*.jsonl
    corpus    download English, train the tokenizer, .bin files   data/corpus/, outputs/erp-tiny/tokenizer.json
    pretrain  English from random weights (hours)                 outputs/erp-tiny/pretrained.pt
    train     fine-tune on the ERP data (+ English replay)        outputs/erp-tiny/model.pt
    evaluate  data questions, maths, small talk, English samples  outputs/erp-tiny/evaluation-*.json

    python -m erp_ml.scratch                    # everything
    python -m erp_ml.scratch --from train       # pretrained already: just fine-tune again (minutes)
    python -m erp_ml.scratch --erp-only         # skip English (no download, no pretraining): minutes
"""
import argparse
import subprocess
import sys
import time

from ..common import ML_DIR

STEPS = ["data", "corpus", "pretrain", "train", "evaluate"]


def plan(start: str, erp_only: bool, no_db: bool, strict: bool) -> list[tuple[str, list[str]]]:
    db = ["--no-db"] if no_db else []
    runs = {
        "data": [["erp_ml.scratch.data", *db, *(["--strict"] if strict else [])]],
        "corpus": [["erp_ml.scratch.corpus", *(["--erp-only"] if erp_only else [])]],
        "pretrain": [] if erp_only else [["erp_ml.scratch.pretrain"]],
        "train": [["erp_ml.scratch.train", *(["--from-scratch"] if erp_only else [])]],
        "evaluate": [["erp_ml.scratch.evaluate", *db]] + ([["erp_ml.scratch.evaluate", "--lora-val", *db]]
                                                          if strict else []),
    }
    return [(step, cmd) for step in STEPS[STEPS.index(start):] for cmd in runs[step]]


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--from", dest="start", choices=STEPS, default="data")
    ap.add_argument("--erp-only", action="store_true", help="no English pretraining")
    ap.add_argument("--strict", action="store_true", help="leave out the LoRA's validation templates, score on them")
    ap.add_argument("--no-db", action="store_true")
    args = ap.parse_args()

    for step, (module, *step_args) in plan(args.start, args.erp_only, args.no_db, args.strict):
        print(f"\n=== python -m {module} {' '.join(step_args)}", flush=True)
        started = time.perf_counter()
        code = subprocess.call([sys.executable, "-m", module, *step_args], cwd=ML_DIR)
        print(f"=== {module}: {'ok' if code == 0 else f'FAILED (exit {code})'} in {time.perf_counter() - started:.0f}s")
        if code != 0:
            raise SystemExit(f"Stopped at {step}. Resume with: python -m erp_ml.scratch --from {step}")


if __name__ == "__main__":
    main()
