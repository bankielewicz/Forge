$program = @'
import json
import sys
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


def check_base(base, torch, transformers, load_file):
    raw = metadata(base / "config.json")
    require(raw.get("model_type") == "llama" and raw.get("architectures") == CONFIG["architectures"],
            "wrong architecture")
    # Saving a config can omit defaults. Check what a local load will use as well.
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
    weights = load_file(product(base / "model.safetensors"), device="cpu")
    require(weights.keys() == shapes.keys(), "wrong base tensors")
    for key, weight in weights.items():
        require(weight.dtype == torch.float32 and tuple(weight.shape) == shapes[key],
                "wrong base weights")


def check_tokenizer(base, transformers):
    product(base / "tokenizer.json")
    tokenizer = transformers.AutoTokenizer.from_pretrained(base, **LOCAL)
    require(tokenizer.get_vocab() == VOCAB and tokenizer.chat_template == TEMPLATE,
            "wrong saved tokenizer")
    for i, (question, answer) in enumerate(PAIRS):
        messages = [{"role": "user", "content": question}, {"role": "assistant", "content": answer}]
        text = tokenizer.apply_chat_template(messages, tokenize=False, add_generation_prompt=False)
        require(text == f"bos user {question} assistant {answer} eos", "wrong rendered pair")
        ids = tokenizer.encode(text, add_special_tokens=False)
        require(ids == [1, 4, 7 + 2 * i, 5, 8 + 2 * i, 2], "wrong pair IDs")


def build_fixture(base, data, load):
    fresh(base)
    fresh(data)
    base.mkdir()
    torch, transformers = load("torch"), load("transformers")
    tokens, safe = load("tokenizers"), load("safetensors.torch")
    with torch.device("cpu"):
        torch.manual_seed(42)
        config = transformers.LlamaConfig(**CONFIG, dtype="float32")
        model = transformers.LlamaForCausalLM(config).float()
        model.save_pretrained(base, safe_serialization=True)
    words = tokens.Tokenizer(tokens.models.WordLevel(vocab=VOCAB, unk_token="unk"))
    words.pre_tokenizer = tokens.pre_tokenizers.WhitespaceSplit()
    tokenizer = transformers.PreTrainedTokenizerFast(
        tokenizer_object=words, pad_token="pad", bos_token="bos", eos_token="eos",
        unk_token="unk", chat_template=TEMPLATE,
    )
    tokenizer.save_pretrained(base)
    check_base(base, torch, transformers, safe.load_file)
    check_tokenizer(base, transformers)
    with data.open("x", encoding="utf-8", newline="\n") as out:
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
'@
