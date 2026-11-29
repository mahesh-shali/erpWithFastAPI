"""Step 4: fine-tune a small open model on your conversations with LoRA (on the GPU).

LoRA freezes the base model and trains small low-rank matrices added to its attention and MLP layers
(~1% of the weights), so a 1.5B model trains on a 6 GB laptop GPU. With --load-4bit (default) the frozen base
is stored in 4 bits (QLoRA). Loss is computed only on what the assistant wrote (tool calls with SQL, and the
final answer); the system prompt, question and query results are context.

    python -m erp_ml.train_lora                                  # Qwen2.5-1.5B-Instruct, 3 epochs
    python -m erp_ml.train_lora --base Qwen/Qwen2.5-0.5B-Instruct  # faster / if you run out of GPU memory
"""
import argparse
import json
import math
from pathlib import Path

from .common import OUTPUTS, TRAIN, VAL, read_jsonl
from .dataset import _render_with, assistant_spans


def encode(tokenizer, example: dict, max_len: int) -> dict | None:
    """input_ids + labels (-100 = not learned). None if the example is longer than max_len."""
    text, spans = assistant_spans(_render_with(tokenizer, example["tools"]), example["messages"])
    enc = tokenizer(text, add_special_tokens=False, return_offsets_mapping=True)
    ids = enc["input_ids"]
    if len(ids) > max_len:
        return None
    labels = [tok if any(s <= start < e for s, e in spans) else -100
              for tok, (start, _end) in zip(ids, enc["offset_mapping"])]
    return {"input_ids": ids, "labels": labels}


def assistant_loss(causal_lm, input_ids, attention_mask, labels, num_items=None):
    """Cross-entropy on the learned tokens only, without materialising logits for the whole sequence.

    Every example starts with the ~1.6k-token schema prompt but only ~80 tokens are learned (labels != -100).
    The standard forward computes vocab-sized logits (152k for Qwen) at every position: ~1.8 GB in fp32 for a
    3k-token example plus its gradient, which doesn't fit a 6 GB GPU. Here the LM head runs only where a token
    is learned; the loss is identical. `causal_lm` = the *ForCausalLM (with LoRA layers injected), `num_items`
    = learned tokens in the whole accumulated batch (Trainer), else the mean over this batch.
    """
    import torch.nn.functional as F

    hidden = causal_lm.model(input_ids=input_ids, attention_mask=attention_mask).last_hidden_state
    target = labels[:, 1:]                       # position t predicts token t+1
    keep = target != -100
    logits = causal_lm.lm_head(hidden[:, :-1][keep]).float()
    loss = F.cross_entropy(logits, target[keep], reduction="sum")
    return loss / (num_items if num_items is not None else keep.sum().clamp(min=1))


def _trainer_class():
    from transformers import Trainer

    class AssistantLossTrainer(Trainer):
        def compute_loss(self, model, inputs, return_outputs=False, num_items_in_batch=None):
            causal_lm = model.get_base_model() if hasattr(model, "get_base_model") else model
            loss = assistant_loss(causal_lm, inputs["input_ids"], inputs["attention_mask"], inputs["labels"],
                                  num_items_in_batch)
            return (loss, {"loss": loss}) if return_outputs else loss

    return AssistantLossTrainer


class Collator:
    def __init__(self, pad_id: int):
        self.pad_id = pad_id

    def __call__(self, batch: list[dict]):
        import torch

        n = max(len(b["input_ids"]) for b in batch)
        ids = torch.full((len(batch), n), self.pad_id, dtype=torch.long)
        labels = torch.full((len(batch), n), -100, dtype=torch.long)
        mask = torch.zeros((len(batch), n), dtype=torch.long)
        for i, b in enumerate(batch):
            k = len(b["input_ids"])
            ids[i, :k] = torch.tensor(b["input_ids"])
            labels[i, :k] = torch.tensor(b["labels"])
            mask[i, :k] = 1
        return {"input_ids": ids, "labels": labels, "attention_mask": mask}


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--base", default="Qwen/Qwen2.5-1.5B-Instruct", help="Hugging Face model id")
    ap.add_argument("--out", type=Path, default=OUTPUTS / "erp-sql-lora")
    ap.add_argument("--epochs", type=float, default=3)
    ap.add_argument("--lr", type=float, default=2e-4)
    ap.add_argument("--rank", type=int, default=16, help="LoRA rank: capacity of the adapter")
    ap.add_argument("--max-len", type=int, default=4096, help="longer examples are skipped")
    ap.add_argument("--grad-accum", type=int, default=8, help="effective batch size (batch is 1)")
    ap.add_argument("--load-4bit", action=argparse.BooleanOptionalAction, default=True)
    args = ap.parse_args()

    import torch
    from peft import LoraConfig, get_peft_model, prepare_model_for_kbit_training
    from transformers import AutoModelForCausalLM, AutoTokenizer, BitsAndBytesConfig, TrainingArguments

    if not torch.cuda.is_available():
        raise SystemExit("No CUDA GPU visible to PyTorch. Check `nvidia-smi` and that torch is the +cu124 build.")
    print(f"GPU: {torch.cuda.get_device_name(0)}, "
          f"{torch.cuda.get_device_properties(0).total_memory / 2**30:.1f} GB")

    tokenizer = AutoTokenizer.from_pretrained(args.base)
    data = {}
    for name, path in (("train", TRAIN), ("val", VAL)):
        rows = read_jsonl(path)
        encoded = [e for e in (encode(tokenizer, r, args.max_len) for r in rows) if e]
        data[name] = encoded
        lengths = sorted(len(e["input_ids"]) for e in encoded) or [0]
        print(f"{name}: {len(encoded)}/{len(rows)} examples fit in {args.max_len} tokens "
              f"(median {lengths[len(lengths) // 2]}, max {lengths[-1]})")
    if not data["train"]:
        raise SystemExit(f"No training examples: run `python -m erp_ml.dataset` first ({TRAIN}).")

    dtype = torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16
    quant = BitsAndBytesConfig(load_in_4bit=True, bnb_4bit_quant_type="nf4", bnb_4bit_use_double_quant=True,
                               bnb_4bit_compute_dtype=dtype) if args.load_4bit else None
    model = AutoModelForCausalLM.from_pretrained(args.base, torch_dtype=dtype, quantization_config=quant,
                                                 device_map={"": 0}, attn_implementation="sdpa")
    if args.load_4bit:
        model = prepare_model_for_kbit_training(model, use_gradient_checkpointing=True)
    else:
        model.gradient_checkpointing_enable()
        model.enable_input_require_grads()
    model = get_peft_model(model, LoraConfig(
        r=args.rank, lora_alpha=args.rank * 2, lora_dropout=0.05, task_type="CAUSAL_LM",
        target_modules=["q_proj", "k_proj", "v_proj", "o_proj", "gate_proj", "up_proj", "down_proj"]))
    model.print_trainable_parameters()

    steps_per_epoch = math.ceil(len(data["train"]) / args.grad_accum)
    trainer = _trainer_class()(
        model=model,
        args=TrainingArguments(
            output_dir=str(args.out / "checkpoints"),
            num_train_epochs=args.epochs,
            per_device_train_batch_size=1,
            per_device_eval_batch_size=1,
            gradient_accumulation_steps=args.grad_accum,
            learning_rate=args.lr,
            lr_scheduler_type="cosine",
            warmup_ratio=0.05,
            bf16=dtype == torch.bfloat16,
            fp16=dtype == torch.float16,
            logging_steps=max(1, steps_per_epoch // 5),
            eval_strategy="epoch" if data["val"] else "no",
            save_strategy="epoch",
            save_total_limit=1,
            report_to="none",
            gradient_checkpointing=True,
            gradient_checkpointing_kwargs={"use_reentrant": False},
            remove_unused_columns=False,
            prediction_loss_only=True,       # eval = eval_loss; no full-sequence logits (see assistant_loss)
        ),
        train_dataset=data["train"],
        eval_dataset=data["val"] or None,
        data_collator=Collator(tokenizer.pad_token_id or tokenizer.eos_token_id),
    )
    trainer.train()

    args.out.mkdir(parents=True, exist_ok=True)
    model.save_pretrained(args.out)
    tokenizer.save_pretrained(args.out)
    (args.out / "training.json").write_text(json.dumps(
        {"base": args.base, "epochs": args.epochs, "lr": args.lr, "rank": args.rank, "max_len": args.max_len,
         "train_examples": len(data["train"]), "val_examples": len(data["val"]),
         "log": trainer.state.log_history}, indent=2), encoding="utf-8")
    print(f"Saved the LoRA adapter to {args.out}. Next: python -m erp_ml.export_ollama")


if __name__ == "__main__":
    main()
