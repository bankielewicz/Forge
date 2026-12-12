#Requires -Version 7.4
param(
    [switch]$Cpu,
    [Parameter(Mandatory)][string]$Source,
    [string]$TrainPython = "$env:LOCALAPPDATA\Forge\train\env\Scripts\python.exe",
    [string]$ConvertPython = "$env:LOCALAPPDATA\Forge\train\convert\Scripts\python.exe"
)
$ErrorActionPreference = 'Stop'

$program = @'
import hashlib
import json
import os
import re
import sys
from contextlib import contextmanager, nullcontext, redirect_stderr, redirect_stdout
from pathlib import Path
from statistics import mean


class SmokeError(ValueError):
    """Only fixed messages from the checks may reach the console."""


def require(ok, reason):
    if not ok:
        raise SmokeError(reason)


def trainer_command(python, trainer, base, data, adapter, cpu):
    return [
        str(python), "-u", str(trainer), "--model", str(base), "--data", str(data),
        "--out", str(adapter), "--kind", "pairs", "--ask", "question", "--answer", "answer",
        "--rows", "3", "--passes", "2", "--tokens", "32", "--accumulate", "2",
        "--rank", "4", "--rate", "0.0002", "--steps", "3",
    ] + (["--cpu"] if cpu else [])


def unique_fields(pairs):
    fields = dict(pairs)
    require(len(fields) == len(pairs), "duplicate JSON key")
    return fields


def trainer_events(stdout):
    for line in stdout.splitlines():
        try:
            event = json.loads(line, object_pairs_hook=unique_fields)
        except ValueError:
            require('"forge"' not in line and '"event"' not in line, "bad event JSON")
            continue
        if isinstance(event, dict) and ("forge" in event or "event" in event):
            require(type(event.get("forge")) is int and event["forge"] == 1, "bad event version")
            yield event


def finite(value):
    return type(value) in (int, float) and -sys.float_info.max <= value <= sys.float_info.max


def check_training(result, adapter, cpu):
    require(result.returncode == 0, "trainer exit")
    events = list(trainer_events(result.stdout))
    require(len(events) == 7, "expected seven events")
    for index, phase in ((0, "load"), (1, "train"), (-2, "save")):
        event = events[index]
        require(list(event) == ["forge", "event", "phase"] and event["event"] == "phase"
                and event["phase"] == phase, "wrong phase")
    losses = []
    for number, event in enumerate(events[2:-2], 1):
        require(list(event) == ["forge", "event", "step", "of", "loss", "gpuMiB", "seconds"]
                and event["event"] == "step", "bad step event")
        require(type(event["step"]) is int and event["step"] == number
                and type(event["of"]) is int and event["of"] == 3, "bad step number")
        memory, seconds, loss = event["gpuMiB"], event["seconds"], event["loss"]
        require(type(memory) is int and (memory == 0 if cpu else 0 < memory < 2**63),
                "bad memory reading")
        require(finite(seconds) and seconds >= 0 and seconds == round(seconds, 1), "bad time")
        require(finite(loss) and loss == round(loss, 4), "bad step loss")
        losses.append(loss)
    done = events[-1]
    require(list(done) == ["forge", "event", "adapter", "loss"] and done["event"] == "done",
            "expected done")
    require(adapter.is_absolute() and done["adapter"] == str(adapter), "wrong adapter path")
    require(finite(done["loss"]) and done["loss"] == round(mean(losses), 4), "bad mean loss")
    return losses


LOCAL = dict(local_files_only=True, trust_remote_code=False, token=False)
CONFIG = dict(
    architectures=["LlamaForCausalLM"], num_hidden_layers=2, hidden_size=32, intermediate_size=64,
    num_attention_heads=4, num_key_value_heads=4, head_dim=8, max_position_embeddings=64,
    vocab_size=16, pad_token_id=0, bos_token_id=1, eos_token_id=2, tie_word_embeddings=False,
    attention_bias=False, mlp_bias=False, use_cache=False,
)
WORDS = "pad bos eos unk user assistant zero one two three four five six seven eight nine"
VOCAB = {word: i for i, word in enumerate(WORDS.split())}
TEMPLATE = ("{{ bos_token }}{% for message in messages %} {{ message['role'] }}"
            " {{ message['content'] }}{% endfor %} {{ eos_token }}")
PAIRS = (("one", "two"), ("three", "four"), ("five", "six"))


def fresh(path):
    require(not path.exists() and not path.is_symlink(), "output already exists")


def product(path):
    require(path.is_file() and not path.is_symlink() and path.stat().st_size > 0,
            "missing or empty product")
    return path


def metadata(path):
    parsed = json.loads(product(path).read_text(encoding="utf-8"), object_pairs_hook=unique_fields)
    require(isinstance(parsed, dict), "bad metadata")
    return parsed


def sites():
    # Only the seven linear projections of this two-layer fixture.
    for layer in range(2):
        for name in ("q", "k", "v", "o"):
            yield f"model.layers.{layer}.self_attn.{name}_proj", 32, 32
        for name in ("gate", "up"):
            yield f"model.layers.{layer}.mlp.{name}_proj", 32, 64
        yield f"model.layers.{layer}.mlp.down_proj", 64, 32


@contextmanager
def fixture_step(operation):
    """Keep a failed check specific. Hide any exception from the package or file."""
    try:
        yield
    except SmokeError:
        raise
    except Exception:
        raise SmokeError(operation) from None


def check_base(base, torch, transformers, load_file, step=nullcontext):
    with step("read base config"):
        raw = metadata(base / "config.json")
    require(raw.get("model_type") == "llama" and raw.get("architectures") == CONFIG["architectures"],
            "wrong architecture")
    # Saving a config can omit defaults. Check what a local load will use as well.
    with step("reopen base config"):
        config = transformers.LlamaConfig.from_pretrained(base, **LOCAL)
    for key, value in CONFIG.items():
        loaded = getattr(config, key, None)
        saved = raw.get(key, loaded)
        require(type(saved) is type(value) and type(loaded) is type(value)
                and saved == loaded == value, "wrong base config")
    shapes = {"model.embed_tokens.weight": (16, 32), "lm_head.weight": (16, 32),
              "model.norm.weight": (32,)}
    for i in range(2):
        shapes[f"model.layers.{i}.input_layernorm.weight"] = (32,)
        shapes[f"model.layers.{i}.post_attention_layernorm.weight"] = (32,)
    for site, width, height in sites():
        shapes[site + ".weight"] = (height, width)
    with step("read base weights"):
        weights = load_file(product(base / "model.safetensors"), device="cpu")
    require(weights.keys() == shapes.keys(), "wrong base tensors")
    for key, weight in weights.items():
        require(weight.dtype == torch.float32 and tuple(weight.shape) == shapes[key],
                "wrong base weights")


def check_tokenizer(base, transformers, step=nullcontext):
    with step("reopen tokenizer"):
        product(base / "tokenizer.json")
        tokenizer = transformers.AutoTokenizer.from_pretrained(base, **LOCAL)
    with step("read vocabulary"):
        require(tokenizer.get_vocab() == VOCAB and tokenizer.chat_template == TEMPLATE,
                "wrong saved tokenizer")
    for i, (question, answer) in enumerate(PAIRS):
        messages = [{"role": "user", "content": question}, {"role": "assistant", "content": answer}]
        with step("render chat"):
            text = tokenizer.apply_chat_template(messages, tokenize=False, add_generation_prompt=False)
        require(text == f"bos user {question} assistant {answer} eos", "wrong rendered pair")
        with step("encode chat"):
            ids = tokenizer.encode(text, add_special_tokens=False)
        require(ids == [1, 4, 7 + 2 * i, 5, 8 + 2 * i, 2], "wrong pair IDs")


def build_fixture(base, data, load, step=nullcontext):
    fresh(base)
    fresh(data)
    base.mkdir()
    with step("load packages"):
        torch, transformers = load("torch"), load("transformers")
        tokens, safe = load("tokenizers"), load("safetensors.torch")
    with step("prepare model"), torch.device("cpu"):
        torch.manual_seed(42)
        with step("create model config"):
            config = transformers.LlamaConfig(**CONFIG, dtype="float32")
        with step("create model"):
            model = transformers.LlamaForCausalLM(config).float()
        with step("save model"):
            model.save_pretrained(base, safe_serialization=True)
    with step("build vocabulary"):
        words = tokens.Tokenizer(tokens.models.WordLevel(vocab=VOCAB, unk_token="unk"))
        words.pre_tokenizer = tokens.pre_tokenizers.WhitespaceSplit()
    with step("create tokenizer"):
        tokenizer = transformers.PreTrainedTokenizerFast(
            tokenizer_object=words, pad_token="pad", bos_token="bos", eos_token="eos",
            unk_token="unk", chat_template=TEMPLATE,
        )
    with step("save tokenizer"):
        tokenizer.save_pretrained(base)
    check_base(base, torch, transformers, safe.load_file, step)
    check_tokenizer(base, transformers, step)
    with step("write pairs"), data.open("x", encoding="utf-8", newline="\n") as out:
        for question, answer in PAIRS:
            print(json.dumps({"question": question, "answer": answer}), file=out)


def check_lora(config):
    require(config.get("peft_type") == "LORA" and config.get("task_type") == "CAUSAL_LM"
            and config.get("r") == 4 and config.get("lora_alpha") == 8
            and config.get("bias") == "none" and config.get("lora_dropout") == 0,
            "wrong LoRA settings")
    require(config.get("init_lora_weights") is True and config.get("use_rslora") is False
            and config.get("use_dora") is False, "wrong LoRA initialization or scaling")
    for key in ("modules_to_save", "invocation_string", "alora_invocation_tokens", "rank_pattern",
                "alpha_pattern", "lora_bias", "use_qalora", "trainable_token_indices",
                "target_parameters", "layer_replication", "arrow_config"):
        require(not config.get(key), "unexpected LoRA option")
    # PEFT may expand all-linear to a list of layer paths or projection names.
    targets = config.get("target_modules")
    paths = {site for site, _, _ in sites()}
    names = {path.split(".")[-1] for path in paths}
    require(targets == "all-linear" or (isinstance(targets, list)
            and set(targets) in (paths, names)), "wrong LoRA targets")


def check_adapter(adapter, load_file):
    require(adapter.is_dir() and not adapter.is_symlink(), "missing adapter")
    check_lora(metadata(adapter / "adapter_config.json"))
    tensors = load_file(product(adapter / "adapter_model.safetensors"), device="cpu")
    shapes = {}
    for site, width, height in sites():
        shapes[f"base_model.model.{site}.lora_A.weight"] = (4, width)
        shapes[f"base_model.model.{site}.lora_B.weight"] = (height, 4)
    require(tensors.keys() == shapes.keys(), "wrong adapter tensors")
    factors = {}
    changed = False
    for name, tensor in tensors.items():
        require(tensor.is_floating_point() and tuple(tensor.shape) == shapes[name],
                "wrong factor type or shape")
        rows = tensor.float().tolist()
        require(all(finite(x) for row in rows for x in row), "nonfinite factor")
        if name.endswith(".lora_B.weight") and any(x != 0 for row in rows for x in row):
            changed = True
        factors[name] = rows
    require(changed, "all B factors are zero")
    return factors


def convert(convert_python, source, base, adapter, output, invoke):
    fresh(output)
    command = [
        str(convert_python), str(source / "convert_lora_to_gguf.py"),
        "--base", str(base), "--outfile", str(output), str(adapter),
    ]
    result = invoke(command, timeout=300)
    require(result.returncode == 0, "converter exit")
    product(output)


def gguf_layout():
    names = dict(q_proj="attn_q", k_proj="attn_k", v_proj="attn_v", o_proj="attn_output",
                 gate_proj="ffn_gate", up_proj="ffn_up", down_proj="ffn_down")
    for site, width, height in sites():
        _, _, block, _, projection = site.split(".")
        stem = f"blk.{block}.{names[projection]}.weight"
        key = f"base_model.model.{site}"
        yield stem + ".lora_a", key + ".lora_A.weight", (4, width), False
        reorder = projection in ("q_proj", "k_proj")
        yield stem + ".lora_b", key + ".lora_B.weight", (height, 4), reorder


def matches(matrices, factors):
    expected = {}
    for name, key, _, reorder in gguf_layout():
        rows = factors[key]
        if reorder:
            # Each of the four heads interleaves its two halves of four B rows.
            rows = [rows[head * 8 + pair + half * 4]
                    for head in range(4) for pair in range(4) for half in range(2)]
        expected[name] = rows
    return matrices == expected


def gguf_values(reader, gguf, size):
    kind = gguf.GGUFValueType
    for key, field_type, value in (
        ("GGUF.version", kind.UINT32, 3), ("GGUF.tensor_count", kind.UINT64, 28),
        ("general.type", kind.STRING, "adapter"), ("general.architecture", kind.STRING, "llama"),
        ("adapter.type", kind.STRING, "lora"), ("adapter.lora.alpha", kind.FLOAT32, 8.0),
    ):
        field = reader.fields.get(key)
        require(field is not None and field.types == [field_type] and field.contents() == value,
                "wrong GGUF metadata")
    require(gguf.Keys.Adapter.ALORA_INVOCATION_TOKENS not in reader.fields,
            "unexpected invocation tokens")
    alignment = int(reader.alignment)
    start = int(reader.data_offset)
    require(alignment > 0 and alignment & (alignment - 1) == 0
            and start >= 24 and start % alignment == 0, "wrong alignment")
    shapes = {name: shape for name, _, shape, _ in gguf_layout()}
    require(len(reader.tensors) == 28 and {t.name for t in reader.tensors} == shapes.keys(),
            "wrong GGUF tensors")
    matrices = {}
    elements = payload = 0
    for tensor in sorted(reader.tensors, key=lambda t: t.data_offset):
        shape = shapes[tensor.name]
        require(tensor.tensor_type == gguf.GGMLQuantizationType.F32
                and tuple(tensor.shape) == shape[::-1] and tuple(tensor.data.shape) == shape,
                "wrong GGUF type or shape")
        offset = int(tensor.data_offset)
        count = shape[0] * shape[1]
        require(tensor.n_elements == count and tensor.n_bytes == count * 4
                and offset >= start and offset % alignment == 0 and offset + count * 4 <= size,
                "wrong GGUF payload")
        start = offset + count * 4
        elements += count
        payload += count * 4
        rows = tensor.data.tolist()
        require(all(finite(x) for row in rows for x in row), "nonfinite GGUF factor")
        matrices[tensor.name] = rows
    require(elements == 4352 and payload == 17408, "wrong GGUF totals")
    return matrices


def read_gguf(source, output, load):
    with product(output).open("rb") as file:
        require(file.read(4) == b"GGUF", "wrong GGUF magic")
    folder = source / "gguf-py"
    previous = sys.path.copy()
    try:
        sys.path.insert(0, str(folder))
        gguf = load("gguf")
        module = load("gguf.gguf_reader")
        for library, name in ((gguf, "__init__.py"), (module, "gguf_reader.py")):
            require(Path(library.__file__).resolve() == folder / "gguf" / name,
                    "wrong GGUF library")
        reader = module.GGUFReader(output, mode="r")
        try:
            return gguf_values(reader, gguf, output.stat().st_size)
        finally:
            # The pinned reader owns a single NumPy memmap and has no close method.
            reader.data._mmap.close()
    finally:
        sys.path[:] = previous


# llama.cpp e07f2c6cb5a89f7a6439f39656fc24d2ad80455e. Allow LF and CRLF checkouts.
PINS = {
    "convert_lora_to_gguf.py": "9d278b02b1a7a848372f893015c078d150b5c0590859310c1a133440e772ff95",
    "conversion/llama.py": "9bfa155bc5439619813202130757dc07623dd6f21928a59f129ff295e2355a3d",
    "gguf-py/gguf/gguf_reader.py": "d665e1b9f909688a8cea7a78e1012df6ed253ceb9c068241ce498ba646806e34",
}


def inputs(argv):
    tool, source, train, converter = map(Path, argv[:4])
    require(argv[4:] in (["cpu"], ["gpu"]), "wrong mode")
    require(train.is_absolute() and converter.is_absolute() and train.is_file()
            and converter.is_file() and not train.samefile(converter), "need two interpreters")
    trainer = product(tool.parent.parent / "train" / "forge_train.py")
    source = source.resolve()
    product(source / "conversion" / "__init__.py")
    product(source / "gguf-py" / "gguf" / "__init__.py")
    for name, digest in PINS.items():
        raw = product(source / name).read_bytes().replace(b"\r\n", b"\n")
        require(hashlib.sha256(raw).hexdigest() == digest, "source pin mismatch")
    # Pass the very same literal to the isolated reader in the converter environment.
    wrapper = tool.read_text(encoding="ascii")
    _, begin, rest = wrapper.partition("\n$program = @'\n")
    literal, end, _ = rest.partition("\n'@\n")
    require(begin and literal and end, "missing program")
    return train, trainer, source, converter, argv[4] == "cpu", literal


def offline(root, stage, env, hide_gpu):
    home = root / stage
    cache = home / "hub"
    home.mkdir()
    cache.mkdir()
    child = {key: env[key] for key in ("SYSTEMROOT", "WINDIR") if key in env}
    child.update(
        HF_HUB_OFFLINE="1", HF_HUB_DISABLE_IMPLICIT_TOKEN="1", HF_HUB_DISABLE_TELEMETRY="1",
        DO_NOT_TRACK="1", PYTHONUTF8="1", PYTHONNOUSERSITE="1", PYTHONDONTWRITEBYTECODE="1",
        HF_HOME=str(home), HF_HUB_CACHE=str(cache), HOME=str(home), USERPROFILE=str(home),
        TMP=str(home), TEMP=str(home),
        USERNAME="smoke",
    )
    if hide_gpu:
        child["CUDA_VISIBLE_DEVICES"] = "-1"
    return child


def versions(version):
    parts = ["Python=" + sys.version.split()[0]]
    for name in ("torch", "transformers", "peft", "tokenizers", "safetensors", "pyarrow"):
        value = version(name)
        require(re.fullmatch(r"\d{1,4}(?:\.\d{1,4}){1,3}(?:\+(?:cpu|cu\d{2,3}))?", value),
                "bad package version")
        parts.append(name + "=" + value)
    return " ".join(parts)


def entry(argv, load, run, temporary, version, env):
    stage = "setup"
    try:
        if argv[:1] == ["inspect"]:
            stage = "inspection"
            matrices = read_gguf(Path(argv[1]), Path(argv[2]), load)
            return 0, json.dumps(matrices, allow_nan=False)

        train, trainer, source, converter, cpu, literal = inputs(argv)
        with temporary(prefix="Forge smoke ") as folder:
            root = Path(folder).resolve()
            base, data = root / "base model", root / "pairs.jsonl"
            adapter, output = root / "adapter", root / "adapter.gguf"

            def invoke(command, *, timeout, input=""):
                child = offline(root, stage, env, cpu or stage != "training")
                return run(command, cwd=root, env=child, timeout=timeout, input=input,
                           capture_output=True, encoding="utf-8", shell=False, check=False)

            stage = "fixture"
            # Only this private interpreter sees the change. Its parent starts it offline.
            env.update(offline(root, stage, env, True))
            build_fixture(base, data, load, fixture_step)
            packages = versions(version)

            stage = "training"
            fresh(adapter)
            command = trainer_command(train, trainer, base, data, adapter, cpu)
            losses = check_training(invoke(command, timeout=600), adapter, cpu)

            stage = "adapter"
            factors = check_adapter(adapter, load("safetensors.torch").load_file)

            stage = "conversion"
            convert(converter, source, base, adapter, output, invoke)

            stage = "inspection"
            command = [str(converter), "-I", "-B", "-X", "utf8", "-", "inspect",
                       str(source), str(output)]
            result = invoke(command, timeout=120, input=literal)
            if result.returncode != 0:
                # A child can write anything. Keep only fixed reasons from our reader.
                for reason in ("wrong GGUF magic", "wrong GGUF library", "wrong GGUF metadata",
                               "unexpected invocation tokens", "wrong alignment", "wrong GGUF tensors",
                               "wrong GGUF type or shape", "wrong GGUF payload", "nonfinite GGUF factor",
                               "wrong GGUF totals", "system error", "import error"):
                    if result.stdout.strip() == "inspection failed - " + reason:
                        raise SmokeError(reason)
                raise SmokeError("reader exit")
            matrices = json.loads(result.stdout, object_pairs_hook=unique_fields)
            # JSON false compares equal to zero in Python.
            require(matches(matrices, factors) and all(
                finite(x) for matrix in matrices.values() for row in matrix for x in row
            ), "GGUF values differ")
            stage = "cleanup"

        mode = "CPU" if cpu else "GPU"
        values = ",".join(map(str, losses))
        return 0, (f"{mode} {packages} steps={len(losses)} losses={values} "
                   f"adapter={len(factors)} nonzero B GGUF={len(matrices)} "
                   "4352 F32 values matched 17408 bytes")
    except SmokeError as error:
        return 1, f"{stage} failed - {error}"
    except Exception as error:
        # Package and process exceptions can contain paths or input. Never echo them.
        if isinstance(error, TimeoutError) or type(error).__name__ == "TimeoutExpired":
            reason = "timeout"
        elif isinstance(error, OSError):
            reason = "system error"
        elif isinstance(error, json.JSONDecodeError):
            reason = "invalid JSON"
        elif isinstance(error, ImportError):
            reason = "import error"
        else:
            reason = "operation error"
        return 1, f"{stage} failed - {reason}"


if __name__ == "__main__":
    import importlib
    import subprocess
    import tempfile
    from importlib.metadata import version

    with open(os.devnull, "w") as sink, redirect_stdout(sink), redirect_stderr(sink):
        code, report = entry(sys.argv[1:], importlib.import_module, subprocess.run,
                             tempfile.TemporaryDirectory, version, os.environ)
    print(report)
    raise SystemExit(code)
'@

$process = [Diagnostics.Process]::new()
$started = $false
try {
    $mode = if ($Cpu) { 'cpu' } else { 'gpu' }
    $Source = [IO.Path]::GetFullPath($Source, $PWD.ProviderPath)
    $TrainPython = [IO.Path]::GetFullPath($TrainPython, $PWD.ProviderPath)
    $ConvertPython = [IO.Path]::GetFullPath($ConvertPython, $PWD.ProviderPath)
    if (-not [IO.File]::Exists($TrainPython)) { throw 'Missing interpreter' }
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $TrainPython
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $info.Environment.Clear()
    foreach ($key in 'SYSTEMROOT', 'WINDIR', 'TMP', 'TEMP') {
        $info.Environment[$key] = [Environment]::GetEnvironmentVariable($key)
    }
    foreach ($key in 'HF_HUB_OFFLINE', 'HF_HUB_DISABLE_IMPLICIT_TOKEN', 'HF_HUB_DISABLE_TELEMETRY',
                     'DO_NOT_TRACK', 'PYTHONUTF8', 'PYTHONNOUSERSITE', 'PYTHONDONTWRITEBYTECODE') {
        $info.Environment[$key] = '1'
    }
    $info.Environment['CUDA_VISIBLE_DEVICES'] = '-1'
    foreach ($value in '-I', '-B', '-X', 'utf8', '-',
                       $PSCommandPath, $Source, $TrainPython, $ConvertPython, $mode) {
        $info.ArgumentList.Add($value)
    }
    $process.StartInfo = $info
    if (-not $process.Start()) { throw 'Start failed' }
    $started = $true
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (-not $process.StandardInput.WriteAsync($program).Wait(30000)) { throw 'Write timeout' }
    $process.StandardInput.Close()
    if (-not $process.WaitForExit(1500000)) { throw 'Timeout' }
    $code = $process.ExitCode
    $line = $stdout.GetAwaiter().GetResult().Trim()
    $null = $stderr.GetAwaiter().GetResult()
    if ($code -eq 0) {
        if ($line -cnotmatch '\A(CPU|GPU) Python=[A-Za-z0-9=.,+ -]{1,400}\z') { throw 'No summary' }
        Write-Output $line
    } elseif ($line -cmatch '\A[a-z]+ failed - [A-Za-z0-9 ]{1,80}\z') {
        [Console]::Error.WriteLine($line)
    } else {
        [Console]::Error.WriteLine('Controller failed')
    }
} catch {
    $code = 1
    if ($started -and -not $process.HasExited) { $process.Kill($true) }
    [Console]::Error.WriteLine('Controller failed to start or finish')
} finally {
    $process.Dispose()
}
exit $code
