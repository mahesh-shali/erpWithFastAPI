"""Stage 1 data: public English text -> your own tokenizer -> pre-tokenized .bin files for pretraining.

    TinyStories  roneneldan/TinyStories  CDLA-Sharing-1.0  ~2.1M short stories in simple, grammatical English
    SODA         allenai/soda            CC BY 4.0         ~1.2M everyday two-person conversations

Both were written by other AI models (GPT-3.5/4) for research on small models; only the *text* is used, the
model and its weights are yours. Downloads go to ml/data/corpus/ (gitignored), ~1.8 GB, once.

The tokenizer is trained on a sample of that text plus all your ERP fine-tuning text (questions, SQL, replies,
maths), so SQL keywords and your names get their own tokens. Each source becomes a flat array of uint16 token ids:
stories are `<doc> text`, conversations are `<doc> <user> turn <assistant> turn <eos> <user> ...`.

    python -m erp_ml.scratch.corpus                 # download + tokenizer + .bin files (needs data/scratch/train.jsonl)
    python -m erp_ml.scratch.corpus --erp-only      # tokenizer from your ERP text only (no download, no pretraining)
"""
import argparse
import json
import time
from pathlib import Path

import numpy as np

from ..common import read_jsonl
from . import CORPUS_DIR, MODEL_DIR, TOKENIZER_PATH, TRAIN_PATH
from .tokenizer import ASSISTANT, DOC, EOS, USER, Codec, clean, train_tokenizer

SOURCES = {
    "tinystories": {"repo": "roneneldan/TinyStories", "train": "data/train-", "val": "data/validation-"},
    "soda": {"repo": "allenai/soda", "train": "train.parquet", "val": "valid.parquet"},
}


def download(name: str) -> dict[str, list[Path]]:
    from huggingface_hub import HfApi, hf_hub_download

    src = SOURCES[name]
    info = HfApi().dataset_info(src["repo"])
    out: dict[str, list[Path]] = {"train": [], "val": []}
    for f in sorted(s.rfilename for s in info.siblings):
        for split in ("train", "val"):
            if f.endswith(".parquet") and f.startswith(src[split]):
                out[split].append(Path(hf_hub_download(src["repo"], f, repo_type="dataset", revision=info.sha,
                                                       local_dir=CORPUS_DIR / name)))
    (CORPUS_DIR / name / "SOURCE.json").write_text(json.dumps({"repo": src["repo"], "revision": info.sha,
                                                               "license": [t for t in info.tags or []
                                                                           if t.startswith("license:")]}),
                                                   encoding="utf-8")
    return out


def documents(name: str, files: list[Path]):
    """Stories as text; conversations as a list of turns."""
    import pyarrow.parquet as pq

    for f in files:
        if name == "tinystories":
            for text in pq.read_table(f, columns=["text"]).column("text").to_pylist():
                if text and text.strip():
                    yield clean(text)
        else:
            for turns in pq.read_table(f, columns=["dialogue"]).column("dialogue").to_pylist():
                turns = [clean(t) for t in turns or [] if t and t.strip()]
                if len(turns) >= 2:
                    yield turns


def encode_docs(codec: Codec, docs: list) -> list[int]:
    """A batch of stories or conversations -> one flat token list."""
    ids: list[int] = []
    if docs and isinstance(docs[0], str):
        for enc in codec.encode_batch(docs):
            ids += [codec.id[DOC], *enc]
        return ids
    flat = [t for turns in docs for t in turns[: len(turns) // 2 * 2]]
    enc = iter(codec.encode_batch(flat))
    for turns in docs:
        ids.append(codec.id[DOC])
        for _ in range(len(turns) // 2):
            ids += [codec.id[USER], *next(enc), codec.id[ASSISTANT], *next(enc), codec.id[EOS]]
    return ids


def write_bin(codec: Codec, name: str, files: list[Path], path: Path, max_tokens: int, batch: int = 2000) -> int:
    path.parent.mkdir(parents=True, exist_ok=True)
    n, buf = 0, []
    with path.open("wb") as f:
        for doc in documents(name, files):
            buf.append(doc)
            if len(buf) >= batch:
                ids = encode_docs(codec, buf)[: max_tokens - n]
                np.asarray(ids, dtype=np.uint16).tofile(f)
                n, buf = n + len(ids), []
                if n >= max_tokens:
                    break
        if buf and n < max_tokens:
            ids = encode_docs(codec, buf)[: max_tokens - n]
            np.asarray(ids, dtype=np.uint16).tofile(f)
            n += len(ids)
    return n


def erp_texts() -> list[str]:
    rows = read_jsonl(TRAIN_PATH)
    if not rows:
        raise SystemExit(f"No fine-tuning data yet: run `python -m erp_ml.scratch.data` first ({TRAIN_PATH}).")
    return [t for ex in rows for t in (ex["question"], ex.get("sql"), ex.get("intro"), ex.get("reply"), ex.get("calc"))
            if t]


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--erp-only", action="store_true", help="no download: tokenizer from your ERP text only")
    ap.add_argument("--vocab", type=int, default=8192)
    ap.add_argument("--max-tokens", type=int, default=250_000_000, help="per source (train split)")
    ap.add_argument("--tokenizer-sample", type=int, default=300_000, help="documents per source for the tokenizer")
    args = ap.parse_args()

    MODEL_DIR.mkdir(parents=True, exist_ok=True)
    erp = erp_texts()
    if args.erp_only:
        codec = Codec(train_tokenizer(erp, min(args.vocab, 3000)))
        codec.tok.save(str(TOKENIZER_PATH))
        print(f"Tokenizer from ERP text only: {codec.vocab_size} tokens -> {TOKENIZER_PATH}")
        return

    started = time.perf_counter()
    files = {name: download(name) for name in SOURCES}
    print(f"Downloaded in {time.perf_counter() - started:.0f}s: "
          + ", ".join(f"{n}: {len(f['train'])} train / {len(f['val'])} val files" for n, f in files.items()))

    def sample():
        for name in SOURCES:
            for i, doc in enumerate(documents(name, files[name]["train"])):
                if i >= args.tokenizer_sample:
                    break
                yield from ([doc] if isinstance(doc, str) else doc)
        for _ in range(3):  # weigh your SQL and names up, so they get their own tokens
            yield from erp

    started = time.perf_counter()
    codec = Codec(train_tokenizer(sample(), args.vocab))
    codec.tok.save(str(TOKENIZER_PATH))
    print(f"Tokenizer: {codec.vocab_size} tokens in {time.perf_counter() - started:.0f}s -> {TOKENIZER_PATH}")

    stats = {}
    for name in SOURCES:
        for split, cap in (("train", args.max_tokens), ("val", 2_000_000)):
            started = time.perf_counter()
            n = write_bin(codec, name, files[name][split], CORPUS_DIR / f"{name}-{split}.bin", cap)
            stats[f"{name}-{split}"] = n
            print(f"  {name}-{split}: {n / 1e6:.1f}M tokens in {time.perf_counter() - started:.0f}s")
    (CORPUS_DIR / "stats.json").write_text(json.dumps({"vocab": codec.vocab_size, "tokens": stats}, indent=2),
                                           encoding="utf-8")


if __name__ == "__main__":
    main()
