"""Helpers for the Forge trainer."""

import argparse
import errno
import json
import math
from pathlib import Path
from statistics import mean


def read_arguments(argv):
    def name(value):
        if not value.strip():
            raise argparse.ArgumentTypeError("Give a path or column name.")
        return value

    def whole(value):
        if not value.isascii() or not value.isdigit() or int(value) < 1:
            raise argparse.ArgumentTypeError("Give a whole number of 1 or more.")
        return int(value)

    parser = argparse.ArgumentParser(prog="forge_train.py", allow_abbrev=False, add_help=False)
    for option in ("--model", "--data", "--out"):
        parser.add_argument(option, required=True, type=name)
    parser.add_argument("--kind", required=True, choices=("chat", "pairs", "text"))
    for option in ("--column", "--ask", "--answer"):
        parser.add_argument(option, type=name)
    for option in ("--rows", "--passes", "--tokens", "--accumulate", "--rank", "--steps"):
        parser.add_argument(option, required=True, type=whole)
    parser.add_argument("--rate", required=True, type=float)
    parser.add_argument("--cpu", action="store_true")
    args = parser.parse_args(argv)

    if args.kind == "pairs":
        if args.column is not None or args.ask is None or args.answer is None:
            parser.error("For pairs give --ask and --answer only as columns.")
    elif args.column is None or args.ask is not None or args.answer is not None:
        parser.error("For chat or text give only --column as a column.")
    if not math.isfinite(args.rate) or args.rate <= 0:
        parser.error("--rate must be a finite number over 0.")
    return args


def event_line(event, **fields):
    if event in ("step", "done") and not math.isfinite(fields["loss"]):
        raise LossError()

    line = {"forge": 1, "event": event}
    if event == "phase":
        line["phase"] = fields["phase"]
    elif event == "step":
        line["step"] = fields["step"]
        line["of"] = fields["of"]
        line["loss"] = round(fields["loss"], 4)
        if "gpuMiB" in fields:
            line["gpuMiB"] = fields["gpuMiB"]
        if "seconds" in fields:
            line["seconds"] = round(fields["seconds"], 1)
    elif event == "done":
        line["adapter"] = fields["adapter"]
        line["loss"] = round(fields["loss"], 4)
    elif event == "error":
        line["kind"] = fields["kind"]
        text = fields["text"].replace("\r\n", " ").replace("\r", " ").replace("\n", " ")
        line["text"] = text[:300]
    else:
        raise ValueError(f"Unknown event {event}")
    if any(isinstance(value, (list, tuple, dict)) for value in line.values()):
        raise TypeError("An event cannot hold a list or an object.")
    return json.dumps(line, allow_nan=False)


def say(out, event, **fields):
    out.write(event_line(event, **fields) + "\n")
    out.flush()


def done_loss(losses):
    return round(mean(losses[-10:]), 4)


class LossError(Exception):
    def __init__(self):
        super().__init__("The loss is not a number.")


class NoChatTemplateError(Exception):
    def __init__(self):
        super().__init__("The model has no chat template.")


class NoGpuError(Exception):
    """There is no CUDA GPU for this run."""


class NoRowsError(Exception):
    """No row could be used."""


def error_kind(error):
    if isinstance(error, NoGpuError):
        return "no-gpu"
    if isinstance(error, FileNotFoundError):
        return "missing-file"
    if isinstance(error, NoRowsError):
        return "no-rows"
    if type(error).__name__ == "OutOfMemoryError":
        return "gpu-memory"
    if isinstance(error, RuntimeError) and "out of memory" in str(error).lower():
        return "gpu-memory"
    if isinstance(error, OSError) and error.errno == errno.ENOSPC:
        return "disk"
    return "other"


def error_text(error):
    if isinstance(error, (LossError, NoChatTemplateError)):
        return str(error)
    if error_kind(error) == "other":
        return f"{type(error).__name__}: {error}"
    return str(error)


def read_rows(path, count, read_parquet):
    path = Path(path)
    rows = []
    if path.is_dir():
        files = sorted(
            (p for p in path.iterdir() if p.name.endswith(".parquet") and p.is_file()),
            key=lambda p: p.name,
        )
        if not files:
            raise FileNotFoundError(f"No .parquet files in {path}")
    elif not path.is_file():
        raise FileNotFoundError(f"Data file or folder not found: {path}")
    elif path.name.endswith(".jsonl"):
        with path.open(encoding="utf-8-sig") as stream:
            for number, line in enumerate(stream, start=1):
                if not line.strip():
                    continue
                try:
                    row = json.loads(line)
                except json.JSONDecodeError:
                    raise ValueError(f"Invalid JSON on line {number}.") from None
                if not isinstance(row, dict):
                    raise ValueError(f"Expected a JSON object on line {number}.")
                rows.append(row)
                if len(rows) == count:
                    break
        return rows
    elif path.name.endswith(".parquet"):
        files = [path]
    else:
        raise ValueError("Use a .jsonl file, a .parquet file or a folder of .parquet files.")

    for file in files:
        remaining = count - len(rows)
        rows.extend(read_parquet(file, remaining)[:remaining])
        if len(rows) == count:
            break
    return rows


ROLES = {
    "system": "system",
    "user": "user",
    "human": "user",
    "assistant": "assistant",
    "gpt": "assistant",
}


def make_messages(row, kind, column, ask, answer):
    def has_text(value):
        return isinstance(value, str) and bool(value.strip())

    if kind == "text":
        text = row.get(column)
        return text if has_text(text) else None

    if kind == "pairs":
        question = row.get(ask)
        reply = row.get(answer)
        if not has_text(question) or not has_text(reply):
            return None
        return [
            {"role": "user", "content": question},
            {"role": "assistant", "content": reply},
        ]

    chat = row.get(column)
    if kind != "chat" or not isinstance(chat, list):
        return None
    messages = []
    seen = set()
    for item in chat:
        if not isinstance(item, dict):
            return None
        if "role" in item and "content" in item:
            role, content = item["role"], item["content"]
        elif "from" in item and "value" in item:
            role, content = item["from"], item["value"]
        else:
            return None
        if not isinstance(role, str) or role not in ROLES or not has_text(content):
            return None
        role = ROLES[role]
        seen.add(role)
        messages.append({"role": role, "content": content})
    if "user" not in seen or "assistant" not in seen:
        return None
    return messages


def make_examples(rows, tokenizer, tokens, kind, column, ask, answer):
    if kind in ("chat", "pairs") and not getattr(tokenizer, "chat_template", None):
        raise NoChatTemplateError()

    examples = []
    skipped = 0
    for row in rows:
        value = make_messages(row, kind, column, ask, answer)
        if value is None:
            skipped += 1
            continue
        if kind == "text":
            text = value
        else:
            try:
                text = tokenizer.apply_chat_template(
                    value, tokenize=False, add_generation_prompt=False
                )
            except Exception:
                skipped += 1
                continue
        ids = tokenizer.encode(text, add_special_tokens=(kind == "text"))
        examples.append(ids[:tokens])
    return examples, skipped
