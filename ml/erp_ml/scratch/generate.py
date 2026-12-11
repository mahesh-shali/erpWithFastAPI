"""Running the trained model: a question (and the conversation so far) -> SQL, a calculator expression or a reply.

    python -m erp_ml.scratch.generate "How many customers are in Pune?" "what is 18% of 2500" "hello"
"""
import argparse
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path

import torch

from . import CHECKPOINT_PATH, TOKENIZER_PATH
from .model import Config, TinyGPT
from .tokenizer import CALC, EOS, SQL, Codec, Parsed

MAX_NEW = 256


@dataclass
class Prediction(Parsed):
    confidence: float = 0.0   # mean probability of the tokens it wrote (1.0 = completely sure)


def predict_batch(model: TinyGPT, codec: Codec, questions: list[str], device, batch: int = 64,
                  histories: list[list[tuple[str, str]]] | None = None, temperature: float = 0.0
                  ) -> list[Prediction]:
    """Prompts of the same length go through together (no padding needed)."""
    max_prompt = model.config.ctx - MAX_NEW // 2
    prompts = [codec.prompt(q, (histories or [None] * len(questions))[i], max_prompt)
               for i, q in enumerate(questions)]
    groups: dict[int, list[int]] = defaultdict(list)
    for i, p in enumerate(prompts):
        groups[len(p)].append(i)
    structured = frozenset({codec.id[SQL], codec.id[CALC]})
    out: list[Prediction | None] = [None] * len(questions)
    for idxs in groups.values():
        for s in range(0, len(idxs), batch):
            chunk = idxs[s:s + batch]
            x = torch.tensor([prompts[i] for i in chunk], device=device)
            tokens, conf = model.generate(x, codec.id[EOS], MAX_NEW, temperature=temperature, structured=structured)
            for i, toks, c in zip(chunk, tokens, conf):
                p = codec.parse(toks)
                out[i] = Prediction(p.kind, p.sql, p.intro, p.expr, p.text, confidence=round(c, 4))
    return out  # type: ignore[return-value]


class ScratchModel:
    def __init__(self, checkpoint: Path = CHECKPOINT_PATH, tokenizer: Path = TOKENIZER_PATH, device: str | None = None):
        if not checkpoint.exists():
            raise SystemExit(f"No trained model at {checkpoint}: run `python -m erp_ml.scratch` first.")
        self.device = torch.device(device or ("cuda" if torch.cuda.is_available() else "cpu"))
        ckpt = torch.load(checkpoint, map_location=self.device, weights_only=True)
        self.model = TinyGPT(Config.from_dict(ckpt["config"])).to(self.device).eval()
        self.model.load_state_dict(ckpt["state_dict"])
        self.codec = Codec.load(tokenizer)

    def predict(self, questions: list[str], histories: list[list[tuple[str, str]]] | None = None,
                temperature: float = 0.0) -> list[Prediction]:
        return predict_batch(self.model, self.codec, questions, self.device, histories=histories,
                             temperature=temperature)


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("question", nargs="+")
    ap.add_argument("--temperature", type=float, default=0.7, help="for chat replies (SQL and maths stay greedy)")
    ap.add_argument("--device", default=None)
    args = ap.parse_args()
    for q, p in zip(args.question, ScratchModel(device=args.device).predict(args.question,
                                                                            temperature=args.temperature)):
        print(f"Q: {q}\n  {p.kind}  confidence {p.confidence:.2f}")
        print({"sql": f"  {p.sql}\n  intro: {p.intro}", "calc": f"  {p.expr}", "text": f"  {p.text}"}.get(p.kind, ""))


if __name__ == "__main__":
    main()
