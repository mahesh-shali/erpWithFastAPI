"""Ship erp-tiny so the production model server (ml/deploy-tiny/, Render) can download it.

1. Quality gate: outputs/erp-tiny/evaluation-scratch-val.json (from `evaluate`) must show at least --min-accuracy
   execution accuracy on data questions. --force skips it.
2. Bundle (outputs/erp-tiny/bundle/): model.pt with the weights in fp16 (half the size, same answers on CPU after
   loading back to fp32), tokenizer.json, metrics.json.
3. Upload to a PRIVATE Hugging Face model repo, one commit per publish. The weights were trained on your
   business data (customer and item names appear in them), so the repo must be and stay private: publishing to
   a repo that exists and is public is refused.

    python -m erp_ml.scratch.publish --repo <your-hf-user>/erp-tiny            # HF_TOKEN (write) or `hf auth login`
    python -m erp_ml.scratch.publish --dry-run                                 # gate + bundle only, no upload

It prints MODEL_URL for the Render service, pinned to the commit: a redeploy always serves the same weights, and
rolling back = setting MODEL_URL to an older commit.
"""
import argparse
import hashlib
import json
import shutil
from datetime import datetime, timezone

import torch

from . import CHECKPOINT_PATH, MODEL_DIR, TOKENIZER_PATH

BUNDLE = MODEL_DIR / "bundle"
EVALUATION = MODEL_DIR / "evaluation-scratch-val.json"


def check_quality(report: dict | None, min_accuracy: float) -> tuple[bool, str]:
    if not report:
        return False, f"No evaluation at {EVALUATION}: run `python -m erp_ml.scratch.evaluate` first."
    acc = report.get("sql_execution_accuracy")
    if acc is None:
        return False, "The evaluation ran with --no-db; run it with the database for execution accuracy."
    if acc < min_accuracy:
        return False, f"Execution accuracy {acc:.1%} is below --min-accuracy {min_accuracy:.0%}."
    return True, f"Execution accuracy {acc:.1%} on held-out data questions (gate: {min_accuracy:.0%})."


def build_bundle(report: dict | None) -> dict:
    ckpt = torch.load(CHECKPOINT_PATH, map_location="cpu", weights_only=True)
    ckpt["state_dict"] = {k: v.half() if v.is_floating_point() else v for k, v in ckpt["state_dict"].items()}
    if BUNDLE.exists():
        shutil.rmtree(BUNDLE)
    BUNDLE.mkdir(parents=True)
    torch.save(ckpt, BUNDLE / "model.pt")
    shutil.copy(TOKENIZER_PATH, BUNDLE / "tokenizer.json")
    metrics = {
        "published_at": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "config": ckpt["config"], "pretrained": ckpt.get("pretrained"),
        "evaluation": {k: v for k, v in (report or {}).items() if k not in ("results", "english_samples")},
        "sha256": {f.name: hashlib.sha256(f.read_bytes()).hexdigest() for f in (BUNDLE / "model.pt",
                                                                                BUNDLE / "tokenizer.json")},
    }
    (BUNDLE / "metrics.json").write_text(json.dumps(metrics, indent=2), encoding="utf-8")
    return metrics


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--repo", help="<hf-user>/<name>, created private if missing")
    ap.add_argument("--min-accuracy", type=float, default=0.8)
    ap.add_argument("--force", action="store_true", help="skip the quality gate")
    ap.add_argument("--dry-run", action="store_true", help="gate + bundle, no upload")
    args = ap.parse_args()
    if not args.dry_run and not args.repo:
        raise SystemExit("--repo <hf-user>/<name> is required (or --dry-run)")
    if not CHECKPOINT_PATH.exists():
        raise SystemExit(f"No trained model at {CHECKPOINT_PATH}: run `python -m erp_ml.scratch` first.")

    report = json.loads(EVALUATION.read_text(encoding="utf-8")) if EVALUATION.exists() else None
    ok, why = check_quality(report, args.min_accuracy)
    print(("Quality gate passed: " if ok else "Quality gate FAILED: ") + why)
    if not ok and not args.force:
        raise SystemExit(1)
    metrics = build_bundle(report)
    size = sum(f.stat().st_size for f in BUNDLE.iterdir()) / 1e6
    print(f"Bundle: {BUNDLE} ({size:.0f} MB)")
    if args.dry_run:
        return

    from huggingface_hub import HfApi
    from huggingface_hub.utils import RepositoryNotFoundError

    api = HfApi()
    try:
        if not api.model_info(args.repo).private:
            raise SystemExit(f"{args.repo} is public. erp-tiny's weights contain your business data: "
                             "make the repo private (or pick another name) and publish again.")
    except RepositoryNotFoundError:
        api.create_repo(args.repo, repo_type="model", private=True)
        print(f"Created private repo {args.repo}")
    commit = api.upload_folder(folder_path=str(BUNDLE), repo_id=args.repo, repo_type="model",
                               commit_message=f"erp-tiny {metrics['published_at']}")
    sha = commit.oid
    print(f"\nPublished. On the Render service erpwithfastapi-tiny set:\n"
          f"  MODEL_URL=https://huggingface.co/{args.repo}/resolve/{sha}")


if __name__ == "__main__":
    main()
