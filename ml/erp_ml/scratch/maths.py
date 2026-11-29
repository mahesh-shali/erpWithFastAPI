"""Basic maths with a calculator: the model turns the question into an expression, Python computes it exactly.

    "what is 15% of 2400"   -> model writes  2400 * 15 / 100   -> 360
    "add 18% GST to 1,250"  -> model writes  1250 * (100 + 18) / 100   -> 1,475

`evaluate` is a safe evaluator (Python's AST, numbers and + - * / % ** only, size limits): no eval(), no names,
no function calls. `examples` makes the training questions from templates with random numbers.
"""
import ast
import operator
import random
import re
from decimal import Decimal

OPS = {ast.Add: operator.add, ast.Sub: operator.sub, ast.Mult: operator.mul, ast.Div: operator.truediv,
       ast.Mod: operator.mod, ast.Pow: operator.pow}
MAX_ABS = 1e15


class CalcError(ValueError):
    pass


def evaluate(expr: str) -> float:
    if len(expr) > 200:
        raise CalcError("expression too long")
    try:
        tree = ast.parse(expr.replace(",", ""), mode="eval")
    except SyntaxError as e:
        raise CalcError("not an expression") from e

    def ev(node) -> float:
        if isinstance(node, ast.Expression):
            return ev(node.body)
        if isinstance(node, ast.Constant) and type(node.value) in (int, float):
            return node.value
        if isinstance(node, ast.UnaryOp) and isinstance(node.op, (ast.USub, ast.UAdd)):
            v = ev(node.operand)
            return -v if isinstance(node.op, ast.USub) else v
        if isinstance(node, ast.BinOp) and type(node.op) in OPS:
            a, b = ev(node.left), ev(node.right)
            if isinstance(node.op, ast.Pow) and (abs(b) > 10 or abs(a) > 1e6):
                raise CalcError("power too large")
            try:
                v = OPS[type(node.op)](a, b)
            except ZeroDivisionError as e:
                raise CalcError("division by zero") from e
            if isinstance(v, complex) or abs(v) > MAX_ABS:
                raise CalcError("result too large")
            return v
        raise CalcError("only numbers and + - * / % ** ( ) are allowed")

    return ev(tree)


def group(n: str) -> str:
    """Indian digit grouping for the whole part: 12,34,567."""
    if len(n) <= 3:
        return n
    head, tail = n[:-3], n[-3:]
    return ",".join([head[max(0, i - 2):i] for i in range(len(head), 0, -2)][::-1]) + "," + tail


def format_number(v: float) -> str:
    d = Decimal(repr(round(v, 4))).normalize()
    sign = "-" if d < 0 else ""
    whole, _, frac = f"{abs(d):f}".partition(".")
    return sign + group(whole) + (f".{frac}" if frac else "")


def answer(expr: str) -> str:
    pretty = re.sub(r"\s*\*\s*", " × ", expr.replace("**", "^"))
    return f"{pretty} = **{format_number(evaluate(expr))}**"


def numbers(text: str) -> list[str]:
    """Numbers as typed, commas removed: '1,250.50' -> '1250.50'."""
    return [n.replace(",", "") for n in re.findall(r"\d[\d,]*(?:\.\d+)?", text)]


def grounded(expr: str, question: str) -> bool:
    """Every number in the expression was typed by the user (or is a constant like 100 for percentages)."""
    asked = {n.lstrip("0") or "0" for n in numbers(question)}
    return all((n.lstrip("0") or "0") in asked | {"100", "2", "3", "4", "5", "1"} for n in numbers(expr))


# (wording, expression); placeholders: a b c (numbers), p (percent), k (small power)
TEMPLATES: list[tuple[str, str]] = [
    ("What is {a} plus {b}?", "{a} + {b}"), ("{a} + {b}", "{a} + {b}"), ("add {a} and {b}", "{a} + {b}"),
    ("sum of {a} and {b}", "{a} + {b}"), ("calculate {a} + {b}", "{a} + {b}"), ("{a} plus {b}", "{a} + {b}"),
    ("what's {a} and {b} together?", "{a} + {b}"), ("total of {a}, {b} and {c}", "{a} + {b} + {c}"),
    ("What is {a} minus {b}?", "{a} - {b}"), ("{a} - {b}", "{a} - {b}"), ("subtract {b} from {a}", "{a} - {b}"),
    ("take {b} away from {a}", "{a} - {b}"), ("difference between {a} and {b}", "{a} - {b}"),
    ("{a} minus {b}", "{a} - {b}"),
    ("What is {a} times {b}?", "{a} * {b}"), ("{a} * {b}", "{a} * {b}"), ("{a} x {b}", "{a} * {b}"),
    ("multiply {a} by {b}", "{a} * {b}"), ("product of {a} and {b}", "{a} * {b}"),
    ("what is {a} multiplied by {b}?", "{a} * {b}"), ("{a} times {b}", "{a} * {b}"),
    ("What is {a} divided by {b}?", "{a} / {b}"), ("{a} / {b}", "{a} / {b}"), ("divide {a} by {b}", "{a} / {b}"),
    ("split {a} into {b} equal parts", "{a} / {b}"), ("{a} divided by {b}", "{a} / {b}"),
    ("What is {p}% of {a}?", "{a} * {p} / 100"), ("{p} percent of {a}", "{a} * {p} / 100"),
    ("{p}% of {a}", "{a} * {p} / 100"), ("calculate {p}% of {a}", "{a} * {p} / 100"),
    ("how much is {p} percent of {a}?", "{a} * {p} / 100"),
    ("{p}% GST on {a}", "{a} * {p} / 100"), ("how much GST is {p}% on {a}?", "{a} * {p} / 100"),
    ("add {p}% GST to {a}", "{a} * (100 + {p}) / 100"), ("{a} including {p}% GST", "{a} * (100 + {p}) / 100"),
    ("increase {a} by {p}%", "{a} * (100 + {p}) / 100"), ("{a} plus {p} percent", "{a} * (100 + {p}) / 100"),
    ("reduce {a} by {p}%", "{a} * (100 - {p}) / 100"), ("{a} with a {p}% discount", "{a} * (100 - {p}) / 100"),
    ("price after {p}% off {a}", "{a} * (100 - {p}) / 100"),
    ("what percent is {a} of {b}?", "{a} / {b} * 100"), ("{a} out of {b} as a percentage", "{a} / {b} * 100"),
    ("square of {a}", "{a} ** 2"), ("{a} squared", "{a} ** 2"), ("what is {a} to the power {k}?", "{a} ** {k}"),
    ("{a} cubed", "{a} ** 3"),
    ("average of {a}, {b} and {c}", "({a} + {b} + {c}) / 3"), ("mean of {a} and {b}", "({a} + {b}) / 2"),
    ("what is the average of {a}, {b}, {c}?", "({a} + {b} + {c}) / 3"),
    ("({a} + {b}) * {c}", "({a} + {b}) * {c}"), ("{a} + {b} * {c}", "{a} + {b} * {c}"),
    ("{a} * {b} - {c}", "{a} * {b} - {c}"), ("what is ({a} - {b}) / {c}?", "({a} - {b}) / {c}"),
    ("{c} items at {a} each", "{c} * {a}"), ("cost of {c} units at {a} per unit", "{c} * {a}"),
    ("profit if I buy at {b} and sell at {a}", "{a} - {b}"),
]


def _number(rng: random.Random, small: bool = False) -> tuple[str, str]:
    """(as typed in the question, as written in the expression)."""
    if small:
        n = rng.randint(2, 30)
        return str(n), str(n)
    r = rng.random()
    if r < 0.15:
        v = f"{rng.randint(1, 9999)}.{rng.randint(0, 99):02d}"
        return v, v
    n = rng.choice([rng.randint(1, 99), rng.randint(100, 9999), rng.randint(10000, 9999999)])
    typed = f"{n:,}" if n >= 1000 and rng.random() < 0.3 else str(n)
    return typed, str(n)


def fill(wording: str, expr: str, rng: random.Random) -> dict | None:
    typed, written = {}, {}
    for name in "abc":
        typed[name], written[name] = _number(rng, small=(name == "c" and "items" in wording))
    p = str(rng.choice([5, 10, 12, 15, 18, 20, 25, 28, 30, 50, rng.randint(1, 99)]))
    k = str(rng.randint(2, 5))
    typed |= {"p": p, "k": k}
    written |= {"p": p, "k": k}
    e = expr.format(**written)
    try:
        evaluate(e)
    except CalcError:
        return None
    q = wording.format(**typed)
    if rng.random() < 0.3:
        q = q[0].upper() + q[1:]
    return {"template": "calc", "question": q, "params": {}, "calc": e}


def examples(per_wording: int, val_fraction: float, rng: random.Random, holdout_wordings: bool = False
             ) -> tuple[list[dict], list[dict]]:
    """Validation: new numbers on the trained wordings (default), or whole wordings it never saw
    (`holdout_wordings`; a from-scratch model can't guess that "product of" means *, so the served model
    shouldn't lack them)."""
    items = TEMPLATES[:]
    rng.shuffle(items)

    def make(group, n):
        return [ex for w, e in group for _ in range(n) if (ex := fill(w, e, rng))]
    if holdout_wordings:
        k = round(len(items) * val_fraction)
        return make(items[k:], per_wording), make(items[:k], max(2, per_wording // 6))
    train = make(items, per_wording)
    seen = {ex["question"] for ex in train}
    val = [ex for ex in make(items, 2) if ex["question"] not in seen] if val_fraction else []
    return train, val
