"""Stage 1: pretrain erp-tiny on English from random weights (grammar, conversation).

Reads the .bin files from `corpus`, takes random windows of `--ctx` tokens, mixes the sources (`--mix`) and
predicts every next token. Every `--eval-every` steps it prints the validation loss per source and two samples,
so you can watch it learn to write; the checkpoint is saved then too, and `--resume` continues from it.

    python -m erp_ml.scratch.pretrain                     # ~17M parameters, ~2-3 h on an RTX 3060 Laptop (6 GB)
    python -m erp_ml.scratch.pretrain --resume            # after an interruption
    python -m erp_ml.scratch.pretrain --steps 2000        # a quick try (grammar starts to appear after ~2k steps)
"""
import argparse
import json
import math
import time

import numpy as np
import torch
import torch.nn.functional as F

from . import CORPUS_DIR, MODEL_DIR, PRETRAINED_PATH, TOKENIZER_PATH
from .corpus import SOURCES
from .model import Config, TinyGPT
from .tokenizer import ASSISTANT, CALC, DOC, EOS, SQL, USER, Codec

PROMPTS = [("story", [DOC], "Once upon a time"), ("chat", [USER], "Hi! How was your weekend?")]


class Windows:
    """Random fixed-length windows from the uint16 token files, mixed by weight."""

    def __init__(self, split: str, mix: dict[str, float]):
        self.data = {n: np.memmap(CORPUS_DIR / f"{n}-{split}.bin", dtype=np.uint16, mode="r") for n in mix}
        total = sum(mix.values())
        self.names, self.weights = list(mix), [w / total for w in mix.values()]

    def batch(self, size: int, ctx: int, rng: np.random.Generator, device, source: str | None = None):
        names = [source] * size if source else rng.choice(self.names, size=size, p=self.weights)
        rows = []
        for n in names:
            d = self.data[n]
            i = int(rng.integers(0, len(d) - ctx - 1))
            rows.append(torch.from_numpy(d[i:i + ctx + 1].astype(np.int64)))
        xy = torch.stack(rows).to(device, non_blocking=True)
        return xy[:, :-1], xy[:, 1:]


def lr_at(step: int, total: int, peak: float, warmup: int) -> float:
    if step < warmup:
        return peak * (step + 1) / warmup
    return peak * (0.1 + 0.9 * 0.5 * (1 + math.cos(math.pi * (step - warmup) / max(1, total - warmup))))


@torch.no_grad()
def samples(model: TinyGPT, codec: Codec, device, temperature: float = 0.8) -> dict[str, str]:
    out = {}
    for name, start, text in PROMPTS:
        ids = [codec.id[s] for s in start] + codec.encode(text)
        if name == "chat":
            ids.append(codec.id[ASSISTANT])
        toks, _ = model.generate(torch.tensor([ids], device=device), codec.id[EOS], max_new=80,
                                 temperature=temperature, structured=frozenset({codec.id[SQL], codec.id[CALC]}))
        out[name] = (text + " ->" if name == "chat" else text) + " " + codec.decode(
            [t for t in toks[0] if t not in codec._specials]).strip()
    return out


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--steps", type=int, default=15000)
    ap.add_argument("--batch", type=int, default=16)
    ap.add_argument("--accum", type=int, default=2, help="gradient accumulation (effective batch = batch x accum); "
                    "16 x 2 = the former 32 x 1, and fits a 6 GB card with RoPE + RMSNorm")
    ap.add_argument("--ctx", type=int, default=512)
    ap.add_argument("--d", type=int, default=384)
    ap.add_argument("--layers", type=int, default=8)
    ap.add_argument("--heads", type=int, default=6)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--warmup", type=int, default=500)
    ap.add_argument("--mix", default="tinystories=0.5,soda=0.5")
    ap.add_argument("--eval-every", type=int, default=500)
    ap.add_argument("--resume", action="store_true")
    ap.add_argument("--seed", type=int, default=0)
    ap.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    args = ap.parse_args()

    mix = {k: float(v) for k, v in (kv.split("=") for kv in args.mix.split(","))}
    if unknown := set(mix) - set(SOURCES):
        raise SystemExit(f"unknown source(s) in --mix: {', '.join(unknown)}")
    if not TOKENIZER_PATH.exists() or not all((CORPUS_DIR / f"{n}-train.bin").exists() for n in mix):
        raise SystemExit("No pretraining data: run `python -m erp_ml.scratch.corpus` first.")
    codec = Codec.load(TOKENIZER_PATH)
    device = torch.device(args.device)
    torch.manual_seed(args.seed)
    rng = np.random.default_rng(args.seed)

    if args.resume and PRETRAINED_PATH.exists():
        ckpt = torch.load(PRETRAINED_PATH, map_location=device, weights_only=False)
        config = Config.from_dict(ckpt["config"])
        start, history = ckpt["step"], ckpt.get("history", [])
    else:
        config = Config(vocab=codec.vocab_size, ctx=args.ctx, d=args.d, layers=args.layers, heads=args.heads,
                        dropout=0.0)
        ckpt, start, history = None, 0, []
    if config.vocab != codec.vocab_size:
        raise SystemExit("The tokenizer changed since this checkpoint; pretrain again without --resume.")
    model = TinyGPT(config).to(device)
    decay = [p for p in model.parameters() if p.dim() >= 2]
    no_decay = [p for p in model.parameters() if p.dim() < 2]
    opt = torch.optim.AdamW([{"params": decay, "weight_decay": 0.1}, {"params": no_decay, "weight_decay": 0.0}],
                            lr=args.lr, betas=(0.9, 0.95), fused=device.type == "cuda")
    if ckpt:
        model.load_state_dict(ckpt["state_dict"])
        opt.load_state_dict(ckpt["optimizer"])
    use_bf16 = device.type == "cuda" and torch.cuda.is_bf16_supported()
    train, val = Windows("train", mix), Windows("val", mix)
    tokens_per_step = args.batch * args.accum * config.ctx
    print(f"erp-tiny pretraining: {model.num_params() / 1e6:.1f}M parameters, context {config.ctx}, on {device}; "
          f"{tokens_per_step:,} tokens/step, steps {start}..{args.steps} "
          f"({(args.steps - start) * tokens_per_step / 1e6:.0f}M tokens)", flush=True)

    MODEL_DIR.mkdir(parents=True, exist_ok=True)
    started, seen = time.perf_counter(), 0
    for step in range(start, args.steps):
        for g in opt.param_groups:
            g["lr"] = lr_at(step, args.steps, args.lr, args.warmup)
        model.train()
        for _ in range(args.accum):
            x, y = train.batch(args.batch, config.ctx, rng, device)
            with torch.autocast(device.type, dtype=torch.bfloat16, enabled=use_bf16):
                logits, _ = model(x)
            loss = F.cross_entropy(logits.view(-1, logits.size(-1)).float(), y.reshape(-1)) / args.accum
            loss.backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
        opt.step()
        opt.zero_grad(set_to_none=True)
        seen += tokens_per_step

        if (step + 1) % 50 == 0 and (step + 1) % args.eval_every:
            rate = seen / (time.perf_counter() - started)
            eta = (args.steps - step - 1) * tokens_per_step / rate
            print(f"step {step + 1:>6}  loss {loss.item() * args.accum:.3f}  {rate / 1e3:.0f}k tok/s  "
                  f"ETA {eta / 60:.0f} min", flush=True)
        if (step + 1) % args.eval_every == 0 or step + 1 == args.steps:
            model.eval()
            vrng = np.random.default_rng(1)
            val_loss = {}
            with torch.no_grad(), torch.autocast(device.type, dtype=torch.bfloat16, enabled=use_bf16):
                for n in mix:
                    losses = []
                    for _ in range(20):
                        vx, vy = val.batch(args.batch, config.ctx, vrng, device, source=n)
                        vl, _ = model(vx)
                        losses.append(F.cross_entropy(vl.view(-1, vl.size(-1)).float(), vy.reshape(-1)).item())
                    val_loss[n] = round(sum(losses) / len(losses), 3)
            text = samples(model, codec, device)
            history.append({"step": step + 1, "loss": round(loss.item() * args.accum, 3), "val_loss": val_loss,
                            "samples": text, "minutes": round((time.perf_counter() - started) / 60, 1)})
            torch.save({"config": config.to_dict(), "state_dict": model.state_dict(), "optimizer": opt.state_dict(),
                        "step": step + 1, "history": history}, PRETRAINED_PATH)
            print(f"step {step + 1:>6}  val loss " + "  ".join(f"{k} {v}" for k, v in val_loss.items())
                  + "  (saved)", flush=True)
            for k, v in text.items():
                print(f"    {k}: {v[:220]}", flush=True)
    (MODEL_DIR / "pretraining.json").write_text(json.dumps({"args": vars(args), "config": config.to_dict(),
                                                            "params": model.num_params(), "history": history},
                                                           indent=2), encoding="utf-8")
    print(f"Pretrained model -> {PRETRAINED_PATH}")


if __name__ == "__main__":
    main()
