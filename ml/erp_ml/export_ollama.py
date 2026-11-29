"""Step 5: merge the LoRA adapter into the base model, convert it to GGUF and register it with Ollama as `erp-sql`.

    merged safetensors --(llama.cpp convert_hf_to_gguf.py)--> model-f16.gguf --(llama-quantize)--> model.gguf
    Modelfile (FROM model.gguf + the base model's chat template) --(ollama create)--> erp-sql

Ollama 0.40+ no longer imports Hugging Face safetensors for Qwen2 (that path now goes through its MLX engine)
and has no q4_K_M quantizer, so the conversion uses llama.cpp's own tools. They are downloaded once, pinned to
LLAMA_CPP_TAG, into ml/tools/ (gitignored). GGUF is also what the Render model server (ml/deploy) loads.
The chat template (incl. tool calling) is copied from Ollama's build of the base model, so the AI service's
`run_sql` tool calls come back as real tool calls.

    python -m erp_ml.export_ollama                      # q4_K_M, ~1 GB for 1.5B
    python -m erp_ml.export_ollama --skip-merge         # merged weights already in outputs/erp-sql-merged
    # then in ai-service/.env:  LOCAL_LLM_BASE_URL=http://localhost:11434/v1   LOCAL_LLM_MODEL=erp-sql
"""
import argparse
import json
import os
import platform
import shutil
import subprocess
import sys
import tarfile
import urllib.request
import zipfile
from pathlib import Path

from .common import ML_DIR, OUTPUTS

# Ollama's build of each Hugging Face base, for its tool-calling chat template
OLLAMA_BASE = {
    "Qwen/Qwen2.5-0.5B-Instruct": "qwen2.5:0.5b",
    "Qwen/Qwen2.5-1.5B-Instruct": "qwen2.5:1.5b",
    "Qwen/Qwen2.5-3B-Instruct": "qwen2.5:3b",
    "Qwen/Qwen2.5-7B-Instruct": "qwen2.5:7b",
}

LLAMA_CPP_TAG = "b12000"  # 2026-10-30; bump deliberately (convert script and quantizer come from the same tag)
LLAMA_CPP_RELEASE = f"https://github.com/ggml-org/llama.cpp/releases/download/{LLAMA_CPP_TAG}"
LLAMA_CPP_BINARIES = {  # (system, machine) -> release asset with llama-quantize
    ("Windows", "AMD64"): f"llama-{LLAMA_CPP_TAG}-bin-win-cpu-x64.zip",
    ("Linux", "x86_64"): f"llama-{LLAMA_CPP_TAG}-bin-ubuntu-x64.tar.gz",
}
TOOLS = ML_DIR / "tools"
GGUF_NAME = "model.gguf"


def ollama(*args: str, capture: bool = False) -> str:
    exe = shutil.which("ollama")
    if not exe:
        raise SystemExit("`ollama` not found. Install it from https://ollama.com and open a new terminal.")
    done = subprocess.run([exe, *args], check=True, text=True, encoding="utf-8",
                          stdout=subprocess.PIPE if capture else None)
    return done.stdout or ""


def modelfile(weights: Path, template: str, num_ctx: int) -> str:
    # The schema prompt is ~2k tokens and query results add more: a bigger context than Ollama's default
    # keeps the prompt from being cut off silently.
    return (f'FROM {weights.as_posix()}\n'
            f'TEMPLATE """{template}"""\n'
            f'PARAMETER num_ctx {num_ctx}\n'
            'PARAMETER temperature 0.1\n'
            'PARAMETER stop "<|im_end|>"\n'
            'PARAMETER stop "<|endoftext|>"\n')


def _download(url: str, dest: Path) -> None:
    print(f"Downloading {url} ...")
    tmp = dest.with_suffix(dest.suffix + ".part")
    with urllib.request.urlopen(url, timeout=120) as r, tmp.open("wb") as f:
        shutil.copyfileobj(r, f)
    tmp.replace(dest)


def _extract(archive: Path, into: Path) -> None:
    into.mkdir(parents=True, exist_ok=True)
    if archive.name.endswith(".zip"):
        with zipfile.ZipFile(archive) as z:
            for member in z.namelist():  # refuse paths that escape the target folder
                if not (into / member).resolve().is_relative_to(into.resolve()):
                    raise SystemExit(f"Unsafe path in {archive.name}: {member}")
            z.extractall(into)
    else:
        with tarfile.open(archive) as t:
            t.extractall(into, filter="data")


def llama_cpp_tools() -> tuple[Path, Path]:
    """(convert_hf_to_gguf.py, llama-quantize), downloaded once into ml/tools/llama.cpp-<tag>/."""
    root = TOOLS / f"llama.cpp-{LLAMA_CPP_TAG}"
    src = root / f"llama.cpp-{LLAMA_CPP_TAG}"
    convert = src / "convert_hf_to_gguf.py"
    if not convert.exists():
        archive = root / "source.tar.gz"
        root.mkdir(parents=True, exist_ok=True)
        _download(f"https://github.com/ggml-org/llama.cpp/archive/refs/tags/{LLAMA_CPP_TAG}.tar.gz", archive)
        _extract(archive, root)
        archive.unlink()

    exe_name = "llama-quantize.exe" if os.name == "nt" else "llama-quantize"
    found = next((p for p in (root / "bin").rglob(exe_name)), None) if (root / "bin").exists() else None
    if found is None:
        asset = LLAMA_CPP_BINARIES.get((platform.system(), platform.machine()))
        if asset is None:
            raise SystemExit(f"No llama.cpp build mapped for {platform.system()} {platform.machine()}: add one to "
                             "LLAMA_CPP_BINARIES, or use --quantize '' (16-bit GGUF, no quantizer needed).")
        archive = root / asset
        _download(f"{LLAMA_CPP_RELEASE}/{asset}", archive)
        _extract(archive, root / "bin")
        archive.unlink()
        found = next((root / "bin").rglob(exe_name))
        if os.name != "nt":
            found.chmod(0o755)
    return convert, found


def to_gguf(merged: Path, out_dir: Path, quantize: str) -> Path:
    """Merged safetensors -> GGUF (16-bit), then -> `quantize` (e.g. Q4_K_M) unless empty."""
    convert, quantizer = llama_cpp_tools()
    out_dir.mkdir(parents=True, exist_ok=True)
    f16 = out_dir / "model-f16.gguf"
    print(f"Converting {merged} to GGUF ...")
    env = {**os.environ, "PYTHONPATH": str(convert.parent / "gguf-py")}  # the gguf package from the same tag
    subprocess.run([sys.executable, str(convert), str(merged), "--outtype", "f16", "--outfile", str(f16)],
                   check=True, env=env)
    if not quantize:
        return f16
    final = out_dir / GGUF_NAME
    print(f"Quantizing to {quantize} ...")
    subprocess.run([str(quantizer), str(f16), str(final), quantize.upper()], check=True)
    f16.unlink()
    return final


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--adapter", type=Path, default=OUTPUTS / "erp-sql-lora")
    ap.add_argument("--merged", type=Path, default=OUTPUTS / "erp-sql-merged")
    ap.add_argument("--gguf-dir", type=Path, default=OUTPUTS / "erp-sql-gguf")
    ap.add_argument("--name", default="erp-sql", help="Ollama model name")
    ap.add_argument("--quantize", default="Q4_K_M", help="llama.cpp type (Q4_K_M, Q5_K_M, Q8_0); '' = 16-bit")
    ap.add_argument("--num-ctx", type=int, default=8192)
    ap.add_argument("--skip-merge", action="store_true", help="reuse the merged weights in --merged")
    args = ap.parse_args()

    info = json.loads((args.adapter / "training.json").read_text(encoding="utf-8"))
    base = info["base"]
    ollama_base = OLLAMA_BASE.get(base)
    if not ollama_base:
        raise SystemExit(f"No Ollama template mapping for {base}; add it to OLLAMA_BASE.")

    if not (args.skip_merge and (args.merged / "config.json").exists()):
        import torch
        from peft import PeftModel
        from transformers import AutoModelForCausalLM, AutoTokenizer

        print(f"Merging {args.adapter} into {base} (16-bit, on the CPU) ...")
        model = AutoModelForCausalLM.from_pretrained(base, torch_dtype=torch.bfloat16)
        model = PeftModel.from_pretrained(model, args.adapter).merge_and_unload()
        model.save_pretrained(args.merged, safe_serialization=True)
        AutoTokenizer.from_pretrained(args.adapter).save_pretrained(args.merged)
        del model

    weights = to_gguf(args.merged, args.gguf_dir, args.quantize)

    print(f"Fetching the chat template from {ollama_base} ...")
    ollama("pull", ollama_base)
    template = ollama("show", ollama_base, "--template", capture=True).strip()

    path = ML_DIR / "Modelfile"
    path.write_text(modelfile(weights.resolve(), template, args.num_ctx), encoding="utf-8")
    ollama("create", args.name, "-f", str(path))
    print(f"\nOllama model `{args.name}` is ready ({weights.stat().st_size / 1e9:.2f} GB; try: ollama run {args.name}). "
          f"To use it in the chat, set in ai-service/.env:\n  LOCAL_LLM_BASE_URL=http://localhost:11434/v1\n"
          f"  LOCAL_LLM_MODEL={args.name}\nand restart the AI service. Compare it with the base model: "
          "python -m erp_ml.evaluate")


if __name__ == "__main__":
    main()
