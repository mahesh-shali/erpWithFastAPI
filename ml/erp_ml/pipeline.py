"""The whole pipeline in one command: data -> train -> evaluate -> (publish).

    python -m erp_ml.pipeline                         # all steps with the defaults, stops before publishing
    python -m erp_ml.pipeline --teacher               # ... and also ask Groq (optional, needs GROQ_API_KEY)
    python -m erp_ml.pipeline --from train            # data already collected: retrain + export + evaluate
    python -m erp_ml.pipeline --publish your-user/erp-sql   # ... and ship it if it passes the quality gate
    python -m erp_ml.pipeline --list

Each step is also its own command (python -m erp_ml.<step> --help) with more options. The pipeline stops
at the first failing step; re-running is safe: every step overwrites its output (`collect` resumes).
Nothing calls an external API by default: the training data comes from your own answer key (gold.py) run on
your database (`synth`), rewordings come from your local Ollama model.
Retraining on new data = run it again: `questions` samples fresh values from the database.
"""
import argparse
import subprocess
import sys
import time

from .common import ML_DIR

# (name, module, default args, what it does)
STEPS = [
    ("questions", "erp_ml.questions", ["--per-template", "10", "--paraphrases", "2"],
     "generate questions from templates + real values in your DB (+ rewordings by your Ollama model)"),
    ("synth", "erp_ml.synth", [], "run each question's correct SQL (gold.py) through the real agent -> data/gold.jsonl"),
    ("collect", "erp_ml.collect", [], "optional (--teacher): Groq answers them too; slow on the free tier"),
    ("dataset", "erp_ml.dataset", [], "clean conversations -> data/train.jsonl + data/val.jsonl"),
    ("train", "erp_ml.train_lora", [], "LoRA fine-tune on the GPU -> outputs/erp-sql-lora"),
    ("export", "erp_ml.export_ollama", [], "merge + quantize -> Ollama model erp-sql"),
    ("evaluate", "erp_ml.evaluate", ["--model", "qwen2.5:1.5b", "--model", "erp-sql"],
     "base vs fine-tuned execution accuracy -> outputs/evaluation.json"),
    ("publish", "erp_ml.publish", [], "quality gate + upload to your private Hugging Face repo"),
]
NAMES = [s[0] for s in STEPS]


def plan(start: str, stop: str, publish_repo: str | None, teacher: bool = False) -> list[tuple[str, str, list[str]]]:
    """The (step, module, args) to run, in order. `collect` (Groq) runs only with `teacher` or when named."""
    if publish_repo and stop == "evaluate":
        stop = "publish"
    if NAMES.index(stop) < NAMES.index(start):
        raise SystemExit(f"--to {stop} comes before --from {start}")
    out = []
    for name, module, args, _ in STEPS[NAMES.index(start):NAMES.index(stop) + 1]:
        if name == "collect" and not teacher and start != "collect":
            continue
        if name == "dataset" and (teacher or start == "collect"):
            args = [*args, "--with-teacher"]
        if name == "publish":
            if not publish_repo:
                raise SystemExit("The publish step needs --publish <hf-user>/<repo>")
            args = ["--repo", publish_repo]
        out.append((name, module, list(args)))
    return out


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--from", dest="start", choices=NAMES, default="questions")
    ap.add_argument("--to", dest="stop", choices=NAMES, default="evaluate")
    ap.add_argument("--publish", metavar="HF_REPO", help="also run the publish step to this Hugging Face repo")
    ap.add_argument("--teacher", action="store_true", help="also run `collect` (Groq) and train on its answers too")
    ap.add_argument("--list", action="store_true", help="show the steps and exit")
    args = ap.parse_args()

    if args.list:
        for i, (name, module, _, what) in enumerate(STEPS, 1):
            print(f"{i}. {name:<10} python -m {module:<22} {what}")
        return

    for name, module, step_args in plan(args.start, args.stop, args.publish, args.teacher):
        print(f"\n=== python -m {module} {' '.join(step_args)}", flush=True)
        started = time.perf_counter()
        code = subprocess.call([sys.executable, "-m", module, *step_args], cwd=ML_DIR)
        print(f"=== {module}: {'ok' if code == 0 else f'FAILED (exit {code})'} in {time.perf_counter() - started:.0f}s")
        if code != 0:
            raise SystemExit(f"Stopped at {name}. Fix it and resume with: python -m erp_ml.pipeline --from {name}")


if __name__ == "__main__":
    main()
