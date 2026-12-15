"""Helpers for the Forge trainer."""

import argparse
import errno
import json
import math
import os
import re
import stat
import sys
import threading
import time
from datetime import datetime, timezone
from functools import cache
from numbers import Number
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
    if args.steps > 2_147_483_647:
        parser.error("--steps must be at most 2147483647.")
    if not math.isfinite(args.rate) or args.rate <= 0:
        parser.error("--rate must be a finite number over 0.")
    return args


def _rounded_loss(value):
    loss = float(value)
    if not math.isfinite(loss):
        raise LossError()
    return round(loss, 4)


def _whole_mib(value):
    if not isinstance(value, Number) or isinstance(value, bool):
        return None
    try:
        if value < 0 or (not isinstance(value, int) and not math.isfinite(value)):
            return None
        whole = int(value)
        # Forge reads gpuMiB as a signed 64-bit integer.
        return whole if whole <= 2**63 - 1 else None
    except Exception:
        # The reading can fail when it is converted to a number.
        return None


def event_line(event, **fields):
    line = {"forge": 1, "event": event}
    if event == "phase":
        line["phase"] = fields["phase"]
    elif event == "step":
        line["step"] = fields["step"]
        line["of"] = fields["of"]
        line["loss"] = _rounded_loss(fields["loss"])
        memory = _whole_mib(fields.get("gpuMiB"))
        if memory is not None:
            line["gpuMiB"] = memory
        if "seconds" in fields:
            line["seconds"] = round(float(fields["seconds"]), 1)
    elif event == "done":
        line["adapter"] = fields["adapter"]
        line["loss"] = _rounded_loss(fields["loss"])
    elif event == "error":
        line["kind"] = fields["kind"]
        line["text"] = fields["text"]
    else:
        raise ValueError(f"Unknown event {event}")

    for key, value in line.items():
        if isinstance(value, (list, tuple, dict)):
            raise TypeError("An event cannot hold a list or an object.")
        if isinstance(value, str) and not value.isascii():
            # Keep pairs as one character and replace each lone surrogate.
            line[key] = value.encode("utf-16-le", "surrogatepass").decode("utf-16-le", "replace")
    if event == "error":
        text = line["text"].replace("\r\n", " ").replace("\r", " ").replace("\n", " ")
        line["text"] = text[:300]
    return json.dumps(line, allow_nan=False)


def say(out, event, **fields):
    out.write(event_line(event, **fields) + "\n")
    out.flush()


def done_loss(losses):
    return _rounded_loss(mean(losses[-10:]))


class LossError(Exception):
    def __init__(self):
        super().__init__("The loss is not a number.")


class NoChatTemplateError(Exception):
    def __init__(self):
        super().__init__("The model has no chat template.")


class NoGpuError(Exception):
    """There is no CUDA GPU for this run."""


class NoRowsError(Exception):
    """The usable rows cannot make a full step."""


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


def read_parquet_rows(file, limit, open_parquet):
    """Read at most limit rows from one file before filtering examples."""
    if limit <= 0:
        return []

    rows = []
    reader = open_parquet(file)
    try:
        for batch in reader.iter_batches(batch_size=min(limit, 1024)):
            remaining = limit - len(rows)
            if batch.num_rows > remaining:
                batch = batch.slice(0, remaining)
            rows.extend(batch.to_pylist())
            if len(rows) == limit:
                break
    finally:
        reader.close()
    return rows


def _json_lines(stream):
    """Yield each physical line before decoding any of the following bytes."""
    line = bytearray()
    after_cr = False
    while block := stream.read(64 * 1024):
        start = 0
        for end in re.finditer(rb"[\r\n]", block):
            # A CR ends the line now. Its LF may be in the next block.
            if not (after_cr and end.start() == start and end[0] == b"\n"):
                line.extend(block[start:end.start()])
                yield line
                line = bytearray()
            after_cr = end[0] == b"\r"
            start = end.end()
        if start < len(block):
            line.extend(block[start:])
            after_cr = False
    if line:
        yield line


def _check_json_depth(line, number):
    # Check before the decoder can reach its own recursion limit.
    depth = 0
    quoted = escaped = False
    for char in line:
        if escaped:
            escaped = False
        elif quoted and char == "\\":
            escaped = True
        elif char == '"':
            quoted = not quoted
        elif not quoted:
            if char in "[{":
                depth += 1
                if depth > 64:
                    raise ValueError(f"Line {number} has more than 64 levels of objects and lists.")
            elif char in "]}":
                depth -= 1


def _check_json_strings(value, number):
    # The object hook has already checked each nested dictionary.
    if isinstance(value, str):
        if re.search(r"[\ud800-\udfff]", value):
            raise ValueError(
                f"Line {number} has an incomplete Unicode escape pair. Replace it with the full character."
            )
    elif isinstance(value, list):
        for item in value:
            _check_json_strings(item, number)


def _json_object(line, number):
    def integer(token):
        digits = token.removeprefix("-")
        if len(digits) > 4300:
            raise ValueError(f"Line {number} has a whole number with more than 4,300 digits.")
        # Keep each conversion below even the smallest Python digit limit.
        if len(digits) <= 512:
            return int(token)
        value = 0
        for start in range(0, len(digits), 512):
            group = digits[start:start + 512]
            value = value * 10 ** len(group) + int(group)
        return -value if token.startswith("-") else value

    def reject_constant(token):
        raise ValueError(f"Invalid JSON on line {number}.")

    def checked_object(pairs):
        # Check all occurrences before the last value wins.
        for key, value in pairs:
            _check_json_strings(key, number)
            _check_json_strings(value, number)
        return dict(pairs)

    _check_json_depth(line, number)
    try:
        row = json.loads(
            line, parse_int=integer, parse_constant=reject_constant, object_pairs_hook=checked_object
        )
    except json.JSONDecodeError:
        raise ValueError(f"Invalid JSON on line {number}.") from None
    if not isinstance(row, dict):
        _check_json_strings(row, number)
        raise ValueError(f"Expected a JSON object on line {number}.")
    return row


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
        limit = min(count, 20000)
        with path.open("rb") as stream:
            for number, raw in enumerate(_json_lines(stream), start=1):
                try:
                    line = raw.decode("utf-8-sig" if number == 1 else "utf-8")
                except UnicodeDecodeError:
                    raise ValueError(f"Invalid UTF-8 on line {number}.") from None
                if not line.strip():
                    continue
                rows.append(_json_object(line, number))
                if len(rows) == limit:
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
        for role_key, text_key in (("role", "content"), ("from", "value")):
            role, content = item.get(role_key), item.get(text_key)
            if isinstance(role, str) and role in ROLES and has_text(content):
                break
        else:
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


@cache
def _performance_layout():
    # Build the native layout only when Windows counters are requested.
    import ctypes

    class _PerformanceInformation(ctypes.Structure):
        # Windows uses DWORD for the counts at each end and SIZE_T for pages.
        _fields_ = [
            ("cb", ctypes.c_uint32),
            ("CommitTotal", ctypes.c_size_t),
            ("CommitLimit", ctypes.c_size_t),
            ("CommitPeak", ctypes.c_size_t),
            ("PhysicalTotal", ctypes.c_size_t),
            ("PhysicalAvailable", ctypes.c_size_t),
            ("SystemCache", ctypes.c_size_t),
            ("KernelTotal", ctypes.c_size_t),
            ("KernelPaged", ctypes.c_size_t),
            ("KernelNonpaged", ctypes.c_size_t),
            ("PageSize", ctypes.c_size_t),
            ("HandleCount", ctypes.c_uint32),
            ("ProcessCount", ctypes.c_uint32),
            ("ThreadCount", ctypes.c_uint32),
        ]

    return _PerformanceInformation


def _byte_count(value):
    if type(value) is int and 0 <= value < 2**64:
        return value
    return None


def _system_memory():
    """Return current commit, limit, headroom and free physical RAM in bytes."""
    missing = (None, None, None, None)
    if sys.platform != "win32":
        return missing
    try:
        import ctypes

        layout = _performance_layout()
        read = ctypes.windll.kernel32.K32GetPerformanceInfo
        read.argtypes = [ctypes.POINTER(layout), ctypes.c_uint32]
        read.restype = ctypes.c_int32
        size = ctypes.sizeof(layout)
        info = layout(cb=size)
        if not read(ctypes.byref(info), size) or info.cb != size or not info.PageSize:
            return missing
        used = _byte_count(info.CommitTotal * info.PageSize)
        limit = _byte_count(info.CommitLimit * info.PageSize) or None
        remaining = None
        if used is not None and limit is not None and used <= limit:
            remaining = limit - used
        available = None
        if info.PhysicalTotal > 0 and info.PhysicalAvailable <= info.PhysicalTotal:
            available = _byte_count(info.PhysicalAvailable * info.PageSize)
        return used, limit, remaining, available
    except Exception:
        return missing


def _gpu_memory(cpu, torch):
    """Read device 0 and the current reservation without starting CUDA."""
    if cpu or torch is None:
        return None, None, None
    try:
        cuda = torch.cuda
        if cuda.is_initialized() is not True:
            return None, None, None
    except Exception:
        return None, None, None
    try:
        free, total = cuda.mem_get_info(0)
        free = _byte_count(free)
        total = _byte_count(total) or None
        if free is not None and total is not None and free > total:
            free = None
    except Exception:
        free = total = None
    try:
        reserved = _byte_count(cuda.memory_reserved(0))
    except Exception:
        reserved = None
    return free, total, reserved


def _memory_target(output):
    # Keep the log beside the disposable run or beside a direct adapter.
    # Preserve the spelling of links when choosing the folder.
    adapter = Path(os.path.abspath(output))
    run = adapter.parent
    if adapter.name == "adapter" and run.parent.name == "runs" and run.parent.parent.name == "_train":
        return run
    return adapter


def _open_memory_file(output, *, make_parents=True, reserved=()):
    target = _memory_target(output)
    folder = target.parent
    if make_parents and not folder.is_dir():
        folder.mkdir(parents=True, exist_ok=True)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    for _ in range(4):
        path = folder / f"memory-{stamp}-{os.urandom(8).hex()}.jsonl"
        name = path.name.casefold()
        if name == target.name.casefold() or name in reserved:
            continue
        try:
            return path.open("x", encoding="utf-8", newline="\n")
        except FileExistsError:
            continue
    return None


def _open_run_log(output, inputs):
    # Compare names only. The trainer checks the inputs later in their usual order.
    folder = Path(str(_memory_target(output).parent).casefold())
    make_parents = True
    reserved = set()
    for value in inputs:
        source = Path(os.path.abspath(value).casefold())
        if folder.is_relative_to(source):
            # Use an existing folder only. Creating it could create the input.
            make_parents = False
        elif source.is_relative_to(folder):
            name = source.relative_to(folder).parts[0]
            if name.startswith("memory-") and name.endswith(".jsonl"):
                reserved.add(name)
    if make_parents and not reserved:
        return _open_memory_file(output)
    return _open_memory_file(output, make_parents=make_parents, reserved=reserved)


def _memory_time():
    try:
        return time.monotonic_ns()
    except Exception:
        return None


class _MemoryLog:
    """Stream one private JSON line per sample. Missing counts stay null."""

    def __init__(self, output, cpu, inputs=()):
        self.cpu = cpu
        self._start = _memory_time()
        try:
            self._file = _open_run_log(output, inputs)
        except Exception:
            self._file = None

    def sample(self, phase, step=None, torch=None):
        if self._file is not None:
            self._write(self._line(phase, step, torch))

    def _line(self, phase, step, torch):
        try:
            utc = datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")
        except Exception:
            utc = None
        try:
            now = _memory_time()
            elapsed = None
            if self._start is not None and now is not None:
                elapsed = (now - self._start) // 1000000
            used, limit, remaining, available = _system_memory()
            free, total, reserved = _gpu_memory(self.cpu, torch)
            row = {
                "version": 1, "utc": utc, "elapsedMs": elapsed, "mode": "cpu" if self.cpu else "gpu",
                "phase": phase, "step": step,
                "commitBytes": used, "commitLimitBytes": limit, "commitRemainingBytes": remaining,
                "physicalAvailableBytes": available, "gpuFreeBytes": free, "gpuTotalBytes": total,
                "torchReservedBytes": reserved,
            }
            return json.dumps(row, allow_nan=False) + "\n"
        except Exception:
            return None

    def _write(self, line):
        if line is None or self._file is None:
            return
        try:
            self._file.write(line)
            self._file.flush()
        except Exception:
            self.close()

    def close(self):
        stream, self._file = self._file, None
        if stream is not None:
            try:
                stream.close()
            except Exception:
                pass


class _RunMemory(_MemoryLog):
    """Record memory at phase changes and after every completed step.

    Also sample about once a second while loading the model and during the
    first three steps, or fewer if the run ends sooner.
    """

    def __init__(self, args):
        super().__init__(args.out, args.cpu, (args.model, args.data))
        self._torch = None
        self._thread = None
        self._lock = None
        self._finished = False
        self._active = None
        self._step = None

    def watch(self, parts):
        if self._file is None:
            return
        if not self.cpu:
            try:
                self._torch = getattr(parts, "torch", None)
            except Exception:
                pass
        try:
            self._lock = threading.Lock()
            self._stop = threading.Event()
            thread = threading.Thread(target=self._poll, daemon=True)
            thread.start()
            self._thread = thread
        except Exception:
            # Boundary samples still work without a timer.
            pass

    def _poll(self):
        try:
            while not self._stop.wait(1.0):
                with self._lock:
                    active = self._active
                    if self._file is None or self._finished:
                        return
                if active is None:
                    continue
                # A slow counter must not hold up the next phase. Drop a late tick.
                line = self._line(*active, self._torch)
                with self._lock:
                    if active is self._active and not self._finished and not self._stop.is_set():
                        self._write(line)
        except Exception:
            # A diagnostic failure must stay off the event streams.
            return
        finally:
            if self._finished:
                # The trainer left a stalled write to finish on this thread.
                with self._lock:
                    self.close()

    def mark(self, phase, step=None):
        if self._finished or self._file is None:
            return
        if self._lock is not None and not self._lock.acquire(timeout=0.25):
            self.finish()
            return
        try:
            self._active = None
            if phase == "error":
                step = self._step
            self._step = step if phase == "step-start" else None
            if phase == "step-start" and step > 3:
                return
            self.sample(phase, step, self._torch)
            if phase == "load-start":
                self._active = ("loading", None)
            elif phase == "step-start":
                self._active = ("training", step)
        finally:
            if self._lock is not None:
                self._lock.release()
        if (phase == "step" and step == 3) or phase == "save":
            self.stop_sampling()

    def stop_sampling(self):
        if self._thread is not None:
            try:
                self._stop.set()
                self._thread.join(timeout=1.0)
            except Exception:
                pass
            self._thread = None

    def finish(self):
        if self._finished:
            return
        self.stop_sampling()
        self._finished = True
        if self._lock is None:
            self.close()
        elif self._lock.acquire(blocking=False):
            try:
                self.close()
            finally:
                self._lock.release()


class TorchParts:
    # Causal loss needs a token and its successor.
    minimum_tokens = 2

    def __init__(self, torch, open_parquet, *, transformers=None, peft=None):
        self.torch = torch
        self.open_parquet = open_parquet
        self.transformers = transformers
        self.peft = peft

    def has_gpu(self):
        return self.torch.cuda.is_available()

    def read_parquet(self, file, limit):
        return read_parquet_rows(file, limit, self.open_parquet)

    def load(self, folder, rank, rate, cpu):
        local = dict(local_files_only=True, trust_remote_code=False, token=False)
        tokenizer = self.transformers.AutoTokenizer.from_pretrained(folder, **local)
        dtype = self.torch.float32
        gpu_options = {}
        if not cpu:
            if self.torch.cuda.is_bf16_supported(including_emulation=False):
                dtype = self.torch.bfloat16
            gpu_options["device_map"] = {"": 0}
            gpu_options["quantization_config"] = self.transformers.BitsAndBytesConfig(
                load_in_4bit=True, bnb_4bit_quant_type="nf4", bnb_4bit_compute_dtype=dtype
            )
        model = self.transformers.AutoModelForCausalLM.from_pretrained(
            folder, dtype=dtype, use_safetensors=True, **local, **gpu_options
        )

        device = model.get_input_embeddings().weight.device
        four_bit = getattr(model, "is_loaded_in_4bit", False)
        if cpu:
            if device.type != "cpu" or four_bit:
                raise RuntimeError("The CPU run needs a CPU model without 4-bit weights.")
        elif four_bit is not True:
            raise RuntimeError("The model did not load in 4 bits.")
        elif device.type != "cuda" or device.index != 0:
            raise RuntimeError("The model must be on CUDA device 0.")

        model.config.use_cache = False
        if not cpu:
            model = self.peft.prepare_model_for_kbit_training(model)
        config = self.peft.LoraConfig(
            r=rank, lora_alpha=2 * rank, target_modules="all-linear", task_type="CAUSAL_LM",
            bias="none", lora_dropout=0.0,
        )
        wrapped = self.peft.get_peft_model(model, config)
        wrapped.train()
        trainable = [param for param in wrapped.parameters() if param.requires_grad]
        if not trainable:
            raise RuntimeError("The adapter has no trainable parameters.")
        optimizer = self.torch.optim.AdamW(trainable, lr=rate)
        return tokenizer, wrapped, optimizer

    def train_example(self, model, ids, accumulate):
        device = model.get_input_embeddings().weight.device
        tokens = self.torch.tensor([ids], dtype=self.torch.long, device=device)
        loss = model(input_ids=tokens, labels=tokens).loss
        value = loss.detach().item()
        if math.isfinite(value):
            (loss / accumulate).backward()
        return value

    def step(self, optimizer):
        optimizer.step()
        optimizer.zero_grad(set_to_none=True)

    def gpu_mib(self):
        peak = self.torch.cuda.max_memory_reserved(0)
        # Division would turn a bad boolean reading into zero.
        if isinstance(peak, bool):
            return None
        return peak // (1024 * 1024)

    def save(self, model, folder):
        files = (folder / "adapter_config.json", folder / "adapter_model.safetensors")
        for path in files:
            try:
                path.lstat()
            except FileNotFoundError:
                continue
            raise FileExistsError(f"Adapter output already exists: {path.name}")

        model.save_pretrained(
            folder, safe_serialization=True, save_embedding_layers=False,
            selected_adapters=["default"],
        )
        for path in files:
            info = path.lstat()
            if not stat.S_ISREG(info.st_mode) or info.st_size == 0:
                raise ValueError(f"Expected a non-empty adapter file: {path.name}")


def run(args, parts, out, clock):
    log = _RunMemory(args)
    try:
        log.mark("baseline")
        _train(args, parts, out, clock, log)
    except Exception:
        log.mark("error")
        raise
    else:
        log.mark("done")
    finally:
        log.finish()


def _train(args, parts, out, clock, log):
    os.environ["HF_HUB_OFFLINE"] = "1"
    if parts is None:
        # Set both Hub options before any training package can read them.
        os.environ["HF_HUB_DISABLE_IMPLICIT_TOKEN"] = "1"
        import torch
        from pyarrow.parquet import ParquetFile
        import transformers
        import peft

        parts = TorchParts(torch, ParquetFile, transformers=transformers, peft=peft)

    if not args.cpu and not parts.has_gpu():
        raise NoGpuError("No CUDA GPU was found.")

    folder = Path(args.model)
    if not folder.is_dir():
        raise FileNotFoundError(f"Model folder not found: {folder}")
    if not (folder / "config.json").is_file():
        raise FileNotFoundError(f"Missing config.json in {folder}")
    if not any(p.name.endswith(".safetensors") and p.is_file() for p in folder.iterdir()):
        raise FileNotFoundError(f"No .safetensors file in {folder}")

    say(out, "phase", phase="load")
    log.watch(parts)
    log.mark("load-start")
    tokenizer, model, optimizer = parts.load(folder, args.rank, args.rate, args.cpu)
    log.mark("load-end")
    rows = read_rows(args.data, args.rows, parts.read_parquet)
    examples, _ = make_examples(
        rows, tokenizer, args.tokens, args.kind, args.column, args.ask, args.answer
    )
    minimum = getattr(parts, "minimum_tokens", 0)
    examples = [ids for ids in examples if len(ids) >= minimum]
    available = len(examples) * args.passes
    if available < args.accumulate:
        raise NoRowsError("There are too few usable rows for one step.")

    losses = []
    say(out, "phase", phase="train")
    start = clock()
    log.mark("train")
    for step in range(1, args.steps + 1):
        end = step * args.accumulate
        if end > available:
            break

        log.mark("step-start", step)
        # A group can end in the next pass. Keep only one copy of the examples.
        group = []
        for index in range(end - args.accumulate, end):
            ids = examples[index % len(examples)]
            loss = parts.train_example(model, ids, args.accumulate)
            if not math.isfinite(loss):
                raise LossError()
            group.append(loss)
        parts.step(optimizer)
        now = clock()
        log.mark("step", step)
        losses.append(_rounded_loss(mean(group)))
        try:
            memory = 0 if args.cpu else parts.gpu_mib()
        except Exception:
            # A failed memory check leaves this step without a reading.
            memory = None
        say(out, "step", step=step, of=args.steps, loss=losses[-1],
            gpuMiB=memory, seconds=now - start)
        start = now

    say(out, "phase", phase="save")
    log.mark("save")
    adapter = Path(os.path.abspath(args.out))
    adapter.mkdir(parents=True, exist_ok=True)
    parts.save(model, adapter)
    say(out, "done", adapter=str(adapter), loss=done_loss(losses))


def main(argv, parts, out, clock):
    try:
        args = read_arguments(argv)
    except SystemExit as error:
        return error.code

    try:
        run(args, parts, out, clock)
    except Exception as error:
        say(out, "error", kind=error_kind(error), text=error_text(error))
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:], None, sys.stdout, time.monotonic))
