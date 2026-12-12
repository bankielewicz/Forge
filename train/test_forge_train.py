import io
import json
import math
import unittest
from contextlib import redirect_stderr, redirect_stdout

import forge_train


MODEL = r"C:\Models\_train\sources\Qwen2.5-7B-Instruct"
DATA = r"C:\Models\_train\datasets\gsm8k\train"
OUT = r"C:\Models\_train\runs\gsm8k-tune\adapter"
SAMPLE = [
    "--model", MODEL, "--data", DATA, "--out", OUT,
    "--kind", "pairs", "--ask", "question", "--answer", "answer",
    "--rows", "200", "--passes", "1", "--tokens", "512", "--accumulate", "4",
    "--rank", "8", "--rate", "0.0002", "--steps", "50",
]


def with_column(kind, column):
    return SAMPLE[:6] + ["--kind", kind, "--column", column] + SAMPLE[12:]


class ArgumentTests(unittest.TestCase):
    def assert_bad_call(self, argv):
        out = io.StringIO()
        err = io.StringIO()
        with redirect_stdout(out), redirect_stderr(err), self.assertRaises(SystemExit) as caught:
            forge_train.read_arguments(argv)
        self.assertEqual(caught.exception.code, 2)
        self.assertEqual(out.getvalue(), "")
        self.assertTrue(err.getvalue())

    def test_sample_call_reads_each_value(self):
        args = forge_train.read_arguments(SAMPLE)
        self.assertEqual(vars(args), {
            "model": MODEL, "data": DATA, "out": OUT,
            "kind": "pairs", "column": None, "ask": "question", "answer": "answer",
            "rows": 200, "passes": 1, "tokens": 512, "accumulate": 4,
            "rank": 8, "rate": 0.0002, "steps": 50, "cpu": False,
        })

    def test_order_does_not_matter_and_forge_sets_the_step_count(self):
        args = forge_train.read_arguments(["--steps", "7"] + SAMPLE[:-2])
        self.assertEqual(args.steps, 7)
        self.assertEqual(args.rows, 200)
        self.assertEqual(args.answer, "answer")

    def test_cpu_is_a_flag_and_spaces_stay_in_the_path(self):
        path = r"C:\My Models\small model"
        args = forge_train.read_arguments(["--cpu", "--model", path] + SAMPLE[2:])
        self.assertTrue(args.cpu)
        self.assertEqual(args.model, path)
        self.assert_bad_call(SAMPLE + ["--cpu", "true"])

    def test_text_and_chat_take_one_column(self):
        for kind, column in (("text", "text"), ("chat", "messages")):
            with self.subTest(kind=kind):
                args = forge_train.read_arguments(with_column(kind, column))
                self.assertEqual((args.kind, args.column), (kind, column))
                self.assertIsNone(args.ask)
                self.assertIsNone(args.answer)

    def test_each_required_name_must_be_present(self):
        for i in range(0, len(SAMPLE), 2):
            with self.subTest(name=SAMPLE[i]):
                self.assert_bad_call(SAMPLE[:i] + SAMPLE[i + 2:])
        for kind in ("chat", "text"):
            with self.subTest(kind=kind):
                self.assert_bad_call(SAMPLE[:6] + ["--kind", kind] + SAMPLE[12:])

    def test_unknown_names_short_names_and_unknown_kinds_fail(self):
        self.assert_bad_call(SAMPLE + ["--extra", "value"])
        self.assert_bad_call(["--mod", MODEL] + SAMPLE[2:])
        self.assert_bad_call(with_column("table", "text"))

    def test_column_names_must_fit_the_kind(self):
        self.assert_bad_call(SAMPLE + ["--column", "text"])
        for kind in ("chat", "text"):
            for name in ("--ask", "--answer"):
                with self.subTest(kind=kind, name=name):
                    self.assert_bad_call(with_column(kind, "col") + [name, "extra"])

    def test_each_whole_number_must_be_positive(self):
        for name in ("--rows", "--passes", "--tokens", "--accumulate", "--rank", "--steps"):
            with self.subTest(name=name):
                argv = SAMPLE.copy()
                argv[argv.index(name) + 1] = "0"
                self.assert_bad_call(argv)

    def test_only_plain_digits_make_a_whole_number(self):
        for value in ("-1", "+2", "1.5", "1,000", "1_000", " 2", "\uFF12"):
            with self.subTest(value=value):
                argv = SAMPLE.copy()
                argv[argv.index("--rows") + 1] = value
                self.assert_bad_call(argv)

    def test_rate_accepts_an_exponent(self):
        argv = SAMPLE.copy()
        argv[argv.index("--rate") + 1] = "2E-04"
        self.assertEqual(forge_train.read_arguments(argv).rate, 0.0002)

    def test_rate_must_be_a_positive_finite_number(self):
        for value in ("0", "-1", "0,0002", "not-a-number", "nan", "inf", "1e400"):
            with self.subTest(value=value):
                argv = SAMPLE.copy()
                argv[argv.index("--rate") + 1] = value
                self.assert_bad_call(argv)

    def test_paths_and_column_names_cannot_be_blank(self):
        for name in ("--model", "--out", "--data", "--ask", "--answer"):
            with self.subTest(name=name):
                argv = SAMPLE.copy()
                argv[argv.index(name) + 1] = "  "
                self.assert_bad_call(argv)
        self.assert_bad_call(with_column("text", ""))


class Output(io.StringIO):
    def __init__(self):
        super().__init__()
        self.flushes = []

    def flush(self):
        self.flushes.append(self.getvalue())


class EventTests(unittest.TestCase):
    def test_six_lines_match_the_contract(self):
        samples = [
            ("phase", {"phase": "load"},
             '{"forge": 1, "event": "phase", "phase": "load"}'),
            ("phase", {"phase": "train"},
             '{"forge": 1, "event": "phase", "phase": "train"}'),
            ("step", {"step": 21, "of": 50, "loss": 1.42, "gpuMiB": 7780, "seconds": 7.3},
             '{"forge": 1, "event": "step", "step": 21, "of": 50, "loss": 1.42, "gpuMiB": 7780, "seconds": 7.3}'),
            ("phase", {"phase": "save"},
             '{"forge": 1, "event": "phase", "phase": "save"}'),
            ("done", {"adapter": OUT, "loss": 0.88},
             r'{"forge": 1, "event": "done", "adapter": "C:\\Models\\_train\\runs\\gsm8k-tune\\adapter", "loss": 0.88}'),
            ("error", {"kind": "gpu-memory", "text": "CUDA out of memory. Tried to allocate 64.00 MiB."},
             '{"forge": 1, "event": "error", "kind": "gpu-memory", "text": "CUDA out of memory. Tried to allocate 64.00 MiB."}'),
        ]
        for event, fields, expected in samples:
            with self.subTest(event=event, fields=fields):
                self.assertEqual(forge_train.event_line(event, **fields), expected)

    def test_path_escapes_slashes_quotes_and_non_ascii_letters(self):
        line = forge_train.event_line("done", adapter='C:\\Caf\u00e9 "small"', loss=0.123456)
        self.assertEqual(
            line,
            r'{"forge": 1, "event": "done", "adapter": "C:\\Caf\u00e9 \"small\"", "loss": 0.1235}',
        )

    def test_step_orders_the_fields_and_rounds_loss_and_seconds(self):
        line = forge_train.event_line("step", seconds=2.36, gpuMiB=0, loss=1.234567, of=9, step=3)
        self.assertEqual(
            line,
            '{"forge": 1, "event": "step", "step": 3, "of": 9, "loss": 1.2346, "gpuMiB": 0, "seconds": 2.4}',
        )

    def test_step_can_omit_gpu_memory_and_time(self):
        self.assertEqual(
            forge_train.event_line("step", step=1, of=2, loss=0.5),
            '{"forge": 1, "event": "step", "step": 1, "of": 2, "loss": 0.5}',
        )

    def test_a_non_finite_loss_gives_only_the_error_line(self):
        for loss in (math.nan, math.inf, -math.inf):
            for event, fields in (("step", {"step": 1, "of": 2}), ("done", {"adapter": OUT})):
                with self.subTest(event=event, loss=loss):
                    self.assertEqual(
                        forge_train.event_line(event, loss=loss, **fields),
                        '{"forge": 1, "event": "error", "kind": "other", "text": "The loss is not a number."}',
                    )

    def test_each_line_end_in_an_error_becomes_one_space(self):
        line = forge_train.event_line("error", kind="other", text="a\r\nb\nc\rd")
        self.assertEqual(json.loads(line)["text"], "a b c d")

    def test_error_text_keeps_300_characters_before_json_escapes(self):
        line = forge_train.event_line("error", kind="other", text="\u00e9" * 1000)
        self.assertEqual(json.loads(line)["text"], "\u00e9" * 300)

    def test_say_flushes_each_line_after_the_line_end(self):
        out = Output()
        forge_train.say(out, "phase", phase="load")
        forge_train.say(out, "phase", phase="train")
        first = '{"forge": 1, "event": "phase", "phase": "load"}' + "\n"
        second = '{"forge": 1, "event": "phase", "phase": "train"}' + "\n"
        self.assertEqual(out.flushes, [first, first + second])
        self.assertEqual(out.getvalue(), first + second)

    def test_done_loss_uses_only_the_last_ten_steps(self):
        self.assertEqual(forge_train.done_loss([1000] + list(range(1, 11))), 5.5)

    def test_done_loss_rounds_the_mean_of_a_short_run(self):
        self.assertEqual(forge_train.done_loss([1.0, 1.0, 0.0]), 0.6667)


class OutOfMemoryError(Exception):
    pass


class ErrorTests(unittest.TestCase):
    def test_gpu_memory_errors_use_the_type_name_or_the_runtime_message(self):
        self.assertEqual(forge_train.error_kind(OutOfMemoryError("full")), "gpu-memory")
        self.assertEqual(forge_train.error_kind(RuntimeError("CUDA OUT OF MEMORY.")), "gpu-memory")
        self.assertEqual(forge_train.error_kind(ValueError("out of memory")), "other")

    def test_no_gpu_and_no_usable_rows_have_their_own_kinds(self):
        self.assertEqual(forge_train.error_kind(forge_train.NoGpuError()), "no-gpu")
        self.assertEqual(forge_train.error_kind(forge_train.NoRowsError()), "no-rows")

    def test_missing_files_and_a_full_disk_have_different_kinds(self):
        self.assertEqual(forge_train.error_kind(FileNotFoundError("gone")), "missing-file")
        self.assertEqual(forge_train.error_kind(OSError(28, "full")), "disk")
        self.assertEqual(forge_train.error_kind(OSError(5, "read failed")), "other")

    def test_only_other_errors_add_the_type_name_to_the_text(self):
        self.assertEqual(forge_train.error_text(ValueError("bad input")), "ValueError: bad input")
        self.assertEqual(forge_train.error_text(RuntimeError("CUDA out of memory.")), "CUDA out of memory.")
