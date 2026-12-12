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
'@
