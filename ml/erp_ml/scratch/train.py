"""Stage 2: fine-tune erp-tiny on your ERP questions, small talk and maths.

Starts from the pretrained English model (outputs/erp-tiny/pretrained.pt) when it exists, otherwise from random
weights. The loss is only on what the model has to write (SQL + intro, the calculator expression, or the reply).
With a pretrained model, every step also replays some English (`--replay`) so it keeps its grammar.
Every `--eval-every` steps it reports validation loss and how many held-out questions it already gets exactly
right; the checkpoint with the lowest validation loss is kept.

    python -m erp_ml.scratch.train                         # from pretrained.pt if present, a few minutes
    python -m erp_ml.scratch.train --from-scratch          # ignore pretrained.pt (the ERP-only model)
"""
import argparse
import json
import math
import random
import time

import numpy as np
import torch
import torch.nn.functional as F

from ..common import read_jsonl
from . import CHECKPOINT_PATH, CORPUS_DIR, MODEL_DIR, PRETRAINED_PATH, TOKENIZER_PATH, TRAIN_PATH, VAL_PATH
from .data import CHAT
from .maths import CalcError, evaluate
from .model import Config, TinyGPT
from .tokenizer import PAD, Codec


def batch_tensors(encoded: list[tuple[list[int], int]], pad: int, device) -> tuple[torch.Tensor, torch.Tensor]:
    """Inputs and targets (-100 = ignored: the prompt and the padding)."""
    T = max(len(ids) for ids, _ in encoded)
    x = torch.full((len(encoded), T), pad, dtype=torch.long)
    y = torch.full((len(encoded), T), -100, dtype=torch.long)
    for i, (ids, start) in enumerate(encoded):
        x[i, :len(ids)] = torch.tensor(ids)
        # position t predicts token t+1; learn tokens from `start` on
        y[i, start - 1:len(ids) - 1] = torch.tensor(ids[start:])
    return x.to(device), y.to(device)


def loss_of(model, x, y):
    logits, _ = model(x)
    return F.cross_entropy(logits.view(-1, logits.size(-1)).float(), y.reshape(-1), ignore_index=-100)


def lr_at(step: int, total: int, peak: float, warmup: int) -> float:
    if step < warmup:
        return peak * (step + 1) / warmup
    progress = (step - warmup) / max(1, total - warmup)
    return peak * (0.1 + 0.9 * 0.5 * (1 + math.cos(math.pi * progress)))


def same_number(a: str, b: str) -> bool:
    try:
        return math.isclose(evaluate(a), evaluate(b), rel_tol=1e-9, abs_tol=1e-9)
    except CalcError:
        return False


def is_right(ex: dict, p) -> bool:
    """SQL: the same query; maths: an expression with the same value; small talk: any text reply (the reply is
    sampled from several); fixed replies (off-topic, help): exactly that reply."""
    if ex.get("sql"):
        return p.kind == "sql" and " ".join(p.sql.split()) == " ".join(ex["sql"].split())
    if ex.get("calc"):
        return p.kind == "calc" and same_number(p.expr, ex["calc"])
    if ex["template"] in CHAT and ex["template"] != "meta_hello":
        return p.kind == "text"
    return p.kind == "text" and " ".join(p.text.split()) == " ".join(ex["reply"].split())


@torch.no_grad()
def exact_match(model, codec: Codec, examples: list[dict], device) -> float:
    from .generate import predict_batch

    preds = predict_batch(model, codec, [ex["question"] for ex in examples], device)
    return sum(is_right(ex, p) for ex, p in zip(examples, preds)) / max(1, len(examples))


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--steps", type=int, default=None, help="default 3000 (pretrained) / 4000 (from scratch)")
    ap.add_argument("--batch", type=int, default=48)
    ap.add_argument("--accum", type=int, default=2,
                    help="split each batch into this many micro-batches: same batch, less GPU memory (6 GB cards)")
    ap.add_argument("--lr", type=float, default=None, help="default 3e-4 (pretrained) / 1e-3 (from scratch)")
    ap.add_argument("--warmup", type=int, default=150)
    ap.add_argument("--replay", type=float, default=0.25, help="English replay: share of each batch (pretrained only)")
    ap.add_argument("--from-scratch", action="store_true", help="don't start from pretrained.pt")
    ap.add_argument("--d", type=int, default=256, help="from scratch only (otherwise the pretrained model's size)")
    ap.add_argument("--layers", type=int, default=6)
    ap.add_argument("--heads", type=int, default=8)
    ap.add_argument("--dropout", type=float, default=0.1)
    ap.add_argument("--eval-every", type=int, default=250)
    ap.add_argument("--seed", type=int, default=0)
    ap.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    args = ap.parse_args()

    train, val = read_jsonl(TRAIN_PATH), read_jsonl(VAL_PATH)
    if not train or not TOKENIZER_PATH.exists():
        raise SystemExit("No training data: run `python -m erp_ml.scratch.data` and `... .corpus` first.")
    random.seed(args.seed)
    torch.manual_seed(args.seed)
    codec = Codec.load(TOKENIZER_PATH)
    enc_train = [codec.example(ex) for ex in train]
    enc_val = [codec.example(ex) for ex in val]
    longest = max(len(ids) for ids, _ in enc_train + enc_val)
    device = torch.device(args.device)

    pretrained = PRETRAINED_PATH.exists() and not args.from_scratch
    if pretrained:
        ckpt = torch.load(PRETRAINED_PATH, map_location=device, weights_only=False)
        config = Config.from_dict({**ckpt["config"], "dropout": args.dropout})
        if config.vocab != codec.vocab_size:
            raise SystemExit("tokenizer.json changed after pretraining: run `corpus` and `pretrain` again, "
                             "or use --from-scratch")
        if longest > config.ctx:
            raise SystemExit(f"an example has {longest} tokens, more than the pretrained context {config.ctx}")
        model = TinyGPT(config).to(device)
        model.load_state_dict(ckpt["state_dict"])
        del ckpt
    else:
        config = Config(vocab=codec.vocab_size, ctx=min(1024, longest + 64), d=args.d, layers=args.layers,
                        heads=args.heads, dropout=args.dropout)
        model = TinyGPT(config).to(device)
    steps = args.steps or (3000 if pretrained else 4000)
    lr = args.lr or (3e-4 if pretrained else 1e-3)

    replay = None
    if pretrained and args.replay > 0 and all((CORPUS_DIR / f"{n}-train.bin").exists() for n in ("tinystories", "soda")):
        from .pretrain import Windows
        replay = Windows("train", {"tinystories": 0.5, "soda": 0.5})
    replay_batch = max(1, round(args.batch * args.replay)) if replay else 0
    np_rng = np.random.default_rng(args.seed)
    print(f"erp-tiny fine-tuning: {model.num_params() / 1e6:.1f}M parameters, context {config.ctx}, on {device}, "
          f"{'from the pretrained English model' if pretrained else 'from random weights'}; "
          f"{len(train)} train / {len(val)} val examples" + (f", {replay_batch} English windows per step" if replay
                                                              else ""), flush=True)

    decay = [p for p in model.parameters() if p.dim() >= 2]
    no_decay = [p for p in model.parameters() if p.dim() < 2]
    opt = torch.optim.AdamW([{"params": decay, "weight_decay": 0.1}, {"params": no_decay, "weight_decay": 0.0}],
                            lr=lr, betas=(0.9, 0.95))
    use_bf16 = device.type == "cuda" and torch.cuda.is_bf16_supported()
    autocast = torch.autocast(device.type, dtype=torch.bfloat16, enabled=use_bf16)
    pad = codec.id[PAD]
    probe = random.Random(1).sample(val, min(300, len(val)))

    history, best, started = [], float("inf"), time.perf_counter()
    MODEL_DIR.mkdir(parents=True, exist_ok=True)
    order: list[int] = []
    for step in range(steps):
        if len(order) < args.batch:
            order += random.sample(range(len(enc_train)), len(enc_train))
        idx, order = order[:args.batch], order[args.batch:]
        for g in opt.param_groups:
            g["lr"] = lr_at(step, steps, lr, args.warmup)
        model.train()
        opt.zero_grad(set_to_none=True)
        parts = [idx[i::args.accum] for i in range(args.accum)]
        losses, englishes = [], []
        for part in parts:  # gradients add up over the micro-batches; each one counts 1 / accum
            x, y = batch_tensors([enc_train[i] for i in part], pad, device)
            with autocast:
                part_loss = loss_of(model, x, y)
                if replay:
                    rx, ry = replay.batch(max(1, replay_batch // args.accum), 256, np_rng, device)
                    part_english = loss_of(model, rx, ry)
                    total = part_loss + args.replay * part_english
                    englishes.append(part_english.detach())
                else:
                    total = part_loss
            (total / len(parts)).backward()
            losses.append(part_loss.detach())
        loss = torch.stack(losses).mean()
        english = torch.stack(englishes).mean() if englishes else None
        torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
        opt.step()

        if (step + 1) % args.eval_every == 0 or step + 1 == steps:
            model.eval()
            with torch.no_grad(), autocast:
                vl = [loss_of(model, *batch_tensors(enc_val[i:i + args.batch], pad, device)).item()
                      for i in range(0, len(enc_val), args.batch)]
            val_loss = sum(vl) / max(1, len(vl))
            em = exact_match(model, codec, probe, device) if probe else 0.0
            history.append({"step": step + 1, "loss": round(loss.item(), 4), "val_loss": round(val_loss, 4),
                            "val_exact": round(em, 3), "seconds": round(time.perf_counter() - started)}
                           | ({"english_loss": round(english.item(), 3)} if replay else {}))
            mark = ""
            if val_loss < best:
                best, mark = val_loss, "  (saved)"
                torch.save({"config": config.to_dict(), "state_dict": model.state_dict(), "step": step + 1,
                            "pretrained": pretrained}, CHECKPOINT_PATH)
            print(f"step {step + 1:>5}  loss {loss.item():.4f}  val_loss {val_loss:.4f}  val exact {em:.1%}"
                  + (f"  english {english.item():.3f}" if replay else "")
                  + f"  {time.perf_counter() - started:.0f}s{mark}", flush=True)

    (MODEL_DIR / "training.json").write_text(json.dumps({"args": vars(args), "config": config.to_dict(),
                                                         "pretrained": pretrained, "params": model.num_params(),
                                                         "history": history}, indent=2), encoding="utf-8")
    print(f"Best checkpoint (val_loss {best:.4f}) -> {CHECKPOINT_PATH}")


if __name__ == "__main__":
    main()
