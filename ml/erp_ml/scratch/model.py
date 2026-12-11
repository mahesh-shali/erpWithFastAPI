"""The network itself: a small GPT-style Transformer decoder, written out in plain PyTorch.

    token embeddings -> N x [RMSNorm -> causal self-attention (rotary positions) -> RMSNorm -> MLP] -> RMSNorm -> logits

Positions are rotary (RoPE: q and k are rotated by an angle that grows with the position, so attention scores depend
on the distance between tokens) and the norms are RMSNorm, as in Llama / Qwen. Checkpoints made before that
(`pos="learned"`, `norm="layer"`: learned position embeddings and LayerNorm, GPT-2 style) still load: a config
without those keys is read as the old architecture (`Config.from_dict`).

Default size (d=256, 6 layers, 8 heads) is ~6M parameters: about 25 MB in fp32, trains in minutes on a 6 GB card
and answers in well under a second on a CPU. `generate` keeps a key/value cache so each new token costs one step.
"""
import math
from dataclasses import asdict, dataclass

import torch
import torch.nn as nn
import torch.nn.functional as F


@dataclass
class Config:
    vocab: int
    ctx: int = 384        # longest sequence (prompt + SQL + intro) in tokens
    d: int = 256          # width
    layers: int = 6
    heads: int = 8
    dropout: float = 0.1
    pos: str = "rope"     # "rope" (rotary) | "learned" (position embedding table, checkpoints before rotary)
    norm: str = "rms"     # "rms" (RMSNorm) | "layer" (LayerNorm, checkpoints before RMSNorm)
    rope_base: float = 10000.0

    def __post_init__(self):
        if self.pos not in ("rope", "learned") or self.norm not in ("rms", "layer"):
            raise ValueError(f"unknown architecture pos={self.pos!r} norm={self.norm!r}")
        if self.d % self.heads or (self.pos == "rope" and (self.d // self.heads) % 2):
            raise ValueError("d must split into heads of even size")

    def to_dict(self) -> dict:
        return asdict(self)

    @classmethod
    def from_dict(cls, d: dict) -> "Config":
        """A checkpoint's config; one saved before these settings existed is the GPT-2 style architecture."""
        return cls(**{"pos": "learned", "norm": "layer", **d})


def make_norm(c: Config) -> nn.Module:
    return nn.RMSNorm(c.d, eps=1e-6) if c.norm == "rms" else nn.LayerNorm(c.d)


class Rotary(nn.Module):
    """Rotary position embedding (half-split layout, as in GPT-NeoX / Llama): each pair (x_i, x_{i+h/2}) of a
    head's query / key is rotated by position x frequency_i. The tables are buffers, not weights: nothing to learn,
    nothing in the state dict."""

    def __init__(self, head_dim: int, ctx: int, base: float):
        super().__init__()
        inv = 1.0 / base ** (torch.arange(0, head_dim, 2, dtype=torch.float32) / head_dim)
        angles = torch.outer(torch.arange(ctx, dtype=torch.float32), inv)  # (ctx, head_dim / 2)
        self.register_buffer("cos", angles.cos(), persistent=False)
        self.register_buffer("sin", angles.sin(), persistent=False)

    def forward(self, x: torch.Tensor, offset: int) -> torch.Tensor:  # x: (B, heads, T, head_dim)
        T = x.size(2)
        cos, sin = self.cos[offset:offset + T].to(x.dtype), self.sin[offset:offset + T].to(x.dtype)
        x1, x2 = x.chunk(2, dim=-1)
        return torch.cat([x1 * cos - x2 * sin, x1 * sin + x2 * cos], dim=-1)


class Block(nn.Module):
    def __init__(self, c: Config):
        super().__init__()
        self.heads, self.p = c.heads, c.dropout
        self.ln1, self.ln2 = make_norm(c), make_norm(c)
        self.qkv = nn.Linear(c.d, 3 * c.d)
        self.proj = nn.Linear(c.d, c.d)
        self.mlp = nn.Sequential(nn.Linear(c.d, 4 * c.d), nn.GELU(), nn.Linear(4 * c.d, c.d))
        self.drop = nn.Dropout(c.dropout)

    def forward(self, x, past=None, rope: Rotary | None = None, offset: int = 0):
        B, T, C = x.shape
        q, k, v = self.qkv(self.ln1(x)).split(C, dim=2)
        q, k, v = (t.view(B, T, self.heads, C // self.heads).transpose(1, 2) for t in (q, k, v))
        if rope is not None:  # cached keys were rotated when they were computed
            q, k = rope(q, offset), rope(k, offset)
        if past is not None:  # decoding one token: it may look at everything before it
            k, v = torch.cat([past[0], k], 2), torch.cat([past[1], v], 2)
        y = F.scaled_dot_product_attention(q, k, v, is_causal=past is None and T > 1,
                                           dropout_p=self.p if self.training else 0.0)
        x = x + self.drop(self.proj(y.transpose(1, 2).reshape(B, T, C)))
        x = x + self.drop(self.mlp(self.ln2(x)))
        return x, (k, v)


class TinyGPT(nn.Module):
    def __init__(self, c: Config):
        super().__init__()
        self.config = c
        self.tok = nn.Embedding(c.vocab, c.d)
        if c.pos == "learned":
            self.pos = nn.Embedding(c.ctx, c.d)
        else:
            self.rope = Rotary(c.d // c.heads, c.ctx, c.rope_base)
        self.drop = nn.Dropout(c.dropout)
        self.blocks = nn.ModuleList(Block(c) for _ in range(c.layers))
        self.ln = make_norm(c)
        self.head = nn.Linear(c.d, c.vocab, bias=False)
        self.head.weight = self.tok.weight  # tied input/output embeddings
        self.apply(self._init)
        for name, p in self.named_parameters():  # GPT-2 style: residual projections scaled by depth
            if name.endswith("proj.weight") or name.endswith("mlp.2.weight"):
                nn.init.normal_(p, 0.0, 0.02 / math.sqrt(2 * c.layers))

    @staticmethod
    def _init(m):
        if isinstance(m, (nn.Linear, nn.Embedding)):
            nn.init.normal_(m.weight, 0.0, 0.02)
        if isinstance(m, nn.Linear) and m.bias is not None:
            nn.init.zeros_(m.bias)

    def num_params(self) -> int:
        return sum(p.numel() for p in self.parameters())

    def forward(self, idx, past=None):
        T = idx.size(1)
        offset = past[0][0].size(2) if past else 0
        if offset + T > self.config.ctx:
            raise ValueError(f"sequence of {offset + T} tokens is longer than the context ({self.config.ctx})")
        x = self.tok(idx)
        rope = None
        if self.config.pos == "learned":
            x = x + self.pos(torch.arange(offset, offset + T, device=idx.device))
        else:
            rope = self.rope
        x = self.drop(x)
        cache = []
        for i, block in enumerate(self.blocks):
            x, kv = block(x, past[i] if past else None, rope, offset)
            cache.append(kv)
        return self.head(self.ln(x)), cache

    @torch.no_grad()
    def generate(self, prompts: torch.Tensor, eos: int, max_new: int = 256, temperature: float = 0.0,
                 top_k: int = 40, structured: frozenset[int] = frozenset()) -> tuple[list[list[int]], list[float]]:
        """Decoding for a batch of prompts of equal length. The first token is always the most likely one; a row
        that starts with a `structured` token (<sql>, <calc>) stays greedy, so SQL and maths are deterministic, and
        any other row (a chat reply) is sampled at `temperature` from the `top_k` tokens (0 = greedy everywhere).
        Returns the new tokens per row (up to and including <eos>) and each row's mean token probability."""
        self.eval()
        B, T = prompts.shape
        max_new = min(max_new, self.config.ctx - T)
        logits, past = self(prompts)
        outs: list[list[int]] = [[] for _ in range(B)]
        logp_sum = torch.zeros(B, device=prompts.device)
        done = torch.zeros(B, dtype=torch.bool, device=prompts.device)
        sampled = torch.zeros(B, dtype=torch.bool, device=prompts.device)
        struct = torch.tensor(sorted(structured), dtype=torch.long, device=prompts.device)
        for step in range(max_new):
            raw = logits[:, -1].float()
            logp = F.log_softmax(raw, dim=-1)
            nxt = logp.argmax(-1)
            if step == 0 and temperature > 0:
                sampled = ~torch.isin(nxt, struct) if len(struct) else torch.ones_like(sampled)
            elif temperature > 0 and bool(sampled.any()):
                scaled = raw / temperature
                kth = scaled.topk(min(top_k, scaled.size(-1)), dim=-1).values[:, -1:]
                probs = F.softmax(scaled.masked_fill(scaled < kth, float("-inf")), dim=-1)
                nxt = torch.where(sampled, torch.multinomial(probs, 1).squeeze(1), nxt)
            logp_sum += torch.where(done, 0.0, logp.gather(1, nxt[:, None]).squeeze(1))
            for b in (~done).nonzero().flatten().tolist():
                outs[b].append(int(nxt[b]))
            done |= nxt == eos
            if bool(done.all()) or step == max_new - 1:
                break
            logits, past = self(nxt[:, None], past)
        conf = [math.exp(float(logp_sum[b]) / max(1, len(outs[b]))) for b in range(B)]
        return outs, conf
