"""Helpers for the Forge trainer."""

import argparse
import errno
import json
import math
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
        event = "error"
        fields = {"kind": "other", "text": "The loss is not a number."}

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
    if error_kind(error) == "other":
        return f"{type(error).__name__}: {error}"
    return str(error)
