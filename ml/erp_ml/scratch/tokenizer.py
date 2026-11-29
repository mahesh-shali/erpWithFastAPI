"""Your own tokenizer and the chat format both training stages share.

Byte-level BPE learned from your English corpus and your ERP questions/SQL (nothing downloaded). Byte-level
means any text can be encoded, even names it never saw. Digits are split one per token, so "Customer 205" and
"2400" are copied digit by digit, which matters for SQL literals and the calculator.

A conversation is a sequence of turns; the model learns to write the assistant's part:

    <user> How many customers are in Pune? <assistant> <sql> SELECT ... ILIKE 'Pune' <intro> Customers in Pune <eos>
    <user> what is 15% of 2400 <assistant> <calc> 2400 * 15 / 100 <eos>
    <user> hello <assistant> Hello! I answer questions about your ERP data ... <eos>

Pretraining text uses the same tokens: stories are `<doc> text`, SODA dialogues alternate <user>/<assistant>.
"""
from dataclasses import dataclass
from pathlib import Path

from tokenizers import Tokenizer, decoders, models, pre_tokenizers, trainers

PAD, DOC, USER, ASSISTANT, EOS, SQL, INTRO, CALC = (
    "<pad>", "<doc>", "<user>", "<assistant>", "<eos>", "<sql>", "<intro>", "<calc>")
SPECIALS = [PAD, DOC, USER, ASSISTANT, EOS, SQL, INTRO, CALC]


def train_tokenizer(texts, vocab_size: int = 8192) -> Tokenizer:
    tok = Tokenizer(models.BPE())
    tok.pre_tokenizer = pre_tokenizers.Sequence([
        pre_tokenizers.Digits(individual_digits=True),
        pre_tokenizers.ByteLevel(add_prefix_space=False),
    ])
    tok.decoder = decoders.ByteLevel()
    trainer = trainers.BpeTrainer(vocab_size=vocab_size, special_tokens=SPECIALS, show_progress=False,
                                  initial_alphabet=pre_tokenizers.ByteLevel.alphabet())
    tok.train_from_iterator(texts, trainer)
    return tok


def clean(text: str) -> str:
    return " ".join(str(text).split())


@dataclass
class Parsed:
    kind: str          # "sql" | "calc" | "text" | "invalid"
    sql: str = ""
    intro: str = ""
    expr: str = ""
    text: str = ""


class Codec:
    def __init__(self, tok: Tokenizer):
        self.tok = tok
        self.id = {s: tok.token_to_id(s) for s in SPECIALS}
        if None in self.id.values():
            raise ValueError("tokenizer is missing the special tokens")
        self._specials = set(self.id.values())

    @classmethod
    def load(cls, path: Path) -> "Codec":
        return cls(Tokenizer.from_file(str(path)))

    @property
    def vocab_size(self) -> int:
        return self.tok.get_vocab_size()

    def encode(self, text: str) -> list[int]:
        return self.tok.encode(text, add_special_tokens=False).ids

    def encode_batch(self, texts: list[str]) -> list[list[int]]:
        return [e.ids for e in self.tok.encode_batch(texts, add_special_tokens=False)]

    def decode(self, ids: list[int]) -> str:
        return self.tok.decode(ids, skip_special_tokens=False)

    # ---- conversations ----
    def turn(self, user: str, assistant: str | None = None) -> list[int]:
        ids = [self.id[USER], *self.encode(clean(user)), self.id[ASSISTANT]]
        if assistant is not None:
            ids += [*self.encode(clean(assistant)), self.id[EOS]]
        return ids

    def prompt(self, question: str, history: list[tuple[str, str]] | None = None, max_len: int | None = None
               ) -> list[int]:
        """Earlier (user, assistant) turns, then the question, ending with <assistant>. The oldest turns are dropped
        first when it doesn't fit in `max_len` tokens."""
        last = self.turn(question)
        if max_len:
            last = last[-max_len:]
        past: list[int] = []
        for user, assistant in reversed(history or []):
            t = self.turn(user, assistant)
            if max_len and len(t) + len(past) + len(last) > max_len:
                break
            past = t + past
        return past + last

    def target(self, ex: dict) -> list[int]:
        if ex.get("sql"):
            return [self.id[SQL], *self.encode(ex["sql"]), self.id[INTRO], *self.encode(ex["intro"]), self.id[EOS]]
        if ex.get("calc"):
            return [self.id[CALC], *self.encode(ex["calc"]), self.id[EOS]]
        return [*self.encode(clean(ex["reply"])), self.id[EOS]]

    def example(self, ex: dict, max_prompt: int = 320) -> tuple[list[int], int]:
        """(token ids, index of the first token the model must learn to write)."""
        p = self.prompt(ex["question"], [tuple(h) for h in ex.get("history") or []], max_prompt)
        return p + self.target(ex), len(p)

    def parse(self, out: list[int]) -> Parsed:
        """The model's output (after <assistant>) -> SQL + intro, a calculator expression, or a text reply."""
        if not out or self.id[EOS] not in out:
            return Parsed("invalid")
        out = out[:out.index(self.id[EOS])]
        if not out:
            return Parsed("invalid")
        head, body = out[0], out[1:]
        if head == self.id[SQL] and body.count(self.id[INTRO]) == 1:
            i = body.index(self.id[INTRO])
            sql, intro = body[:i], body[i + 1:]
            if sql and not (set(sql) | set(intro)) & self._specials:
                return Parsed("sql", sql=self.decode(sql).strip(), intro=self.decode(intro).strip())
            return Parsed("invalid")
        if head == self.id[CALC]:
            if body and not set(body) & self._specials:
                return Parsed("calc", expr=self.decode(body).strip())
            return Parsed("invalid")
        if not set(out) & self._specials:
            return Parsed("text", text=self.decode(out).strip())
        return Parsed("invalid")
