import argparse
import ast
import builtins
import hashlib
import io
import json
import math
import os
import re
import sys
import tempfile
import textwrap
import unittest
from contextlib import chdir, redirect_stderr, redirect_stdout
from contextlib import contextmanager
from decimal import Decimal
from pathlib import Path
from types import ModuleType
from types import SimpleNamespace
from unittest.mock import Mock, call, patch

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

    def test_joined_question_name_can_start_with_a_dash(self):
        argv = SAMPLE[:8] + ["--ask=-q", "--answer=reply"] + SAMPLE[12:]
        args = forge_train.read_arguments(argv)
        self.assertEqual((args.ask, args.answer), ("-q", "reply"))

    def test_joined_column_named_cpu_leaves_the_cpu_switch_off(self):
        argv = SAMPLE[:6] + ["--kind", "text", "--column=--cpu"] + SAMPLE[12:]
        args = forge_train.read_arguments(argv)
        self.assertEqual(args.column, "--cpu")
        self.assertFalse(args.cpu)

    def test_joined_names_keep_a_leading_equals_sign_and_spaces(self):
        argv = SAMPLE[:8] + ["--ask==lead", "--answer=two words"] + SAMPLE[12:]
        args = forge_train.read_arguments(argv)
        self.assertEqual((args.ask, args.answer), ("=lead", "two words"))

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

    def test_gpu_memory_drops_the_fraction_and_keeps_whole_numbers(self):
        for reading, expected in ((1.9, 1), (1.0, 1), (0.5, 0), (2**53 + 1, 2**53 + 1)):
            with self.subTest(reading=reading):
                line = forge_train.event_line("step", step=1, of=2, loss=1.5, gpuMiB=reading)
                value = json.loads(line)["gpuMiB"]
                self.assertIs(type(value), int)
                self.assertEqual(value, expected)

    def test_step_keeps_gpu_memory_through_the_signed_64_bit_limit(self):
        maximum = 9_223_372_036_854_775_807
        for reading, expected in (
            (maximum, maximum),
            (maximum + 1, None),
            (Decimal("9223372036854775807.9"), maximum),
            (1.9, 1),
            (-0.1, None),
            (math.inf, None),
            (None, None),
        ):
            with self.subTest(reading=reading):
                line = forge_train.event_line("step", step=1, of=2, loss=1.5, gpuMiB=reading)
                step = json.loads(line)
                if expected is None:
                    self.assertNotIn("gpuMiB", step)
                else:
                    self.assertIn("gpuMiB", step)
                    self.assertIs(type(step["gpuMiB"]), int)
                    self.assertEqual(step["gpuMiB"], expected)

    def test_step_omits_a_bad_gpu_memory_reading(self):
        for reading in (-1, -0.1, math.nan, math.inf, -math.inf, None, "5", False, []):
            with self.subTest(reading=reading):
                line = forge_train.event_line("step", step=1, of=2, loss=1.5, gpuMiB=reading)
                self.assertNotIn("gpuMiB", json.loads(line))

    def test_loss_and_seconds_become_floats_before_rounding(self):
        loss = Decimal("1.00005")
        step = forge_train.event_line("step", step=1, of=1, loss=loss, seconds=Decimal("2.55"))
        done = forge_train.event_line("done", adapter=OUT, loss=loss)
        self.assertEqual(json.loads(step)["seconds"], 2.5)
        self.assertEqual(json.loads(step)["loss"], 1.0001)
        self.assertEqual(json.loads(done)["loss"], 1.0001)
        self.assertEqual(forge_train.done_loss([loss]), 1.0001)

    def test_large_integer_loss_has_the_same_precision_as_a_float(self):
        loss = 2**53 + 1
        step = forge_train.event_line("step", step=1, of=1, loss=loss, seconds=1)
        done = forge_train.event_line("done", adapter=OUT, loss=loss)
        for line in (step, done):
            value = json.loads(line)["loss"]
            self.assertIs(type(value), float)
            self.assertEqual(value, 9007199254740992.0)
        self.assertIs(type(json.loads(step)["seconds"]), float)

    def test_a_non_finite_loss_raises_before_a_line_can_be_written(self):
        for loss in (math.nan, math.inf, -math.inf):
            for event, fields in (("step", {"step": 1, "of": 2}), ("done", {"adapter": OUT})):
                with self.subTest(event=event, loss=loss):
                    with self.assertRaises(Exception) as caught:
                        forge_train.event_line(event, loss=loss, **fields)
                    error = caught.exception
                    self.assertIsInstance(error, forge_train.LossError)
                    self.assertEqual(str(error), "The loss is not a number.")
                    kind = forge_train.error_kind(error)
                    text = forge_train.error_text(error)
                    self.assertEqual(
                        forge_train.event_line("error", kind=kind, text=text),
                        '{"forge": 1, "event": "error", "kind": "other", "text": "The loss is not a number."}',
                    )

    def test_each_line_end_in_an_error_becomes_one_space(self):
        line = forge_train.event_line("error", kind="other", text="a\r\nb\nc\rd")
        self.assertEqual(json.loads(line)["text"], "a b c d")

    def test_error_text_keeps_300_characters_before_json_escapes(self):
        line = forge_train.event_line("error", kind="other", text="\u00e9" * 1000)
        self.assertEqual(json.loads(line)["text"], "\u00e9" * 300)

    def test_error_replaces_each_lone_surrogate_and_keeps_valid_pairs(self):
        text = "\udc00a\ud800b\udfff\U0001f680\ud83d\ude80"
        line = forge_train.event_line("error", kind="other", text=text)
        self.assertEqual(json.loads(line)["text"], "\ufffda\ufffdb\ufffd\U0001f680\U0001f680")

    def test_error_counts_pairs_and_line_ends_before_the_cut(self):
        text = "x" * 297 + "\ud800\r\n\ud83d\ude80extra"
        line = forge_train.event_line("error", kind="disk", text=text)
        self.assertEqual(json.loads(line)["text"], "x" * 297 + "\ufffd \U0001f680")

    def test_done_replaces_only_lone_surrogates_in_the_adapter(self):
        path = OUT + "\ud800a\udc00\U0001f680"
        line = forge_train.event_line("done", adapter=path, loss=1.25)
        self.assertEqual(json.loads(line)["adapter"], OUT + "\ufffda\ufffd\U0001f680")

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


class RowTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.files = {}
        self.opened = []

    def add_parquet(self, name, rows):
        path = self.root / name
        path.touch()
        self.files[path] = rows
        return path

    def read_parquet(self, file, limit):
        self.opened.append((file, limit))
        return self.files[file][:limit]

    def test_jsonl_skips_blank_lines_and_keeps_the_first_rows_in_order(self):
        path = self.root / "my data.jsonl"
        path.write_text('\n{"text":"caf\u00e9"}\n  \t\n{"text":""}\n{"text":"last"}\n',
                        encoding="utf-8")
        first = [{"text": "caf\u00e9"}, {"text": ""}]
        self.assertEqual(forge_train.read_rows(str(path), 2, self.read_parquet), first)
        self.assertEqual(forge_train.read_rows(path, 9, self.read_parquet), first + [{"text": "last"}])
        self.assertEqual(self.opened, [])

    def test_jsonl_accepts_a_byte_order_mark_at_the_start(self):
        path = self.root / "rows.jsonl"
        path.write_text('{"text":"caf\u00e9"}\n{"text":"two"}\n', encoding="utf-8-sig")
        rows = forge_train.read_rows(path, 2, self.read_parquet)
        self.assertEqual(rows, [{"text": "caf\u00e9"}, {"text": "two"}])

    def test_jsonl_stops_before_a_bad_line_after_the_limit(self):
        path = self.root / "rows.jsonl"
        path.write_text('{"text":"first"}\nnot json\n', encoding="utf-8")
        self.assertEqual(forge_train.read_rows(path, 1, self.read_parquet), [{"text": "first"}])

    def test_bad_json_names_the_line_in_the_file_including_blank_lines(self):
        path = self.root / "rows.jsonl"
        path.write_text('{"text":"first"}\n\nbad data\n', encoding="utf-8")
        with self.assertRaises(ValueError) as caught:
            forge_train.read_rows(path, 2, self.read_parquet)
        self.assertEqual(forge_train.error_kind(caught.exception), "other")
        self.assertIn("line 3", forge_train.error_text(caught.exception))
        self.assertNotIn("bad data", forge_train.error_text(caught.exception))

    def test_jsonl_needs_one_object_on_each_nonblank_line(self):
        path = self.root / "rows.jsonl"
        path.write_text('\n["text"]\n', encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "line 2"):
            forge_train.read_rows(path, 1, self.read_parquet)

    def test_one_parquet_file_stops_at_the_count(self):
        path = self.add_parquet("rows.parquet", [{"n": 1}, {"n": 2}, {"n": 3}])
        self.assertEqual(forge_train.read_rows(str(path), 2, self.read_parquet), [{"n": 1}, {"n": 2}])
        self.assertEqual(self.opened, [(path, 2)])

    def test_folder_uses_name_order_and_stops_in_the_second_file(self):
        self.add_parquet("a.parquet", [{"n": 4}])
        second = self.add_parquet("Z.parquet", [{"n": 2}, {"n": 3}])
        first = self.add_parquet("B.parquet", [{"n": 1}])
        (self.root / "A.jsonl").touch()
        (self.root / "0.parquet").mkdir()
        rows = forge_train.read_rows(self.root, 2, self.read_parquet)
        self.assertEqual(rows, [{"n": 1}, {"n": 2}])
        self.assertEqual(self.opened, [(first, 2), (second, 1)])

    def test_full_file_at_the_limit_does_not_open_the_next_file(self):
        first = self.add_parquet("10.parquet", [{"n": 1}])
        self.add_parquet("2.parquet", [{"n": 2}])
        self.assertEqual(forge_train.read_rows(self.root, 1, self.read_parquet), [{"n": 1}])
        self.assertEqual(self.opened, [(first, 1)])

    def test_folder_reads_past_an_empty_file_and_can_end_before_the_count(self):
        last = self.add_parquet("three.parquet", [{"n": 3}])
        first = self.add_parquet("one.parquet", [{"n": 1}, {"n": 2}])
        middle = self.add_parquet("other.parquet", [])
        rows = forge_train.read_rows(self.root, 9, self.read_parquet)
        self.assertEqual(rows, [{"n": 1}, {"n": 2}, {"n": 3}])
        self.assertEqual(self.opened, [(first, 9), (middle, 7), (last, 7)])

    def test_absent_path_and_folder_without_parquet_give_missing_file(self):
        (self.root / "data.jsonl").touch()
        (self.root / "nested").mkdir()
        (self.root / "nested" / "data.parquet").touch()
        for path in (self.root, self.root / "absent", self.root / "x.jsonl", self.root / "x.parquet"):
            with self.subTest(path=path):
                with self.assertRaises(FileNotFoundError) as caught:
                    forge_train.read_rows(path, 1, self.read_parquet)
                self.assertEqual(forge_train.error_kind(caught.exception), "missing-file")
        self.assertEqual(self.opened, [])

    def test_another_file_type_does_not_go_to_the_parquet_reader(self):
        path = self.root / "rows.csv"
        path.touch()
        with self.assertRaises(ValueError):
            forge_train.read_rows(path, 1, self.read_parquet)
        self.assertEqual(self.opened, [])


def parquet_batch(*rows):
    batch = Mock(spec_set=["num_rows", "slice", "to_pylist"])
    batch.num_rows = len(rows)
    batch.to_pylist.side_effect = [list(rows)]
    batch.slice.side_effect = AssertionError("Unexpected slice.")
    return batch


def parquet_reader(*batches):
    def iterate(*, batch_size):
        for batch in batches:
            if isinstance(batch, Exception):
                raise batch
            yield batch

    reader = Mock(spec_set=["iter_batches", "close"])
    reader.iter_batches.side_effect = iterate
    return reader


class ParquetTests(unittest.TestCase):
    path = Path("data folder") / "caf\u00e9 rows.parquet"

    def read(self, limit, *batches, expected_size=None):
        reader = parquet_reader(*batches)
        factory = Mock(side_effect=[reader])
        rows = forge_train.read_parquet_rows(self.path, limit, factory)
        factory.assert_called_once_with(self.path)
        size = limit if expected_size is None else expected_size
        self.assertEqual(reader.mock_calls, [call.iter_batches(batch_size=size), call.close()])
        return rows

    def test_zero_limit_does_not_open_the_file(self):
        factory = Mock(side_effect=AssertionError("Unexpected open."))
        self.assertEqual(forge_train.read_parquet_rows(self.path, 0, factory), [])
        factory.assert_not_called()

    def test_short_file_keeps_the_path_and_closes_once(self):
        batch = parquet_batch({"n": 1}, {"n": 2})
        self.assertEqual(self.read(5, batch), [{"n": 1}, {"n": 2}])
        batch.to_pylist.assert_called_once_with()

    def test_file_without_batches_closes_and_returns_an_empty_list(self):
        self.assertEqual(self.read(2), [])

    def test_an_empty_batch_does_not_end_the_file(self):
        rows = self.read(2, parquet_batch(), parquet_batch({"n": 1}))
        self.assertEqual(rows, [{"n": 1}])

    def test_exact_limit_does_not_request_another_batch(self):
        extra = AssertionError("Requested another batch after reaching the limit.")
        rows = self.read(2, parquet_batch({"n": 1}, {"n": 2}), extra)
        self.assertEqual(rows, [{"n": 1}, {"n": 2}])

    def test_last_batch_is_sliced_before_conversion(self):
        last = parquet_batch({"n": 4}, {"n": 5}, {"n": 6})
        last.to_pylist.side_effect = AssertionError("Converted the unused tail.")
        prefix = parquet_batch({"n": 4})
        last.slice.side_effect = [prefix]
        first = parquet_batch({"n": 1}, {"n": 2})
        extra = AssertionError("Requested another batch after a slice.")
        rows = self.read(4, first, parquet_batch({"n": 3}), last, extra)
        self.assertEqual(rows, [{"n": 1}, {"n": 2}, {"n": 3}, {"n": 4}])
        last.slice.assert_called_once_with(0, 1)
        last.to_pylist.assert_not_called()
        prefix.to_pylist.assert_called_once_with()

    def test_large_limit_caps_the_batch_size_at_1024(self):
        rows = self.read(1_000_000, parquet_batch({"n": 1}), expected_size=1024)
        self.assertEqual(rows, [{"n": 1}])

    def test_open_error_has_no_file_to_close(self):
        error = OSError("Cannot open the file.")
        reader = parquet_reader()
        factory = Mock(return_value=reader, side_effect=error)
        with self.assertRaises(OSError) as caught:
            forge_train.read_parquet_rows(self.path, 2, factory)
        self.assertIs(caught.exception, error)
        factory.assert_called_once_with(self.path)
        self.assertEqual(reader.mock_calls, [])

    def check_read_error(self, failure, error):
        first = parquet_batch({"n": 1})
        reader = parquet_reader(first, failure)
        factory = Mock(side_effect=[reader])
        with self.assertRaises(type(error)) as caught:
            forge_train.read_parquet_rows(self.path, 3, factory)
        self.assertIs(caught.exception, error)
        first.to_pylist.assert_called_once_with()
        factory.assert_called_once_with(self.path)
        reader.iter_batches.assert_called_once_with(batch_size=3)
        self.assertEqual(reader.close.call_count, 1, "A failed read must close the file once.")

    def test_iteration_error_closes_without_returning_partial_rows(self):
        error = OSError("Cannot read the next batch.")
        self.check_read_error(error, error)

    def test_conversion_error_closes_without_returning_partial_rows(self):
        error = ValueError("Cannot convert this batch.")
        batch = parquet_batch({"n": 2})
        batch.to_pylist.side_effect = error
        self.check_read_error(batch, error)
        batch.to_pylist.assert_called_once_with()

    def test_folder_counts_rows_before_rejecting_a_chat(self):
        chat = {"text": "lower", "Text": "upper", "messages": [
            {"from": "human", "value": "One?", "weight": 0.5},
            {"from": "gpt", "value": "1"},
        ]}
        bad = {"messages": [
            {"role": "user", "content": "Two?"},
            {"role": "assistant", "content": [{"text": "2", "flag": False, "extra": None}]},
        ]}
        readers = [parquet_reader(), parquet_reader(parquet_batch(chat, bad)),
                   parquet_reader(parquet_batch({"text": "last"}))]
        factory = Mock(side_effect=readers)

        def read_file(file, limit):
            return forge_train.read_parquet_rows(file, limit, factory)

        read = Mock(side_effect=read_file)
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            empty, short, last, unused = [root / name for name in (
                "B.parquet", "Z caf\u00e9.parquet", "a.parquet", "beyond.parquet",
            )]
            for path in (unused, last, short, empty):
                path.touch()
            rows = forge_train.read_rows(root, 3, read)

        self.assertEqual(read.call_args_list, [call(empty, 3), call(short, 3), call(last, 1)])
        self.assertEqual(factory.call_args_list, [call(empty), call(short), call(last)])
        for reader, size in zip(readers, (3, 3, 1)):
            self.assertEqual(reader.mock_calls, [call.iter_batches(batch_size=size), call.close()])
        self.assertEqual(len(rows), 3)
        self.assertEqual((rows[0]["text"], rows[0]["Text"]), ("lower", "upper"))
        self.assertEqual(rows[0]["messages"][0]["weight"], 0.5)
        self.assertEqual(rows[1]["messages"][1]["content"], [
            {"text": "2", "flag": False, "extra": None},
        ])
        self.assertEqual(rows[2], {"text": "last"})
        self.assertEqual(forge_train.make_messages(rows[0], "chat", "messages", None, None), [
            {"role": "user", "content": "One?"},
            {"role": "assistant", "content": "1"},
        ])
        self.assertIsNone(forge_train.make_messages(rows[1], "chat", "messages", None, None))


class MessageTests(unittest.TestCase):
    def test_chat_keeps_role_content_and_order(self):
        messages = [
            {"role": "system", "content": "Be brief."},
            {"role": "user", "content": " One? "},
            {"role": "assistant", "content": "1"},
            {"role": "user", "content": "Two?"},
            {"role": "assistant", "content": "2"},
        ]
        row = {"messages": messages}
        self.assertEqual(forge_train.make_messages(row, "chat", "messages", None, None), messages)

    def test_chat_maps_from_and_value_to_role_and_content(self):
        row = {"conversations": [
            {"from": "system", "value": "Be brief."},
            {"from": "human", "value": "One?"},
            {"from": "gpt", "value": "1"},
        ]}
        result = forge_train.make_messages(row, "chat", "conversations", None, None)
        self.assertEqual(result, [
            {"role": "system", "content": "Be brief."},
            {"role": "user", "content": "One?"},
            {"role": "assistant", "content": "1"},
        ])
        self.assertEqual(row["conversations"][1], {"from": "human", "value": "One?"})

    def test_chat_prefers_usable_role_and_content(self):
        row = {"messages": [
            {"role": "user", "content": "One?", "from": "gpt", "value": "other"},
            {"role": "assistant", "content": "1", "from": "human", "value": "two"},
        ]}
        self.assertEqual(forge_train.make_messages(row, "chat", "messages", None, None), [
            {"role": "user", "content": "One?"},
            {"role": "assistant", "content": "1"},
        ])

    def test_chat_uses_from_and_value_when_content_is_unusable(self):
        for content in ([{"type": "text", "text": "part"}], None, " \t"):
            with self.subTest(content=content):
                row = {"messages": [
                    {"role": "system", "content": content, "from": "human", "value": " hi "},
                    {"role": "assistant", "content": "ok"},
                ]}
                self.assertEqual(forge_train.make_messages(row, "chat", "messages", None, None), [
                    {"role": "user", "content": " hi "},
                    {"role": "assistant", "content": "ok"},
                ])

    def test_chat_uses_from_and_value_when_role_is_unknown(self):
        for role in ("tool", None, []):
            with self.subTest(role=role):
                row = {"messages": [
                    {"role": "user", "content": "hi"},
                    {"role": role, "content": "other", "from": "gpt", "value": "ok"},
                ]}
                self.assertEqual(forge_train.make_messages(row, "chat", "messages", None, None), [
                    {"role": "user", "content": "hi"},
                    {"role": "assistant", "content": "ok"},
                ])

    def test_chat_needs_one_whole_usable_pair_per_item(self):
        for item in (
            {"role": "user", "value": "hi"},
            {"role": "user", "content": None, "from": "tool", "value": "hi"},
            {"role": "tool", "content": "hi", "from": "human", "value": " "},
        ):
            with self.subTest(item=item):
                row = {"messages": [
                    {"role": "user", "content": "hi"}, item,
                    {"role": "assistant", "content": "ok"},
                ]}
                self.assertIsNone(forge_train.make_messages(row, "chat", "messages", None, None))

    def test_chat_needs_a_list_with_both_user_and_assistant(self):
        user = {"role": "user", "content": "One?"}
        answer = {"role": "assistant", "content": "1"}
        for chat in (None, "chat", {}, [], [user], [answer], [user, user]):
            with self.subTest(chat=chat):
                row = {"messages": chat}
                self.assertIsNone(forge_train.make_messages(row, "chat", "messages", None, None))

    def test_one_bad_item_makes_the_whole_chat_unusable(self):
        items = [
            None, "bad", {}, {"role": "user"}, {"content": "hello"},
            {"role": "tool", "content": "reply"}, {"role": [], "content": "bad"},
            {"role": "system", "content": " \t"}, {"role": "assistant", "content": 3},
            {"from": "human", "content": "wrong keys"}, {"from": "gpt", "value": None},
        ]
        for item in items:
            with self.subTest(item=item):
                row = {"messages": [
                    {"role": "user", "content": "One?"}, item,
                    {"role": "assistant", "content": "1"},
                ]}
                self.assertIsNone(forge_train.make_messages(row, "chat", "messages", None, None))

    def test_a_pair_uses_the_chosen_names_and_keeps_the_words(self):
        row = {"q": " one? ", "a": "1\n", "other": "ignore"}
        result = forge_train.make_messages(row, "pairs", None, "q", "a")
        self.assertEqual(result, [
            {"role": "user", "content": " one? "},
            {"role": "assistant", "content": "1\n"},
        ])

    def test_each_part_of_a_pair_needs_text(self):
        for name in ("q", "a"):
            for value in ("", " \n", 5, None, ["answer"]):
                with self.subTest(name=name, value=value):
                    row = {"q": "One?", "a": "1"}
                    row[name] = value
                    self.assertIsNone(forge_train.make_messages(row, "pairs", None, "q", "a"))

    def test_text_keeps_spaces_and_line_ends(self):
        text = "  hello\nthere \t"
        self.assertEqual(forge_train.make_messages({"body": text}, "text", "body", None, None), text)

    def test_blank_or_non_text_values_are_unusable(self):
        for value in ("   ", "", 7, None, [], {}):
            with self.subTest(value=value):
                row = {"body": value}
                self.assertIsNone(forge_train.make_messages(row, "text", "body", None, None))

    def test_missing_columns_are_unusable(self):
        self.assertIsNone(forge_train.make_messages({}, "chat", "messages", None, None))
        self.assertIsNone(forge_train.make_messages({}, "text", "text", None, None))
        self.assertIsNone(forge_train.make_messages({"q": "One?"}, "pairs", None, "q", "a"))
        self.assertIsNone(forge_train.make_messages({"a": "1"}, "pairs", None, "q", "a"))


class Tokenizer:
    def __init__(self, ids):
        self.ids = ids
        self.chat_template = "a template"
        self.calls = []

    def apply_chat_template(self, messages, *, tokenize, add_generation_prompt):
        self.calls.append(("template", messages, tokenize, add_generation_prompt))
        return "rendered chat"

    def encode(self, text, *, add_special_tokens):
        self.calls.append(("encode", text, add_special_tokens))
        return self.ids[text]


class ExampleTests(unittest.TestCase):
    def test_a_pair_goes_to_the_template_as_two_messages(self):
        tokenizer = Tokenizer({"rendered chat": [7, 11, 5, 9]})
        rows = [{"q": "One?", "a": "1"}, {"q": "Two?", "a": ""}]
        result = forge_train.make_examples(rows, tokenizer, 3, "pairs", None, "q", "a")
        self.assertEqual(result, ([[7, 11, 5]], 1))
        self.assertEqual(tokenizer.calls, [
            ("template", [
                {"role": "user", "content": "One?"},
                {"role": "assistant", "content": "1"},
            ], False, False),
            ("encode", "rendered chat", False),
        ])

    def test_chat_uses_the_template_after_changing_the_role_names(self):
        tokenizer = Tokenizer({"rendered chat": [8, 3]})
        rows = [{"chat": [
            {"from": "system", "value": "Be brief."},
            {"from": "human", "value": "One?"},
            {"from": "gpt", "value": "1"},
        ]}]
        result = forge_train.make_examples(rows, tokenizer, 4, "chat", "chat", None, None)
        self.assertEqual(result, ([[8, 3]], 0))
        self.assertEqual(tokenizer.calls, [
            ("template", [
                {"role": "system", "content": "Be brief."},
                {"role": "user", "content": "One?"},
                {"role": "assistant", "content": "1"},
            ], False, False),
            ("encode", "rendered chat", False),
        ])

    def test_text_goes_in_as_it_is_and_only_tokens_are_cut(self):
        tokenizer = Tokenizer({" first\n": [100], "x": [11, 4, 7]})
        del tokenizer.chat_template
        rows = [{"t": " first\n"}, {}, {"t": "  "}, {"t": "x"}, {"t": 8}]
        result = forge_train.make_examples(rows, tokenizer, 2, "text", "t", None, None)
        self.assertEqual(result, ([[100], [11, 4]], 3))
        self.assertEqual(tokenizer.calls, [("encode", " first\n", True), ("encode", "x", True)])

    def test_a_template_can_refuse_one_row_and_accept_the_next(self):
        tokenizer = Tokenizer({"rendered chat": [8, 3]})
        tokenizer.apply_chat_template = Mock(side_effect=[ValueError("bad order"), "rendered chat"])
        user = {"role": "user", "content": "One?"}
        answer = {"role": "assistant", "content": "1"}
        rows = [{"chat": [user, user, answer]}, {"chat": [user, answer]}]
        result = forge_train.make_examples(rows, tokenizer, 4, "chat", "chat", None, None)
        self.assertEqual(result, ([[8, 3]], 1))
        self.assertEqual(tokenizer.apply_chat_template.call_count, 2)
        self.assertEqual(tokenizer.calls, [("encode", "rendered chat", False)])

    def test_an_encode_error_is_not_a_refused_row(self):
        tokenizer = Tokenizer({})
        tokenizer.encode = Mock(side_effect=ValueError("cannot encode"))
        with self.assertRaisesRegex(ValueError, "cannot encode"):
            forge_train.make_examples([{"q": "One?", "a": "1"}], tokenizer, 4, "pairs", None, "q", "a")

    def test_chat_and_pairs_need_a_template_even_before_the_first_row(self):
        for kind in ("chat", "pairs"):
            for template in (None, ""):
                with self.subTest(kind=kind, template=template):
                    tokenizer = Tokenizer({})
                    tokenizer.chat_template = template
                    with self.assertRaises(Exception) as caught:
                        forge_train.make_examples([], tokenizer, 4, kind, "chat", "q", "a")
                    error = caught.exception
                    self.assertIsInstance(error, forge_train.NoChatTemplateError)
                    self.assertEqual(forge_train.error_kind(error), "other")
                    self.assertEqual(forge_train.error_text(error), "The model has no chat template.")
                    self.assertEqual(tokenizer.calls, [])

    def test_a_tokenizer_can_lack_the_template_attribute(self):
        tokenizer = Tokenizer({})
        del tokenizer.chat_template
        with self.assertRaises(Exception) as caught:
            forge_train.make_examples([], tokenizer, 4, "chat", "chat", None, None)
        self.assertIsInstance(caught.exception, forge_train.NoChatTemplateError)

    def test_no_usable_rows_make_no_calls(self):
        tokenizer = Tokenizer({})
        rows = [{}, {"messages": []}, {"messages": [{"role": "assistant", "content": "1"}]}]
        result = forge_train.make_examples(rows, tokenizer, 3, "chat", "messages", None, None)
        self.assertEqual(result, ([], 3))
        self.assertEqual(tokenizer.calls, [])


class RunTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()
        self.model_dir = self.root / "my model"
        self.model_dir.mkdir()
        (self.model_dir / "config.json").write_text("{}", encoding="utf-8")
        (self.model_dir / "weights.safetensors").touch()
        self.data = self.root / "rows.jsonl"
        self.write_rows("1", "2", "3", "4")
        self.adapter = self.root / "run" / "adapter"

        previous = os.environ.get("HF_HUB_OFFLINE")
        if previous is None:
            self.addCleanup(os.environ.pop, "HF_HUB_OFFLINE", None)
        else:
            self.addCleanup(os.environ.__setitem__, "HF_HUB_OFFLINE", previous)
        os.environ["HF_HUB_OFFLINE"] = "0"

        self.out = Output()
        self.tokenizer = Tokenizer({str(i): [i] for i in range(1, 13)})
        self.model = object()
        self.optimizer = object()
        self.parts = Mock(spec=[
            "has_gpu", "read_parquet", "load", "train_example", "step", "gpu_mib", "save",
        ])
        self.parts.has_gpu.return_value = True
        self.parts.load.side_effect = self.load
        self.parts.train_example.side_effect = self.train_example
        self.parts.gpu_mib.return_value = 700
        self.parts.save.side_effect = self.save
        self.ticks = []
        self.now = 100

    def write_rows(self, *values):
        lines = [json.dumps({"text": value}) for value in values]
        self.data.write_text("\n".join(lines), encoding="utf-8")

    def argv(self, *, rows=4, passes=1, accumulate=2, steps=2):
        return [
            "--model", str(self.model_dir), "--data", str(self.data), "--out", str(self.adapter),
            "--kind", "text", "--column", "text", "--rows", str(rows), "--passes", str(passes),
            "--tokens", "3", "--accumulate", str(accumulate), "--rank", "8", "--rate", "2E-04",
            "--steps", str(steps),
        ]

    def load(self, folder, rank, rate, cpu):
        self.offline_at_load = os.environ.get("HF_HUB_OFFLINE")
        self.lines_at_load = len(self.out.flushes)
        self.now += 30
        return self.tokenizer, self.model, self.optimizer

    def train_example(self, model, ids, accumulate):
        self.now += ids[0] / 4
        return float(ids[0])

    def save(self, model, folder):
        self.lines_at_save = len(self.out.flushes)
        self.folder_ready = folder.is_dir()

    def clock(self):
        self.ticks.append((len(self.out.flushes), self.parts.train_example.call_count))
        return self.now

    def invoke(self, argv, expected_code):
        code = forge_train.main(argv, self.parts, self.out, self.clock)
        self.assertEqual(code, expected_code)
        lines = self.out.getvalue().splitlines()
        self.assertEqual(len(self.out.flushes), len(lines))
        return [json.loads(line) for line in lines]

    def check_error(self, argv, kind, *, at_save=False):
        events = self.invoke(argv, 1)
        self.assertEqual([e["event"] for e in events].count("error"), 1)
        self.assertEqual(events[-1]["event"], "error")
        self.assertEqual(events[-1]["kind"], kind)
        self.assertNotIn("done", [e["event"] for e in events])
        if not at_save:
            self.assertNotIn("save", [e.get("phase") for e in events])
            self.parts.save.assert_not_called()
            self.assertFalse(self.adapter.exists())
        return events

    def test_good_run_loads_trains_and_saves_in_order(self):
        self.parts.gpu_mib.side_effect = [700, 950]
        argv = self.argv()
        argv[argv.index("--out") + 1] = str(Path("run") / "adapter")
        with chdir(self.root):
            events = self.invoke(argv, 0)
        self.assertEqual(events, [
            {"forge": 1, "event": "phase", "phase": "load"},
            {"forge": 1, "event": "phase", "phase": "train"},
            {"forge": 1, "event": "step", "step": 1, "of": 2, "loss": 1.5,
             "gpuMiB": 700, "seconds": 0.8},
            {"forge": 1, "event": "step", "step": 2, "of": 2, "loss": 3.5,
             "gpuMiB": 950, "seconds": 1.8},
            {"forge": 1, "event": "phase", "phase": "save"},
            {"forge": 1, "event": "done", "adapter": str(self.adapter), "loss": 2.5},
        ])
        self.assertEqual(self.lines_at_load, 1)
        self.assertEqual(self.offline_at_load, "1")
        self.assertEqual(self.ticks, [(2, 0), (2, 2), (3, 4)])
        self.assertEqual(self.lines_at_save, 5)
        self.assertTrue(self.folder_ready)
        self.assertEqual(self.parts.mock_calls, [
            call.has_gpu(),
            call.load(self.model_dir, 8, 0.0002, False),
            call.train_example(self.model, [1], 2),
            call.train_example(self.model, [2], 2),
            call.step(self.optimizer),
            call.gpu_mib(),
            call.train_example(self.model, [3], 2),
            call.train_example(self.model, [4], 2),
            call.step(self.optimizer),
            call.gpu_mib(),
            call.save(self.model, self.adapter),
        ])

    def check_adapter_path(self, name, expected):
        argv = self.argv()
        argv[argv.index("--out") + 1] = str(name)
        with chdir(self.root):
            events = self.invoke(argv, 0)
        self.assertTrue(self.folder_ready)
        self.parts.save.assert_called_once_with(self.model, expected)
        self.assertEqual(events[-1]["event"], "done")
        self.assertEqual(events[-1]["adapter"], str(expected))

    def test_a_relative_output_gives_a_full_save_path(self):
        self.check_adapter_path(Path("run") / "adapter", self.adapter)

    def test_the_save_path_drops_parent_steps(self):
        self.check_adapter_path(self.root / "old" / ".." / "run" / "adapter", self.adapter)

    def test_the_save_path_keeps_a_directory_link(self):
        target = self.root / "target"
        target.mkdir()
        link = self.root / "link"
        try:
            link.symlink_to(target, target_is_directory=True)
        except (NotImplementedError, OSError) as error:
            self.skipTest(f"Cannot make a directory link: {error}")
        self.check_adapter_path(Path("link") / "adapter", link / "adapter")
        self.assertTrue((target / "adapter").is_dir())

    def test_the_largest_step_total_stays_a_whole_number(self):
        events = self.invoke(self.argv(steps=2147483647), 0)
        step = events[2]
        self.assertEqual((step["step"], step["of"]), (1, 2147483647))
        self.assertIs(type(step["step"]), int)
        self.assertIs(type(step["of"]), int)

    def test_a_step_total_over_the_limit_gives_no_event(self):
        err = io.StringIO()
        with redirect_stderr(err):
            events = self.invoke(self.argv(steps=2147483648), 2)
        self.assertEqual(events, [])
        self.assertTrue(err.getvalue())
        self.assertEqual(self.parts.mock_calls, [])

    def test_a_gpu_read_error_leaves_only_that_reading_out(self):
        self.parts.gpu_mib.side_effect = [RuntimeError("read failed"), 1.9]
        events = self.invoke(self.argv(), 0)
        steps = [e for e in events if e["event"] == "step"]
        self.assertEqual(len(steps), 2)
        self.assertNotIn("gpuMiB", steps[0])
        self.assertEqual(steps[1]["gpuMiB"], 1)
        self.parts.save.assert_called_once_with(self.model, self.adapter)
        self.assertEqual(events[-1]["event"], "done")

    def test_a_large_gpu_reading_keeps_both_steps_and_the_next_reading(self):
        self.parts.gpu_mib.side_effect = [9_223_372_036_854_775_808, 950]
        events = self.invoke(self.argv(), 0)
        self.assertEqual([e.get("phase", e["event"]) for e in events],
                         ["load", "train", "step", "step", "save", "done"])
        steps = events[2:4]
        self.assertEqual([(e["step"], e["of"], e["loss"]) for e in steps],
                         [(1, 2, 1.5), (2, 2, 3.5)])
        self.assertNotIn("gpuMiB", steps[0])
        self.assertEqual(steps[1]["gpuMiB"], 950)
        self.parts.save.assert_called_once_with(self.model, self.adapter)
        self.assertEqual(events[-1]["loss"], 2.5)

    def test_a_failed_gpu_number_conversion_does_not_stop_the_run(self):
        class BadReading(float):
            def __int__(self):
                raise RuntimeError("Cannot read the whole number.")

        self.parts.gpu_mib.return_value = BadReading(1.9)
        events = self.invoke(self.argv(steps=1), 0)
        self.assertEqual(events[2]["event"], "step")
        self.assertNotIn("gpuMiB", events[2])
        self.assertEqual(events[-1]["event"], "done")

    def test_a_bad_gpu_value_does_not_stop_the_run(self):
        self.parts.gpu_mib.side_effect = [None, -0.1, math.nan, 0]
        events = self.invoke(self.argv(accumulate=1, steps=4), 0)
        steps = [e for e in events if e["event"] == "step"]
        self.assertEqual(len(steps), 4)
        for step in steps[:3]:
            self.assertNotIn("gpuMiB", step)
        self.assertEqual(steps[3]["gpuMiB"], 0)
        self.assertEqual(events[-1]["event"], "done")

    def test_the_run_uses_float_loss_before_rounding_the_step(self):
        self.parts.train_example.side_effect = [Decimal("1.00005")] * 4
        events = self.invoke(self.argv(), 0)
        self.assertEqual([e["loss"] for e in events if e["event"] == "step"], [1.0001, 1.0001])
        self.assertEqual(events[-1]["loss"], 1.0001)

    def test_a_group_can_span_passes_and_the_last_two_examples_stay_out(self):
        self.write_rows("1", "2", "3", "4", "5", "6", "7")
        events = self.invoke(self.argv(rows=7, passes=2, accumulate=4, steps=3), 0)
        steps = [e for e in events if e["event"] == "step"]
        self.assertEqual([(e["step"], e["of"]) for e in steps], [(1, 3), (2, 3), (3, 3)])
        self.assertEqual([e["loss"] for e in steps], [2.5, 4.75, 3.5])
        self.assertEqual(self.parts.train_example.call_args_list, [
            call(self.model, [i], 4) for i in (1, 2, 3, 4, 5, 6, 7, 1, 2, 3, 4, 5)
        ])
        self.assertEqual(self.parts.step.call_count, 3)
        self.assertEqual(events[-1]["loss"], 3.5833)

    def test_two_short_passes_can_make_one_step(self):
        self.write_rows("1", "2")
        events = self.invoke(self.argv(rows=2, passes=2, accumulate=4, steps=1), 0)
        self.assertEqual(events[2]["loss"], 1.5)
        self.parts.step.assert_called_once_with(self.optimizer)
        self.assertEqual(events[-1]["event"], "done")

    def test_done_uses_the_last_ten_reported_losses(self):
        self.write_rows(*(str(i) for i in range(1, 13)))
        self.parts.train_example.side_effect = [80.0, 90.0] + [1.000049] * 6 + [1.000149] * 4
        events = self.invoke(self.argv(rows=12, accumulate=1, steps=12), 0)
        losses = [e["loss"] for e in events if e["event"] == "step"]
        self.assertEqual(losses, [80.0, 90.0] + [1.0] * 6 + [1.0001] * 4)
        self.assertEqual(events[-1]["loss"], 1.0)

    def test_extra_rows_cannot_raise_the_step_limit(self):
        events = self.invoke(self.argv(steps=1), 0)
        self.assertEqual([(e["step"], e["of"]) for e in events if e["event"] == "step"], [(1, 1)])
        self.assertEqual(self.parts.train_example.call_count, 2)
        self.parts.step.assert_called_once_with(self.optimizer)
        self.assertEqual(events[-1]["event"], "done")

    def test_bad_rows_reduce_steps_but_keep_the_given_total(self):
        self.write_rows("1", "", "3", "4", "5", "6")
        events = self.invoke(self.argv(), 0)
        self.assertEqual([(e["step"], e["of"]) for e in events if e["event"] == "step"], [(1, 2)])
        self.assertEqual(events[-1]["event"], "done")
        self.assertEqual(events[-1]["loss"], 2.0)
        self.assertEqual(self.parts.train_example.call_count, 2)

    def test_seven_usable_rows_out_of_eight_end_after_step_one_of_two(self):
        self.write_rows("1", "", "3", "4", "5", "6", "7", "8")
        events = self.invoke(self.argv(rows=8, accumulate=4, steps=2), 0)
        self.assertEqual([e.get("phase", e["event"]) for e in events],
                         ["load", "train", "step", "save", "done"])
        self.assertEqual((events[2]["step"], events[2]["of"]), (1, 2))
        self.assertEqual(self.parts.train_example.call_count, 4)
        self.parts.step.assert_called_once_with(self.optimizer)
        self.parts.save.assert_called_once_with(self.model, self.adapter)

    def test_parquet_uses_the_reader_after_load_with_the_requested_limit(self):
        self.data = self.root / "rows.parquet"
        self.data.touch()
        self.parts.read_parquet.return_value = [{"text": "1"}, {"text": "2"}]
        events = self.invoke(self.argv(rows=2, steps=1), 0)
        self.assertEqual(self.parts.mock_calls[1:3], [
            call.load(self.model_dir, 8, 0.0002, False),
            call.read_parquet(self.data, 2),
        ])
        self.assertEqual(events[-1]["event"], "done")

    def test_parquet_error_ends_the_run_after_load_without_saving(self):
        self.data = self.root / "rows.parquet"
        self.data.touch()
        reader = parquet_reader(parquet_batch({"text": "1"}, {"text": "2"}), ValueError("Bad batch."))
        factory = Mock(side_effect=[reader])
        self.parts.read_parquet.side_effect = lambda file, limit: forge_train.read_parquet_rows(
            file, limit, factory
        )
        events = self.check_error(self.argv(), "other")
        self.assertEqual(events, [
            {"forge": 1, "event": "phase", "phase": "load"},
            {"forge": 1, "event": "error", "kind": "other", "text": "ValueError: Bad batch."},
        ])
        self.assertEqual(self.parts.mock_calls, [
            call.has_gpu(), call.load(self.model_dir, 8, 0.0002, False), call.read_parquet(self.data, 4),
        ])
        factory.assert_called_once_with(self.data)
        self.assertEqual(reader.mock_calls, [call.iter_batches(batch_size=4), call.close()])

    def test_cpu_skips_gpu_queries_and_reports_zero(self):
        self.parts.has_gpu.return_value = False
        events = self.invoke(self.argv() + ["--cpu"], 0)
        self.parts.has_gpu.assert_not_called()
        self.parts.gpu_mib.assert_not_called()
        self.parts.load.assert_called_once_with(self.model_dir, 8, 0.0002, True)
        self.assertEqual([e["gpuMiB"] for e in events if e["event"] == "step"], [0, 0])

    def test_too_few_usable_rows_fail_before_train(self):
        self.write_rows("1", None, "", " ")
        events = self.check_error(self.argv(), "no-rows")
        self.assertEqual([e["event"] for e in events], ["phase", "error"])
        self.assertEqual(events[0]["phase"], "load")
        self.parts.train_example.assert_not_called()
        self.parts.step.assert_not_called()
        self.assertEqual(self.ticks, [])

    def test_no_usable_rows_fail_even_with_more_passes(self):
        self.write_rows("", None, 5, " ")
        self.check_error(self.argv(passes=3), "no-rows")
        self.parts.train_example.assert_not_called()

    def test_no_gpu_stops_before_the_model_check(self):
        self.parts.has_gpu.return_value = False
        self.model_dir = self.root / "absent"
        events = self.check_error(self.argv(), "no-gpu")
        self.assertEqual(len(events), 1)
        self.assertEqual(self.parts.mock_calls, [call.has_gpu()])

    def test_missing_model_folder_is_named_before_load(self):
        self.model_dir = self.root / "absent"
        events = self.check_error(self.argv(), "missing-file")
        self.assertIn("absent", events[-1]["text"])
        self.assertEqual(len(events), 1)
        self.parts.load.assert_not_called()

    def test_lone_surrogate_keeps_the_missing_model_error(self):
        self.model_dir = self.root / "missing\ud800"
        events = self.check_error(self.argv(), "missing-file")
        self.assertEqual(events[-1]["text"], f"Model folder not found: {self.root / 'missing'}\ufffd")

    def test_lone_surrogate_keeps_the_missing_data_error(self):
        self.data = self.root / "missing\udc00.parquet"
        events = self.check_error(self.argv(), "missing-file")
        expected = self.root / "missing\ufffd.parquet"
        self.assertEqual(events[-1]["text"], f"Data file or folder not found: {expected}")

    def test_lone_surrogate_keeps_the_gpu_memory_error(self):
        self.parts.load.side_effect = RuntimeError("CUDA out of memory \ud800")
        events = self.check_error(self.argv(), "gpu-memory")
        self.assertEqual(events[-1]["text"], "CUDA out of memory \ufffd")

    def test_only_the_done_line_replaces_the_surrogate_in_the_save_path(self):
        self.adapter = self.root / "run\ud800"
        self.parts.save.side_effect = None
        # Some file systems cannot store this name.
        with patch.object(Path, "mkdir", autospec=True) as mkdir:
            events = self.invoke(self.argv(), 0)
        mkdir.assert_called_once_with(self.adapter, parents=True, exist_ok=True)
        self.parts.save.assert_called_once_with(self.model, self.adapter)
        self.assertEqual(events[-1]["event"], "done")
        self.assertEqual(events[-1]["adapter"], str(self.root / "run\ufffd"))

    def test_config_must_be_a_file(self):
        self.model_dir = self.root / "no config"
        self.model_dir.mkdir()
        (self.model_dir / "weights.safetensors").touch()
        (self.model_dir / "config.json").mkdir()
        events = self.check_error(self.argv(), "missing-file")
        self.assertIn("config.json", events[-1]["text"])
        self.assertEqual(len(events), 1)
        self.parts.load.assert_not_called()

    def test_model_needs_at_least_one_safetensors_file(self):
        self.model_dir = self.root / "no weights"
        self.model_dir.mkdir()
        (self.model_dir / "config.json").touch()
        (self.model_dir / "weights.safetensors").mkdir()
        events = self.check_error(self.argv(), "missing-file")
        self.assertIn(".safetensors", events[-1]["text"])
        self.assertEqual(len(events), 1)
        self.parts.load.assert_not_called()

    def test_load_can_report_another_missing_file(self):
        self.parts.load.side_effect = FileNotFoundError("tokenizer.json")
        events = self.check_error(self.argv(), "missing-file")
        self.assertEqual(events[0]["phase"], "load")
        self.assertIn("tokenizer.json", events[-1]["text"])
        self.parts.train_example.assert_not_called()

    def test_data_is_checked_after_the_model_load(self):
        self.data = self.root / "missing.jsonl"
        self.check_error(self.argv(), "missing-file")
        self.parts.load.assert_called_once()
        self.parts.train_example.assert_not_called()

    def test_missing_template_keeps_its_own_message(self):
        self.tokenizer.chat_template = None
        argv = self.argv()
        argv[argv.index("--kind") + 1] = "chat"
        events = self.check_error(argv, "other")
        self.assertEqual(events[-1]["text"], "The model has no chat template.")
        self.parts.train_example.assert_not_called()

    def test_valid_chat_without_a_template_gives_the_exact_error_line(self):
        row = {"messages": [
            {"role": "user", "content": "hi"},
            {"role": "assistant", "content": "ok"},
        ]}
        self.data.write_text((json.dumps(row) + "\n") * 4, encoding="utf-8")
        self.tokenizer.chat_template = None
        argv = self.argv()
        argv[argv.index("--kind") + 1] = "chat"
        argv[argv.index("--column") + 1] = "messages"
        events = self.check_error(argv, "other")
        self.assertEqual(events, [
            {"forge": 1, "event": "phase", "phase": "load"},
            {"forge": 1, "event": "error", "kind": "other", "text": "The model has no chat template."},
        ])

    def test_quick_try_trains_four_chats_with_parts_and_text_values(self):
        row = {"text": "hi", "messages": [
            {"role": "user", "content": [{"type": "text", "text": "hi"}],
             "from": "human", "value": "hi"},
            {"role": "assistant", "content": [{"type": "text", "text": "ok"}],
             "from": "gpt", "value": "ok"},
        ]}
        self.data.write_text((json.dumps(row) + "\n") * 4, encoding="utf-8")
        self.tokenizer.ids = {"rendered chat": [6]}
        argv = with_column("chat", "messages")
        argv[:6] = self.argv()[:6]
        argv[-1] = "1"
        events = self.invoke(argv, 0)
        self.assertEqual(self.parts.train_example.call_args_list, [call(self.model, [6], 4)] * 4)
        self.parts.step.assert_called_once_with(self.optimizer)
        self.parts.save.assert_called_once_with(self.model, self.adapter)
        self.assertEqual(events[-1]["event"], "done")

    def test_a_pair_reaches_training_through_the_template(self):
        self.data.write_text('{"ask":"One?", "reply":"1"}\n', encoding="utf-8")
        self.tokenizer.ids = {"rendered chat": [6, 7, 8, 9]}
        argv = self.argv(rows=1, accumulate=1, steps=1)
        argv[argv.index("--kind"):argv.index("--rows")] = [
            "--kind", "pairs", "--ask", "ask", "--answer", "reply",
        ]
        self.invoke(argv, 0)
        self.parts.train_example.assert_called_once_with(self.model, [6, 7, 8], 1)

    def test_out_of_memory_type_stops_at_the_example(self):
        self.parts.train_example.side_effect = OutOfMemoryError("full")
        self.check_error(self.argv(), "gpu-memory")
        self.parts.train_example.assert_called_once()
        self.parts.step.assert_not_called()

    def test_out_of_memory_message_stops_at_the_example(self):
        self.parts.train_example.side_effect = RuntimeError("CUDA out of memory")
        self.check_error(self.argv(), "gpu-memory")
        self.parts.step.assert_not_called()

    def test_a_step_error_ends_the_run_without_a_step_line(self):
        self.parts.step.side_effect = RuntimeError("step failed")
        events = self.check_error(self.argv(), "other")
        self.assertEqual(events[-1]["text"], "RuntimeError: step failed")
        self.assertNotIn("step", [e["event"] for e in events])
        self.parts.step.assert_called_once()

    def test_a_bad_loss_in_step_two_stops_before_its_update(self):
        self.parts.train_example.side_effect = [1.0, math.nan, 3.0, 4.0]
        events = self.check_error(self.argv(accumulate=1, steps=4), "other")
        self.assertEqual(events[-1]["text"], "The loss is not a number.")
        self.assertEqual([e["step"] for e in events if e["event"] == "step"], [1])
        self.assertEqual(self.parts.train_example.call_count, 2)
        self.parts.step.assert_called_once_with(self.optimizer)

    def test_a_full_disk_during_save_gives_one_last_error(self):
        self.parts.save.side_effect = OSError(28, "full")
        events = self.check_error(self.argv(), "disk", at_save=True)
        self.assertEqual(events[-2]["phase"], "save")
        self.parts.save.assert_called_once_with(self.model, self.adapter)

    def test_run_leaves_the_error_line_to_main(self):
        self.parts.has_gpu.side_effect = ValueError("bad check")
        args = forge_train.read_arguments(self.argv())
        with self.assertRaisesRegex(ValueError, "bad check"):
            forge_train.run(args, self.parts, self.out, self.clock)
        self.assertEqual(self.out.getvalue(), "")
        self.parts.load.assert_not_called()

    def test_bad_arguments_return_two_without_starting_a_run(self):
        err = io.StringIO()
        with redirect_stderr(err):
            events = self.invoke(self.argv(steps=0), 2)
        self.assertEqual(events, [])
        self.assertTrue(err.getvalue())
        self.assertEqual(self.parts.mock_calls, [])
        self.assertEqual(self.ticks, [])
        self.assertEqual(os.environ["HF_HUB_OFFLINE"], "0")


class RecordedLoss:
    def __init__(self, value, calls):
        self.value = value
        self.calls = calls

    def detach(self):
        scalar = self.calls.detach(self.value)
        scalar.item.side_effect = [self.value]
        return scalar

    def __truediv__(self, count):
        self.calls.divide(self.value, count)
        return RecordedLoss(self.value / count, self.calls)

    def backward(self):
        self.calls.backward(self.value)


class TorchPartsTests(unittest.TestCase):
    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.folder = root / "model"
        self.folder.mkdir()
        (self.folder / "config.json").touch()
        (self.folder / "weights.safetensors").touch()
        self.data = root / "data.jsonl"
        self.adapter = root / "adapter"
        self.write_text("a", "b", "c", "d", "e", " ")
        self.columns = ["--kind", "text", "--column", "text"]
        self.tokenizer = Tokenizer({
            "a": [11, 12], "b": [13, 14, 15], "c": [0, 16], "d": [17, 0, 18], "e": [19, 20],
        })

        self.calls = Mock()
        self.calls.torch = Mock(spec_set=["cuda", "tensor", "long"])
        self.calls.torch.cuda = Mock(spec_set=["is_available", "max_memory_reserved"])
        self.calls.torch.cuda.is_available.return_value = True
        self.calls.torch.cuda.max_memory_reserved.side_effect = [7 * 1024**2 - 1, 9 * 1024**2 + 1]
        self.calls.torch.long = object()
        self.tensors = [object() for _ in range(6)]
        self.calls.torch.tensor.side_effect = self.tensors
        self.calls.model = Mock(spec_set=["get_input_embeddings"])
        self.device = Mock(name="cuda:3", spec_set=[])
        self.calls.model.get_input_embeddings.return_value.weight.device = self.device
        self.calls.loss = Mock(spec_set=["detach", "divide", "backward"])
        self.calls.loss.detach.return_value = Mock(spec_set=["item"])
        self.calls.optimizer = Mock(spec_set=["step", "zero_grad"])
        self.calls.clock.side_effect = [10, 11.5, 14, 17]
        self.calls.load.return_value = self.tokenizer, self.calls.model, self.calls.optimizer
        self.open_parquet = Mock(side_effect=AssertionError("Unexpected Parquet file."))
        self.parts = forge_train.TorchParts(self.calls.torch, self.open_parquet)
        self.parts.load = self.calls.load
        self.parts.save = self.calls.save
        self.maxDiff = None

    def write_text(self, *values):
        lines = [json.dumps({"text": value}) for value in values]
        self.data.write_text("\n".join(lines), encoding="utf-8")

    def losses(self, *values):
        self.calls.model.side_effect = [
            Mock(spec_set=["loss"], loss=RecordedLoss(value, self.calls.loss)) for value in values
        ]

    def invoke(self, *, rows=1, passes=1, tokens=8, accumulate=1, steps=1, cpu=False, code=0):
        argv = [
            "--model", str(self.folder), "--data", str(self.data), "--out", str(self.adapter),
            *self.columns, "--rows", str(rows), "--passes", str(passes), "--tokens", str(tokens),
            "--accumulate", str(accumulate), "--rank", "8", "--rate", "0.0002", "--steps", str(steps),
        ]
        if cpu:
            argv.append("--cpu")
        self.out = Output()
        with patch.dict(os.environ, {"HF_HUB_OFFLINE": "0"}):
            result = forge_train.main(argv, self.parts, self.out, self.calls.clock)
        lines = self.out.getvalue().splitlines()
        self.assertEqual(result, code, lines)
        self.assertEqual(len(self.out.flushes), len(lines))
        if code == 1:
            self.calls.save.assert_not_called()
            self.assertFalse(self.adapter.exists())
        return [json.loads(line) for line in lines]

    def example_calls(self, index, ids, value, count):
        tensor = self.tensors[index]
        return [
            call.model.get_input_embeddings(),
            call.torch.tensor([ids], dtype=self.calls.torch.long, device=self.device),
            call.model(input_ids=tensor, labels=tensor),
            call.loss.detach(value), call.loss.detach().item(),
            call.loss.divide(value, count), call.loss.backward(value / count),
        ]

    def test_two_updates_keep_the_original_means_and_leave_the_tail_out(self):
        self.losses(1.25, 2.75, 3.125, 6.625)
        events = self.invoke(rows=6, accumulate=2, steps=3)
        self.assertEqual(self.out.getvalue().splitlines()[2:4], [
            '{"forge": 1, "event": "step", "step": 1, "of": 3, "loss": 2.0, "gpuMiB": 6, "seconds": 1.5}',
            '{"forge": 1, "event": "step", "step": 2, "of": 3, "loss": 4.875, "gpuMiB": 9, "seconds": 2.5}',
        ])
        self.assertEqual([e.get("phase", e["event"]) for e in events],
                         ["load", "train", "step", "step", "save", "done"])
        self.assertEqual(events[-1], {
            "forge": 1, "event": "done", "adapter": str(self.adapter), "loss": 3.4375,
        })
        self.assertEqual(self.tokenizer.calls, [("encode", x, True) for x in "abcde"])
        update = [
            call.optimizer.step(), call.optimizer.zero_grad(set_to_none=True),
            call.clock(), call.torch.cuda.max_memory_reserved(0),
        ]
        self.assertEqual(self.calls.mock_calls, [
            call.torch.cuda.is_available(), call.load(self.folder, 8, 0.0002, False), call.clock(),
            *self.example_calls(0, [11, 12], 1.25, 2),
            *self.example_calls(1, [13, 14, 15], 2.75, 2),
            *update,
            *self.example_calls(2, [0, 16], 3.125, 2),
            *self.example_calls(3, [17, 0, 18], 6.625, 2),
            *update,
            call.save(self.calls.model, self.adapter),
        ])

    def test_only_backward_uses_the_divided_loss(self):
        self.losses(1.234567)
        result = self.parts.train_example(self.calls.model, [31, 32], 4)
        self.assertEqual(result, 1.234567)
        self.calls.loss.backward.assert_called_once_with(1.234567 / 4)
        self.assertEqual(self.calls.mock_calls, self.example_calls(0, [31, 32], 1.234567, 4))

    def test_cpu_uses_the_embedding_device_and_skips_both_gpu_queries(self):
        self.device = Mock(name="cpu", spec_set=[])
        self.calls.model.get_input_embeddings.return_value.weight.device = self.device
        self.losses(0.375)
        events = self.invoke(cpu=True)
        self.assertEqual(events[2], {
            "forge": 1, "event": "step", "step": 1, "of": 1, "loss": 0.375,
            "gpuMiB": 0, "seconds": 1.5,
        })
        self.assertEqual(self.calls.mock_calls, [
            call.load(self.folder, 8, 0.0002, True), call.clock(),
            *self.example_calls(0, [11, 12], 0.375, 1),
            call.optimizer.step(), call.optimizer.zero_grad(set_to_none=True), call.clock(),
            call.save(self.calls.model, self.adapter),
        ])

    def test_no_cuda_does_not_fall_back_to_cpu(self):
        self.calls.torch.cuda.is_available.return_value = False
        self.assertEqual(self.invoke(code=1), [
            {"forge": 1, "event": "error", "kind": "no-gpu", "text": "No CUDA GPU was found."},
        ])
        self.assertEqual(self.calls.mock_calls, [call.torch.cuda.is_available()])

    def test_parquet_passes_the_remaining_limit_to_the_single_file_reader(self):
        path = Path("two words") / "rows.parquet"
        reader = parquet_reader(parquet_batch({"n": 1}, {"n": 2}))
        self.open_parquet.side_effect = [reader]
        with patch.object(forge_train, "read_parquet_rows", wraps=forge_train.read_parquet_rows) as read:
            self.assertEqual(self.parts.read_parquet(path, 2), [{"n": 1}, {"n": 2}])
        read.assert_called_once_with(path, 2, self.open_parquet)
        self.open_parquet.assert_called_once_with(path)
        self.assertEqual(reader.mock_calls, [call.iter_batches(batch_size=2), call.close()])
        self.assertEqual(self.calls.mock_calls, [])

    def test_peak_is_whole_mib_on_device_zero_without_rounding_or_reset(self):
        self.calls.torch.cuda.max_memory_reserved.side_effect = [1024**2 - 1, 2**60 + 1024**2 - 1]
        first = self.parts.gpu_mib()
        self.assertIs(type(first), int)
        self.assertEqual(first, 0)
        self.assertEqual(self.parts.gpu_mib(), 2**40)
        self.assertEqual(self.calls.torch.cuda.mock_calls, [call.max_memory_reserved(0)] * 2)

    def test_failed_peak_omits_one_reading_and_keeps_the_next_step(self):
        self.calls.torch.cuda.max_memory_reserved.side_effect = [RuntimeError("No peak."), 3 * 1024**2]
        self.losses(2.0, 3.0)
        events = self.invoke(rows=2, steps=2)
        self.assertEqual(events[2:4], [
            {"forge": 1, "event": "step", "step": 1, "of": 2, "loss": 2.0, "seconds": 1.5},
            {"forge": 1, "event": "step", "step": 2, "of": 2, "loss": 3.0,
             "gpuMiB": 3, "seconds": 2.5},
        ])
        self.assertEqual(self.calls.torch.cuda.max_memory_reserved.call_args_list, [call(0), call(0)])
        self.assertEqual(events[-1]["event"], "done")

    def test_invalid_peaks_do_not_turn_into_zero(self):
        self.calls.torch.cuda.max_memory_reserved.side_effect = [False, -1]
        self.losses(2.0, 3.0)
        events = self.invoke(rows=2, steps=2)
        self.assertEqual([e["step"] for e in events if e["event"] == "step"], [1, 2])
        for step in events[2:4]:
            self.assertNotIn("gpuMiB", step)

    def test_forward_preserves_the_exception_without_a_retry(self):
        error = RuntimeError("Forward failed.")
        self.calls.model.side_effect = error
        with self.assertRaises(RuntimeError) as raised:
            self.parts.train_example(self.calls.model, [41, 42], 2)
        self.assertIs(raised.exception, error)
        self.assertEqual(self.calls.mock_calls, self.example_calls(0, [41, 42], 1.0, 2)[:3])

    def check_training_error(self, text):
        self.assertEqual(self.invoke(code=1), [
            {"forge": 1, "event": "phase", "phase": "load"},
            {"forge": 1, "event": "phase", "phase": "train"},
            {"forge": 1, "event": "error", "kind": "other", "text": text},
        ])
        self.calls.model.assert_called_once()
        self.calls.torch.cuda.max_memory_reserved.assert_not_called()

    def test_nonfinite_loss_stops_before_backward_or_update(self):
        self.losses(math.nan)
        self.check_training_error("The loss is not a number.")
        self.calls.loss.detach.return_value.item.assert_called_once_with()
        self.calls.loss.divide.assert_not_called()
        self.calls.loss.backward.assert_not_called()
        self.assertEqual(self.calls.optimizer.mock_calls, [])

    def test_infinite_losses_return_to_the_loop_without_backward(self):
        self.losses(math.inf, -math.inf)
        for value in (math.inf, -math.inf):
            self.assertEqual(self.parts.train_example(self.calls.model, [41, 42], 2), value)
        self.assertEqual(self.calls.model.call_count, 2)
        self.calls.loss.backward.assert_not_called()

    def test_failed_backward_stops_before_the_optimizer(self):
        self.losses(3.5)
        self.calls.loss.backward.side_effect = RuntimeError("Backward failed.")
        self.check_training_error("RuntimeError: Backward failed.")
        self.calls.loss.backward.assert_called_once_with(3.5)
        self.assertEqual(self.calls.optimizer.mock_calls, [])

    def test_failed_step_does_not_clear_gradients_or_save(self):
        self.losses(3.5)
        self.calls.optimizer.step.side_effect = RuntimeError("Update failed.")
        self.check_training_error("RuntimeError: Update failed.")
        self.calls.loss.backward.assert_called_once_with(3.5)
        self.assertEqual(self.calls.optimizer.mock_calls, [call.step()])

    def test_short_text_stays_out_of_a_group_across_two_passes(self):
        self.write_text("empty", "a", "one", "b", "c")
        self.tokenizer.ids.update({"empty": [], "one": [99]})
        self.losses(1.5, 3.75, 2.25, 4.5, 6.0, 7.5)
        events = self.invoke(rows=4, passes=2, accumulate=3, steps=2)
        self.assertEqual(self.tokenizer.calls, [
            ("encode", x, True) for x in ("empty", "a", "one", "b")
        ])
        self.assertEqual([c.args[0] for c in self.calls.torch.tensor.call_args_list], [
            [[11, 12]], [[13, 14, 15]], [[11, 12]],
        ])
        self.assertEqual(self.calls.mock_calls, [
            call.torch.cuda.is_available(), call.load(self.folder, 8, 0.0002, False), call.clock(),
            *self.example_calls(0, [11, 12], 1.5, 3),
            *self.example_calls(1, [13, 14, 15], 3.75, 3),
            *self.example_calls(2, [11, 12], 2.25, 3),
            call.optimizer.step(), call.optimizer.zero_grad(set_to_none=True),
            call.clock(), call.torch.cuda.max_memory_reserved(0),
            call.save(self.calls.model, self.adapter),
        ])
        self.assertEqual(events, [
            {"forge": 1, "event": "phase", "phase": "load"},
            {"forge": 1, "event": "phase", "phase": "train"},
            {"forge": 1, "event": "step", "step": 1, "of": 2, "loss": 2.5,
             "gpuMiB": 6, "seconds": 1.5},
            {"forge": 1, "event": "phase", "phase": "save"},
            {"forge": 1, "event": "done", "adapter": str(self.adapter), "loss": 2.5},
        ])

    def test_pairs_skip_one_token_and_train_on_the_cut_to_two(self):
        self.columns = ["--kind", "pairs", "--ask", "q", "--answer", "a"]
        self.data.write_text('{"q":"One?", "a":"1"}\n{"q":"Two?", "a":"2"}\n', encoding="utf-8")
        self.tokenizer.ids = {"first chat": [99], "next chat": [7, 8, 9, 10]}
        self.tokenizer.apply_chat_template = Mock(side_effect=["first chat", "next chat"])
        self.losses(3.5, 5.0)
        events = self.invoke(rows=2, tokens=2, steps=2)
        self.assertEqual(self.tokenizer.apply_chat_template.call_args_list, [
            call([{"role": "user", "content": q}, {"role": "assistant", "content": a}],
                 tokenize=False, add_generation_prompt=False)
            for q, a in (("One?", "1"), ("Two?", "2"))
        ])
        self.assertEqual(self.tokenizer.calls, [
            ("encode", "first chat", False), ("encode", "next chat", False),
        ])
        self.calls.torch.tensor.assert_called_once_with(
            [[7, 8]], dtype=self.calls.torch.long, device=self.device
        )
        self.calls.loss.backward.assert_called_once_with(3.5)
        self.calls.optimizer.step.assert_called_once_with()
        self.assertEqual((events[2]["step"], events[2]["of"], events[2]["loss"]), (1, 2, 3.5))
        self.assertEqual((events[-1]["event"], events[-1]["loss"]), ("done", 3.5))

    def check_no_group(self, **recipe):
        self.losses(1.25, 2.75)
        self.assertEqual(self.invoke(code=1, **recipe), [
            {"forge": 1, "event": "phase", "phase": "load"},
            {"forge": 1, "event": "error", "kind": "no-rows",
             "text": "There are too few usable rows for one step."},
        ])
        self.assertEqual(self.calls.mock_calls, [
            call.torch.cuda.is_available(), call.load(self.folder, 8, 0.0002, False),
        ])

    def test_cut_to_one_leaves_no_next_token(self):
        self.check_no_group(tokens=1)
        self.assertEqual(self.tokenizer.calls, [("encode", "a", True)])

    def test_empty_encoding_has_no_target(self):
        self.tokenizer.ids["a"] = []
        self.check_no_group()
        self.assertEqual(self.tokenizer.calls, [("encode", "a", True)])

    def test_one_token_counts_toward_the_row_limit_without_filling_the_group(self):
        self.tokenizer.ids["a"] = [99]
        self.check_no_group(rows=2, accumulate=2)
        self.assertEqual(self.tokenizer.calls, [("encode", "a", True), ("encode", "b", True)])


class AdapterTests(unittest.TestCase):
    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        source = root / "caf\u00e9 model"
        source.mkdir()
        # Resolving the path would change the spelling given to the loaders.
        self.folder = source / ".." / source.name
        (source / "config.json").touch()
        (source / "weights.safetensors").touch()
        self.data = root / "rows.jsonl"
        self.data.write_text('{"text":"first row"}\n', encoding="utf-8")
        self.adapter = root / "my adapter"
        self.tokenizer = Tokenizer({"first row": [11, 12, 13]})
        self.device = Mock(spec_set=["type", "index"], type="cuda", index=0)
        self.base = Mock(name="base", spec_set=[
            "config", "is_loaded_in_4bit", "get_input_embeddings", "parameters", "save_pretrained",
        ])
        self.base.config = Mock(spec_set=["use_cache"], use_cache=True)
        self.base.is_loaded_in_4bit = True
        self.base.get_input_embeddings.return_value.weight.device = self.device
        self.prepared = Mock(name="prepared", spec_set=["config", "parameters", "save_pretrained"])
        self.wrapped = Mock(name="wrapped", spec_set=[
            "config", "train", "parameters", "get_input_embeddings", "save_pretrained", "base_model",
        ])
        self.prepared.config = self.wrapped.config = self.base.config
        self.wrapped.base_model = self.base
        self.wrapped.get_input_embeddings.return_value.weight.device = self.device
        self.wrapped.train.return_value = self.wrapped
        self.loss = Mock(spec_set=["detach", "divide", "backward"])
        self.wrapped.return_value = Mock(spec_set=["loss"], loss=RecordedLoss(2.5, self.loss))
        self.frozen = Mock(name="frozen", spec_set=["requires_grad"], requires_grad=False)
        self.first = Mock(name="first", spec_set=["requires_grad"], requires_grad=True)
        self.last = Mock(name="last", spec_set=["requires_grad"], requires_grad=True)
        self.base.parameters.return_value = [self.frozen]
        self.prepared.parameters.return_value = [self.frozen]
        self.wrapped.parameters.return_value = iter([self.first, self.frozen, self.last])

        self.torch = Mock(spec_set=["long", "float32", "bfloat16", "tensor", "cuda", "optim"])
        self.torch.cuda = Mock(spec_set=["is_available", "is_bf16_supported", "max_memory_reserved"])
        self.torch.cuda.is_available.return_value = True
        self.torch.cuda.is_bf16_supported.return_value = True
        self.torch.cuda.max_memory_reserved.return_value = 3 * 1024**2
        self.torch.optim = Mock(spec_set=["AdamW"])
        self.optimizer = Mock(name="optimizer", spec_set=["step", "zero_grad"])
        self.torch.optim.AdamW.return_value = self.optimizer
        self.transformers = Mock(spec_set=["AutoTokenizer", "AutoModelForCausalLM", "BitsAndBytesConfig"])
        self.transformers.AutoTokenizer = Mock(spec_set=["from_pretrained"])
        self.transformers.AutoModelForCausalLM = Mock(spec_set=["from_pretrained"])
        self.load_tokenizer = self.transformers.AutoTokenizer.from_pretrained
        self.load_model = self.transformers.AutoModelForCausalLM.from_pretrained
        self.load_tokenizer.return_value = self.tokenizer
        self.load_model.return_value = self.base
        self.peft = Mock(spec_set=["prepare_model_for_kbit_training", "LoraConfig", "get_peft_model"])
        self.peft.prepare_model_for_kbit_training.side_effect = self.prepare
        self.peft.get_peft_model.return_value = self.wrapped
        no_parquet = Mock(side_effect=AssertionError("Unexpected Parquet file."))
        self.parts = forge_train.TorchParts(
            self.torch, no_parquet, transformers=self.transformers, peft=self.peft
        )

    def prepare(self, model):
        self.assertIs(model, self.base)
        self.assertIs(model.config.use_cache, False)
        return self.prepared

    def cpu_base(self):
        self.device.type, self.device.index = "cpu", None
        del self.base.is_loaded_in_4bit

    def invoke(self, code, *, cpu=False):
        argv = [
            "--model", str(self.folder), "--data", str(self.data), "--out", str(self.adapter),
            "--kind", "text", "--column", "text", "--rows", "1", "--passes", "1",
            "--tokens", "2", "--accumulate", "1", "--rank", "8", "--rate", "2E-04", "--steps", "1",
        ]
        if cpu:
            argv.append("--cpu")
        self.out = Output()
        with patch.dict(os.environ, {"HF_HUB_OFFLINE": "0"}):
            result = forge_train.main(argv, self.parts, self.out, Mock(side_effect=[5, 6]))
        lines = self.out.getvalue().splitlines()
        self.assertEqual(result, code, lines)
        self.assertEqual(len(self.out.flushes), len(lines))
        return [json.loads(line) for line in lines]

    def check_load(self, rank, rate, dtype, *, cpu=False):
        local = dict(local_files_only=True, trust_remote_code=False, token=False)
        self.load_tokenizer.assert_called_once_with(self.folder, **local)
        options = dict(**local, use_safetensors=True, dtype=dtype)
        quantize = self.transformers.BitsAndBytesConfig
        if cpu:
            self.assertEqual(self.torch.cuda.mock_calls, [])
            quantize.assert_not_called()
            self.peft.prepare_model_for_kbit_training.assert_not_called()
        else:
            self.torch.cuda.is_bf16_supported.assert_called_once_with(including_emulation=False)
            quantize.assert_called_once_with(
                load_in_4bit=True, bnb_4bit_quant_type="nf4", bnb_4bit_compute_dtype=dtype
            )
            options.update(device_map={"": 0}, quantization_config=quantize.return_value)
            self.peft.prepare_model_for_kbit_training.assert_called_once_with(self.base)
        self.load_model.assert_called_once_with(self.folder, **options)
        self.base.get_input_embeddings.assert_called_once_with()
        self.assertIs(self.base.config.use_cache, False)
        self.peft.LoraConfig.assert_called_once_with(
            r=rank, lora_alpha=2 * rank, target_modules="all-linear", task_type="CAUSAL_LM",
            bias="none", lora_dropout=0.0,
        )
        self.peft.get_peft_model.assert_called_once_with(
            self.base if cpu else self.prepared, self.peft.LoraConfig.return_value
        )
        self.wrapped.train.assert_called_once_with()
        self.base.parameters.assert_not_called()
        self.prepared.parameters.assert_not_called()
        self.wrapped.parameters.assert_called_once_with()
        self.torch.optim.AdamW.assert_called_once_with([self.first, self.last], lr=rate)

    def check_return(self, result):
        tokenizer, model, optimizer = result
        self.assertIs(tokenizer, self.tokenizer)
        self.assertIs(model, self.wrapped)
        self.assertIs(optimizer, self.optimizer)

    def test_cpu_loads_float32_without_quantization_or_cuda(self):
        self.cpu_base()
        result = self.parts.load(self.folder, 4, 0.0003, True)
        self.check_load(4, 0.0003, self.torch.float32, cpu=True)
        self.check_return(result)

    def test_gpu_without_native_bf16_keeps_nf4_and_computes_in_float32(self):
        self.torch.cuda.is_bf16_supported.return_value = False
        result = self.parts.load(self.folder, 16, 0.0001, False)
        self.check_load(16, 0.0001, self.torch.float32)
        self.check_return(result)

    def test_main_trains_the_prepared_adapter_with_native_bf16(self):
        def tokenizer(folder, **options):
            self.assertEqual(os.environ["HF_HUB_OFFLINE"], "1")
            self.assertEqual(len(self.out.flushes), 1)
            return self.tokenizer

        self.load_tokenizer.side_effect = tokenizer
        self.parts.save = Mock()
        events = self.invoke(0)
        self.check_load(8, 0.0002, self.torch.bfloat16)
        self.assertEqual(self.tokenizer.calls, [("encode", "first row", True)])
        self.torch.tensor.assert_called_once_with([[11, 12]], dtype=self.torch.long, device=self.device)
        tokens = self.torch.tensor.return_value
        self.wrapped.assert_called_once_with(input_ids=tokens, labels=tokens)
        self.loss.backward.assert_called_once_with(2.5)
        self.assertEqual(self.optimizer.mock_calls, [call.step(), call.zero_grad(set_to_none=True)])
        self.parts.save.assert_called_once_with(self.wrapped, self.adapter)
        self.assertEqual([e.get("phase", e["event"]) for e in events],
                         ["load", "train", "step", "save", "done"])
        self.assertEqual(events[2], {
            "forge": 1, "event": "step", "step": 1, "of": 1, "loss": 2.5,
            "gpuMiB": 3, "seconds": 1.0,
        })

    def check_load_error(self, text, kind="other", *, cpu=False, before_wrap=True):
        self.parts.save = Mock()
        expected = [{"forge": 1, "event": "error", "kind": kind, "text": text}]
        if kind != "no-gpu":
            expected.insert(0, {"forge": 1, "event": "phase", "phase": "load"})
        self.assertEqual(self.invoke(1, cpu=cpu), expected)
        self.assertLessEqual(self.load_tokenizer.call_count, 1)
        self.assertLessEqual(self.load_model.call_count, 1)
        if cpu:
            self.assertEqual(self.torch.cuda.mock_calls, [])
        if before_wrap:
            self.assertEqual(self.peft.mock_calls, [])
        self.torch.optim.AdamW.assert_not_called()
        self.assertEqual(self.tokenizer.calls, [])
        self.wrapped.assert_not_called()
        self.parts.save.assert_not_called()
        self.assertFalse(self.adapter.exists())

    def test_no_gpu_stops_before_either_loader(self):
        self.torch.cuda.is_available.return_value = False
        self.check_load_error("No CUDA GPU was found.", "no-gpu")
        self.assertEqual(self.torch.cuda.mock_calls, [call.is_available()])
        self.assertEqual(self.transformers.mock_calls, [])

    def test_gpu_rejects_a_base_on_cpu(self):
        self.device.type, self.device.index = "cpu", None
        self.check_load_error("RuntimeError: The model must be on CUDA device 0.")

    def test_gpu_rejects_a_different_cuda_index(self):
        self.device.index = 1
        self.check_load_error("RuntimeError: The model must be on CUDA device 0.")

    def test_gpu_requires_the_four_bit_flag(self):
        del self.base.is_loaded_in_4bit
        self.check_load_error("RuntimeError: The model did not load in 4 bits.")

    def test_gpu_rejects_a_false_four_bit_flag(self):
        self.base.is_loaded_in_4bit = False
        self.check_load_error("RuntimeError: The model did not load in 4 bits.")

    def test_cpu_rejects_a_base_on_cuda(self):
        self.base.is_loaded_in_4bit = False
        self.check_load_error("RuntimeError: The CPU run needs a CPU model without 4-bit weights.",
                              cpu=True)

    def test_cpu_rejects_four_bit_weights(self):
        self.device.type, self.device.index = "cpu", None
        self.check_load_error("RuntimeError: The CPU run needs a CPU model without 4-bit weights.",
                              cpu=True)

    def test_missing_tokenizer_stops_before_the_model(self):
        self.load_tokenizer.side_effect = FileNotFoundError("Missing tokenizer.")
        self.check_load_error("Missing tokenizer.", "missing-file")
        self.load_tokenizer.assert_called_once_with(
            self.folder, local_files_only=True, trust_remote_code=False, token=False
        )
        self.load_model.assert_not_called()

    def test_missing_weight_shard_has_no_retry(self):
        self.load_model.side_effect = FileNotFoundError("Missing shard.")
        self.check_load_error("Missing shard.", "missing-file")
        self.load_model.assert_called_once()
        self.assertIs(self.load_model.call_args.kwargs["local_files_only"], True)
        self.assertIs(self.load_model.call_args.kwargs["use_safetensors"], True)

    def test_load_out_of_memory_has_no_precision_retry(self):
        self.load_model.side_effect = OutOfMemoryError("No space for weights.")
        self.check_load_error("No space for weights.", "gpu-memory")
        self.load_model.assert_called_once()
        self.assertIs(self.load_model.call_args.kwargs["dtype"], self.torch.bfloat16)

    def test_untrainable_adapter_stops_before_adamw(self):
        self.wrapped.parameters.return_value = iter([self.frozen])
        self.check_load_error("RuntimeError: The adapter has no trainable parameters.",
                              before_wrap=False)
        self.wrapped.parameters.assert_called_once_with()

    def test_unexpected_wrap_error_keeps_the_cause(self):
        self.peft.get_peft_model.side_effect = ValueError("Unsupported layer.")
        self.check_load_error("ValueError: Unsupported layer.", before_wrap=False)
        self.peft.get_peft_model.assert_called_once_with(self.prepared, self.peft.LoraConfig.return_value)

    config_name = "adapter_config.json"
    weights_name = "adapter_model.safetensors"

    def save_run(self, *, cpu=False, stale=None, missing=None, empty=None, directory=None, error=None):
        self.adapter.mkdir()
        if stale:
            prior = self.adapter / stale
            prior.write_text("existing adapter", encoding="ascii")
            before = prior.stat()

        def write(folder, **options):
            self.assertEqual(folder, self.adapter)
            self.assertEqual(list(folder.iterdir()), [])
            self.assertEqual(len(self.out.flushes), 4)
            self.assertEqual(json.loads(self.out.flushes[-1].splitlines()[-1]),
                             {"forge": 1, "event": "phase", "phase": "save"})
            if error:
                raise error
            for name in (self.config_name, self.weights_name, "README.md"):
                path = folder / name
                if name == directory:
                    path.mkdir()
                elif name != missing:
                    path.write_text("" if name == empty else "marker", encoding="ascii")

        # A base save can write the same names. Check which object wrote them.
        self.base.save_pretrained.side_effect = write
        self.prepared.save_pretrained.side_effect = write
        self.wrapped.save_pretrained.side_effect = write
        if cpu:
            self.cpu_base()
        failed = stale or missing or empty or directory or error
        events = self.invoke(1 if failed else 0, cpu=cpu)
        self.base.save_pretrained.assert_not_called()
        self.prepared.save_pretrained.assert_not_called()
        if stale:
            self.wrapped.save_pretrained.assert_not_called()
            self.assertEqual(list(self.adapter.iterdir()), [prior])
            self.assertEqual(prior.stat(), before)
        else:
            self.wrapped.save_pretrained.assert_called_once_with(
                self.adapter, safe_serialization=True, save_embedding_layers=False,
                selected_adapters=["default"],
            )
        self.assertEqual([e.get("phase", e["event"]) for e in events],
                         ["load", "train", "step", "save", "error" if failed else "done"])
        return events[-1]

    def test_main_saves_only_the_default_adapter_before_done(self):
        done = self.save_run(cpu=True)
        self.assertEqual(done, {
            "forge": 1, "event": "done", "adapter": str(self.adapter), "loss": 2.5,
        })
        self.assertEqual(self.torch.cuda.mock_calls, [])
        for name in (self.config_name, self.weights_name, "README.md"):
            path = self.adapter / name
            self.assertTrue(path.is_file())
            self.assertEqual(path.stat().st_size, 6)

    def check_bad_output(self, name, kind, **problem):
        error = self.save_run(**problem)
        self.assertEqual(error["kind"], kind)
        self.assertIn(name, error["text"])

    def test_stale_config_prevents_any_save(self):
        self.check_bad_output(self.config_name, "other", stale=self.config_name)

    def test_stale_weights_prevent_any_save(self):
        self.check_bad_output(self.weights_name, "other", stale=self.weights_name)

    def test_missing_adapter_config_prevents_done(self):
        self.check_bad_output(self.config_name, "missing-file", missing=self.config_name)

    def test_missing_adapter_weights_prevent_done(self):
        self.check_bad_output(self.weights_name, "missing-file", missing=self.weights_name)

    def test_empty_adapter_config_prevents_done(self):
        self.check_bad_output(self.config_name, "other", empty=self.config_name)

    def test_empty_adapter_weights_prevent_done(self):
        self.check_bad_output(self.weights_name, "other", empty=self.weights_name)

    def test_adapter_config_must_be_a_regular_file(self):
        self.check_bad_output(self.config_name, "other", directory=self.config_name)

    def test_adapter_weights_must_be_a_regular_file(self):
        self.check_bad_output(self.weights_name, "other", directory=self.weights_name)

    def test_disk_full_from_the_wrapper_keeps_the_error(self):
        error = OSError(28, "Disk full during save.")
        self.assertEqual(self.save_run(error=error), {
            "forge": 1, "event": "error", "kind": "disk", "text": str(error),
        })

    def entry_args(self, *, cpu=True, parquet=False):
        row = {"--cpu": "First question?", "my reply": "First answer."}
        self.tokenizer.ids["rendered chat"] = [11, 12, 13]
        self.parquet_file = Mock(side_effect=AssertionError("Unexpected Parquet read."))
        if parquet:
            self.data = self.data.with_name("my pairs.parquet")
            self.data.touch()
            self.reader = parquet_reader(parquet_batch(row))
            self.parquet_file.side_effect = [self.reader]
        else:
            self.data = self.data.with_name("my pairs.jsonl")
            self.data.write_text(json.dumps(row) + "\n", encoding="utf-8")

        def save(folder, **options):
            self.assertEqual(folder, self.adapter)
            for name in (self.config_name, self.weights_name):
                (folder / name).write_text("marker", encoding="ascii")

        self.wrapped.save_pretrained.side_effect = save
        argv = [
            "--model", str(self.folder), "--data", str(self.data), "--out", str(self.adapter),
            "--kind", "pairs", "--ask=--cpu", "--answer", "my reply", "--rows", "1",
            "--passes", "1", "--tokens", "2", "--accumulate", "1", "--rank", "8",
            "--rate", "2E-04", "--steps", "1",
        ]
        if cpu:
            self.cpu_base()
            argv.append("--cpu")
        return argv

    def run_source(self, argv, code, *, broken=None):
        path = Path(__file__).with_name("forge_train.py")
        source = compile(path.read_bytes(), str(path), "exec")
        name = "forge_train" if code is None else "__main__"
        module = ModuleType(name)
        self.out, self.err = Output(), io.StringIO()
        self.clock = Mock(side_effect=[10, 13.18])
        self.environment = {"PYTHONUTF8": "1"}
        packages = {
            "torch": self.torch,
            "pyarrow.parquet": Mock(spec_set=["ParquetFile"], ParquetFile=self.parquet_file),
            "transformers": self.transformers,
            "peft": self.peft,
        }
        self.requests = []

        def request(name, globals=None, locals=None, fromlist=(), level=0):
            if name == "time":
                return Mock(spec_set=["monotonic"], monotonic=self.clock)
            if not level and name in sys.stdlib_module_names:
                return builtins.__import__(name, globals, locals, fromlist, level)
            self.assertTrue(os.environ is self.environment)
            self.requests.append((
                name, tuple(fromlist or ()), level, os.environ.get("HF_HUB_OFFLINE") == "1",
                os.environ.get("HF_HUB_DISABLE_IMPLICIT_TOKEN") == "1",
            ))
            if name not in packages or level:
                raise AssertionError(f"Unexpected package {name}.")
            if name == broken:
                raise ImportError(f"Cannot load {name}.")
            return packages[name]

        # Only this copy of the trainer sees the stand-ins.
        module.__builtins__ = dict(vars(builtins), __import__=request)
        with (
            patch.dict(sys.modules, {name: module}),
            patch.object(sys, "argv", [str(path), *argv]),
            patch.object(os, "environ", self.environment),
            redirect_stdout(self.out), redirect_stderr(self.err),
            patch.object(argparse.ArgumentParser, "parse_args", autospec=True,
                         side_effect=argparse.ArgumentParser.parse_args) as parse,
        ):
            if code is None:
                exec(source, module.__dict__)
                parse.assert_not_called()
            else:
                with self.assertRaises(SystemExit) as stopped:
                    exec(source, module.__dict__)
                parse.assert_called_once()
                self.assertEqual(parse.call_args.args[1:], (argv,))
                self.assertEqual(stopped.exception.code, code, self.out.getvalue())

        expected = [] if code in (None, 2) else list(packages)
        if broken:
            expected = expected[:expected.index(broken) + 1]
        self.assertEqual(self.requests, [
            (key, ("ParquetFile",) if key == "pyarrow.parquet" else (), 0, True, True)
            for key in expected
        ])
        return module

    def check_streams(self, *events, stderr=""):
        text = ""
        flushes = []
        for event in events:
            if isinstance(event, str):
                text += event + "\n"
            else:
                text += json.dumps({"forge": 1, **event}) + "\n"
                flushes.append(text)
        self.assertEqual(self.out.getvalue(), text)
        self.assertEqual(self.out.flushes, flushes)
        self.assertEqual(self.err.getvalue(), stderr)

    def check_entry_step(self, *, cpu, error=None):
        self.check_load(8, 0.0002, self.torch.float32 if cpu else self.torch.bfloat16, cpu=cpu)
        self.assertEqual(self.tokenizer.calls, [
            ("template", [{"role": "user", "content": "First question?"},
                          {"role": "assistant", "content": "First answer."}], False, False),
            ("encode", "rendered chat", False),
        ])
        self.torch.tensor.assert_called_once_with([[11, 12]], dtype=self.torch.long, device=self.device)
        tokens = self.torch.tensor.return_value
        self.wrapped.assert_called_once_with(input_ids=tokens, labels=tokens)
        self.loss.backward.assert_called_once_with(2.5)
        self.assertEqual(self.optimizer.mock_calls, [call.step(), call.zero_grad(set_to_none=True)])
        self.assertEqual(self.clock.call_args_list, [call(), call()])
        self.wrapped.save_pretrained.assert_called_once_with(
            self.adapter, safe_serialization=True, save_embedding_layers=False,
            selected_adapters=["default"],
        )
        self.check_streams(
            {"event": "phase", "phase": "load"},
            {"event": "phase", "phase": "train"},
            {"event": "step", "step": 1, "of": 1, "loss": 2.5,
             "gpuMiB": 0 if cpu else 3, "seconds": 3.2},
            {"event": "phase", "phase": "save"},
            error or {"event": "done", "adapter": str(self.adapter), "loss": 2.5},
        )
        if error:
            self.assertEqual(list(self.adapter.iterdir()), [])
        else:
            for name in (self.config_name, self.weights_name):
                self.assertEqual((self.adapter / name).stat().st_size, 6)

    def check_no_training(self):
        self.parquet_file.assert_not_called()
        self.assertEqual(self.tokenizer.calls, [])
        self.clock.assert_not_called()
        self.wrapped.assert_not_called()
        self.torch.optim.AdamW.assert_not_called()
        self.wrapped.save_pretrained.assert_not_called()
        self.assertFalse(self.adapter.exists())

    def test_import_has_no_entry_or_package_requests(self):
        self.run_source(self.entry_args(), None)
        self.check_streams()
        self.assertEqual(self.environment, {"PYTHONUTF8": "1"})
        self.assertEqual(self.torch.mock_calls, [])
        self.assertEqual(self.transformers.mock_calls, [])
        self.check_no_training()

    def test_explicit_parts_keep_only_the_existing_offline_setting(self):
        argv = self.entry_args(cpu=False)
        module = self.run_source(argv, None)
        self.torch.cuda.is_available.return_value = False
        with patch.object(os, "environ", self.environment):
            result = module.main(argv, self.parts, self.out, self.clock)
        self.assertEqual(result, 1)
        self.assertEqual(self.environment, {"PYTHONUTF8": "1", "HF_HUB_OFFLINE": "1"})
        self.assertEqual(self.requests, [])
        self.check_streams({"event": "error", "kind": "no-gpu", "text": "No CUDA GPU was found."})
        self.check_no_training()

    def test_cpu_entry_forwards_the_joined_column_and_trains_a_pair(self):
        self.run_source(self.entry_args(), 0)
        self.parquet_file.assert_not_called()
        self.check_entry_step(cpu=True)

    def test_gpu_entry_uses_parquet_and_reports_reserved_memory(self):
        self.run_source(self.entry_args(cpu=False, parquet=True), 0)
        self.torch.cuda.is_available.assert_called_once_with()
        self.parquet_file.assert_called_once_with(self.data)
        self.assertEqual(self.reader.mock_calls, [call.iter_batches(batch_size=1), call.close()])
        self.torch.cuda.max_memory_reserved.assert_called_once_with(0)
        self.check_entry_step(cpu=False)

    def test_entry_without_cuda_stops_before_loading(self):
        argv = self.entry_args(cpu=False)
        self.cpu_base()
        self.torch.cuda.is_available.return_value = False
        self.run_source(argv, 1)
        self.check_streams({"event": "error", "kind": "no-gpu", "text": "No CUDA GPU was found."})
        self.assertEqual(self.torch.cuda.mock_calls, [call.is_available()])
        self.assertEqual(self.transformers.mock_calls, [])
        self.check_no_training()

    def test_bad_entry_arguments_stop_before_packages_and_hardware(self):
        argv = self.entry_args(cpu=False)
        argv[argv.index("--rate") + 1] = "0"
        self.run_source(argv, 2)
        self.assertEqual(self.out.getvalue(), "")
        self.assertEqual(self.out.flushes, [])
        self.assertTrue(self.err.getvalue().strip().endswith("--rate must be a finite number over 0."))
        self.assertNotIn("Traceback", self.err.getvalue())
        self.assertEqual(self.environment, {"PYTHONUTF8": "1"})
        self.assertEqual(self.torch.mock_calls, [])
        self.assertEqual(self.transformers.mock_calls, [])
        self.check_no_training()

    def check_broken_import(self, name):
        self.run_source(self.entry_args(cpu=False), 1, broken=name)
        self.check_streams({"event": "error", "kind": "other",
                            "text": f"ImportError: Cannot load {name}."})
        self.assertEqual(self.torch.mock_calls, [])
        self.assertEqual(self.transformers.mock_calls, [])
        self.assertEqual(self.peft.mock_calls, [])
        self.check_no_training()

    def test_broken_torch_import_stops_the_entry(self):
        self.check_broken_import("torch")

    def test_broken_parquet_import_stops_the_entry(self):
        self.check_broken_import("pyarrow.parquet")

    def test_broken_transformers_import_stops_the_entry(self):
        self.check_broken_import("transformers")

    def test_broken_peft_import_stops_the_entry(self):
        self.check_broken_import("peft")

    def test_entry_keeps_loader_logs_separate_from_the_terminal_error(self):
        def fail(folder, **options):
            print("Loader notice.")
            print("Loader detail.", file=sys.stderr)
            raise FileNotFoundError("Missing shard.")

        self.load_model.side_effect = fail
        self.run_source(self.entry_args(), 1)
        self.check_streams(
            {"event": "phase", "phase": "load"},
            "Loader notice.",
            {"event": "error", "kind": "missing-file", "text": "Missing shard."},
            stderr="Loader detail.\n",
        )
        self.load_model.assert_called_once()
        self.assertEqual(self.peft.mock_calls, [])
        self.check_no_training()

    def test_entry_save_failure_returns_one_without_done(self):
        argv = self.entry_args()
        error = OSError(28, "Disk full.")
        self.wrapped.save_pretrained.side_effect = error
        self.run_source(argv, 1)
        self.check_entry_step(cpu=True, error={"event": "error", "kind": "disk", "text": str(error)})


TRAINER_VERSIONS = {
    "accelerate": "1.16.0",
    "annotated-doc": "0.0.7",
    "annotated-types": "0.8.0",
    "anyio": "4.16.0",
    "bitsandbytes": "0.51.0",
    "click": "8.5.1",
    "colorama": "0.4.6",
    "filelock": "4.5.1",
    "fsspec": "2026.9.0",
    "h11": "0.16.0",
    "hf-xet": "1.8.2",
    "httpcore2": "2.18.1",
    "httpx2": "2.18.1",
    "huggingface-hub": "2.7.0",
    "idna": "3.22",
    "jinja2": "3.1.6",
    "kernels": "0.19.1",
    "markdown-it-py": "4.3.0",
    "markupsafe": "3.0.4",
    "mdurl": "0.1.2",
    "mpmath": "1.3.0",
    "networkx": "3.7",
    "numpy": "2.5.5",
    "packaging": "26.4",
    "peft": "0.22.0",
    "psutil": "7.2.2",
    "pyarrow": "26.0.1",
    "pydantic": "2.14.4",
    "pydantic-core": "2.50.5",
    "pygments": "2.21.0",
    "pyyaml": "6.0.4",
    "regex": "2026.12.10",
    "rich": "15.0.0",
    "safetensors": "0.8.0",
    "sentencepiece": "0.2.3",
    "setuptools": "84.1.0",
    "shellingham": "1.5.4",
    "sympy": "1.14.0",
    "tokenizers": "0.23.3",
    "tomlkit": "0.15.3",
    "tqdm": "4.70.1",
    "transformers": "5.27.1",
    "truststore": "0.10.5",
    "typer": "0.29.3",
    "typing-extensions": "4.16.0",
    "typing-inspection": "0.4.5",
}


def parse_trainer_list(data):
    text = data.decode("ascii").replace("\r\n", "\n")
    # Only a hash field can continue the previous line.
    text = re.sub(r"\\\n(?=[ \t]*--hash=)", " ", text)
    name_pattern = r"[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?"
    version = r"(?:[0-9]+!)?[0-9]+(?:\.[0-9]+)*(?:\.post[0-9]+)?(?:\+[a-z0-9]+(?:\.[a-z0-9]+)*)?"
    pins = {}
    for line in text.split("\n"):
        line = line.strip(" \t")
        if not line:
            continue
        pin, *fields = re.split(r"[ \t]+", line)
        match = re.fullmatch(f"({name_pattern})==({version})", pin)
        if not match:
            raise ValueError("Expected one package pinned to a stable version.")
        name = re.sub(r"[-_.]+", "-", match[1]).lower()
        if name in pins:
            raise ValueError(f"Duplicate package {name}.")
        if not fields:
            raise ValueError(f"{name} needs a SHA-256 hash.")
        hashes = []
        for field in fields:
            digest = re.fullmatch(r"--hash=sha256:([0-9a-fA-F]{64})", field)
            if not digest:
                raise ValueError(f"Invalid SHA-256 field for {name}.")
            hashes.append(digest[1])
        pins[name] = (match[2], hashes)
    if not pins:
        raise ValueError("Empty trainer list.")
    return pins


class TrainerListTests(unittest.TestCase):
    def check_list(self, filename, *, torch, hashes, wheel, digest):
        path = Path(__file__).with_name(filename)
        self.assertTrue(path.is_file(), f"Missing {filename}.")
        data = path.read_bytes()
        try:
            pins = parse_trainer_list(data)
        except ValueError as error:
            self.fail(str(error))

        expected = {**TRAINER_VERSIONS, "torch": torch}
        self.assertSetEqual(set(pins), set(expected))
        for name, version in expected.items():
            self.assertEqual(pins[name][0], version, f"Wrong version for {name}.")
        self.assertIn(wheel, pins["torch"][1], "Missing the Windows Python 3.12 torch hash.")
        self.assertEqual(sum(len(values) for _, values in pins.values()), hashes)
        normalized = data.replace(b"\r\n", b"\n")
        self.assertEqual(hashlib.sha256(normalized).hexdigest(), digest, f"Changed {filename}.")

    def test_cuda_list_matches_the_reviewed_pins_and_hashes(self):
        self.check_list(
            "requirements-train.txt", torch="2.13.0+cu130", hashes=841,
            wheel="2efab1e83604ca628c6d85b9e188c153690980498d1297081a9dad704919303c",
            digest="3dd6aa0d8f04336ca46f18f2c5c22b52a7a83ea077f7feffa4e91843bac5794f",
        )

    def test_cpu_list_matches_the_reviewed_pins_and_hashes(self):
        self.check_list(
            "requirements-train-cpu.txt", torch="2.13.0+cpu", hashes=841,
            wheel="a8b450c1e58e5800e5b4691dac412f8d2d65a1dc3298166f91596603a3531e6f",
            digest="15194787fbb29a1912659580141bd37361b1f3e84fc2ecedd34eb7142c3b8625",
        )

    def test_single_and_continued_pins_keep_all_hashes(self):
        first, last = "a1" * 32, "BF" * 32
        text = (
            f"Sample._-Lib==1.2.post3 --hash=sha256:{first} --hash=sha256:{last}\n"
            f"other==2.0+cpu \\\n    --hash=sha256:{last} \\\n    --hash=sha256:{first}\n"
        )
        for ending in ("\n", "\r\n"):
            data = text.replace("\n", ending).encode("ascii")
            self.assertEqual(parse_trainer_list(data), {
                "sample-lib": ("1.2.post3", [first, last]),
                "other": ("2.0+cpu", [last, first]),
            })

    def test_rejects_unpinned_or_unstable_versions_and_other_sources(self):
        field = "--hash=sha256:" + "1" * 64
        for pin in (
            "demo", "demo>=1", "demo==1.*", "demo==1.0rc1", "demo==1.0a1", "demo==1.0.dev2",
            "demo==1;os_name", "demo==1 ; python_version", "demo @ https://example.invalid/a",
            "https://example.invalid/a", "-r more.txt", "-e demo", "--index-url other",
            "demo==1 extra==2", "demo==1 # comment",
        ):
            for separator in (" ", " \\\n    "):
                data = f"valid==1 {field}\n{pin}{separator}{field}\n".encode("ascii")
                with self.assertRaises(ValueError, msg=pin):
                    parse_trainer_list(data)

    def test_rejects_missing_and_malformed_hashes_through_the_last_field(self):
        good = "--hash=sha256:" + "a" * 64
        for separator in (" ", " \\\n    "):
            for bad in (
                "trailing", "--hash=sha1:" + "b" * 40, "--hash=sha256:", good[:-1],
                good + "0", good[:-1] + "g", good + "#", "--no-index", "other==1",
            ):
                data = f"ok==1 {good}\ndemo==2{separator}{good}{separator}{bad}\n".encode("ascii")
                with self.assertRaises(ValueError, msg=bad):
                    parse_trainer_list(data)
        with self.assertRaisesRegex(ValueError, "demo needs a SHA-256 hash"):
            parse_trainer_list(f"ok==1 {good}\ndemo==2\n".encode("ascii"))

    def test_rejects_empty_non_ascii_and_broken_lines(self):
        field = b"--hash=sha256:" + b"2" * 64
        valid = b"ok==1 " + field
        for data in (
            b"", b" \t\r\n", valid + b"\n\xff", valid + b"\r", valid + b"\x0b" + field,
            valid + b" \\", valid + b" \\\n", valid + b" \\\nother==1 " + field,
            valid + b" \\ \n    " + field, valid + b"\n    " + field,
            b"bad==1 \\\n\n    " + field, b"bad==1 \\\n    --no-index " + field,
        ):
            with self.assertRaises(ValueError, msg=repr(data)):
                parse_trainer_list(data)

    def test_rejects_duplicate_names_with_other_case_and_separators(self):
        field = b"--hash=sha256:" + b"3" * 64
        data = b"My._-Name==1 " + field + b"\nmy-name==2 \\\r\n  " + field
        with self.assertRaisesRegex(ValueError, "Duplicate package my-name"):
            parse_trainer_list(data)


SMOKE_JOB = Path(__file__).resolve().parents[1] / ".github" / "workflows" / "selftest.yml"


def read_trainer_list(filename):
    return Path(__file__).with_name(filename).read_bytes().replace(b"\r\n", b"\n")


def read_smoke_job():
    return SMOKE_JOB.read_text(encoding="utf-8")


def probe_checks(job):
    """Read the version probe of the smoke job as data. Nothing in it runs."""
    programs = re.findall(r"^ *\$measure = @'\n(.*?)\n *'@$", job, re.M | re.S)
    if len(programs) != 1:
        raise AssertionError("Expected one version probe")
    checks, converter = {}, []
    for node in ast.walk(ast.parse(textwrap.dedent(programs[0]))):
        if isinstance(node, ast.Assign) and ast.unparse(node.targets[0]) == "pins":
            if isinstance(node.value, ast.Dict):
                converter.append({key.value: value.value for key, value
                                  in zip(node.value.keys, node.value.values)})
        elif isinstance(node, ast.Call) and ast.unparse(node.func) == "need":
            check = node.args[0]
            if isinstance(check, ast.Compare) and isinstance(check.ops[0], (ast.Eq, ast.Is)):
                checks.setdefault(ast.unparse(check.left), []).append(ast.unparse(check.comparators[0]))
    return checks, converter


def probe_report(role, torch, transformers, extra="", cuda="False", runtime="None"):
    return (f"{role} Python 3.12.10 win-amd64 backend=cpu torch={torch} CUDA={cuda} "
            f"runtime={runtime} transformers={transformers}{extra}")


class TrainerBackendTests(unittest.TestCase):
    def test_each_list_allows_one_wheel_of_its_own_build(self):
        cuda = parse_trainer_list(read_trainer_list("requirements-train.txt"))
        cpu = parse_trainer_list(read_trainer_list("requirements-train-cpu.txt"))
        gpu_version, gpu_wheels = cuda.pop("torch")
        cpu_version, cpu_wheels = cpu.pop("torch")
        self.assertRegex(gpu_version, r"\A[0-9.]+\+cu[0-9]+\Z")
        self.assertRegex(cpu_version, r"\A[0-9.]+\+cpu\Z")
        self.assertEqual(gpu_version.split("+")[0], cpu_version.split("+")[0])
        self.assertEqual((len(gpu_wheels), len(cpu_wheels)), (1, 1))
        self.assertNotEqual(gpu_wheels, cpu_wheels)
        self.assertEqual(cuda, cpu)

    def test_smoke_probe_expects_the_cpu_list_and_a_separate_converter(self):
        data = read_trainer_list("requirements-train-cpu.txt")
        pins = parse_trainer_list(data)
        checks, converter = probe_checks(read_smoke_job())
        for left, right in {
            "hashlib.sha256(raw).hexdigest()": repr(hashlib.sha256(data).hexdigest()),
            "len(pins)": str(len(pins)),
            "pins['torch']": repr(pins["torch"][0]),
            "pins['transformers']": repr(pins["transformers"][0]),
            "dist.version": "version",
            # Each environment must import the version from its own pins.
            "torch.__version__": "pins['torch']",
            "transformers.__version__": "pins['transformers']",
            "torch.version.cuda": "None",
            "available": "False",
        }.items():
            with self.subTest(check=left):
                self.assertEqual(checks.get(left), [right])
        self.assertEqual(converter, [{"torch": "2.11.0+cpu", "transformers": "4.57.6"}])

    def test_smoke_job_accepts_only_the_report_of_each_environment(self):
        found = re.findall(r"\$(train|convert)Report -cnotmatch '([^']+)'", read_smoke_job())
        self.assertEqual([role for role, _ in found], ["train", "convert"])
        patterns = dict(found)
        pins = parse_trainer_list(read_trainer_list("requirements-train-cpu.txt"))
        gpu = parse_trainer_list(read_trainer_list("requirements-train.txt"))["torch"][0]
        good = {
            "train": (pins["torch"][0], pins["transformers"][0], " bitsandbytes=imported"),
            "convert": ("2.11.0+cpu", "4.57.6", ""),
        }
        for role, (torch, transformers, extra) in good.items():
            other_torch, other_transformers, _ = good["convert" if role == "train" else "train"]
            with self.subTest(role=role):
                self.assertRegex(probe_report(role, torch, transformers, extra), patterns[role])
            for name, report in {
                "other torch": probe_report(role, other_torch, transformers, extra),
                "other transformers": probe_report(role, torch, other_transformers, extra),
                "generic torch": probe_report(role, torch.split("+")[0], transformers, extra),
                "NVIDIA torch": probe_report(role, gpu, transformers, extra),
                "CUDA available": probe_report(role, torch, transformers, extra, cuda="True"),
                "CUDA runtime": probe_report(role, torch, transformers, extra, runtime="13.0"),
                "trailing text": probe_report(role, torch, transformers, extra + " more"),
            }.items():
                with self.subTest(role=role, wrong=name):
                    self.assertNotRegex(report, patterns[role])
        self.assertNotRegex(probe_report("train", *good["train"][:2]), patterns["train"])


SMOKE_TOOL = Path(__file__).resolve().parents[1] / "tools" / "Test-Trainer.ps1"


def read_smoke():
    if not SMOKE_TOOL.is_file():
        raise AssertionError("Missing tools/Test-Trainer.ps1")
    source = SMOKE_TOOL.read_text(encoding="ascii")
    programs = re.findall(r"^\$program = @'\n(.*?)\n'@$", source, re.M | re.S)
    if len(programs) != 1:
        raise AssertionError("Expected one literal smoke program")

    def standard_only(name, *args, **kwargs):
        if name in {"subprocess", "importlib"}:
            return ModuleType(name)
        if name.split(".")[0] not in sys.stdlib_module_names:
            raise AssertionError("Unexpected package import")
        return builtins.__import__(name, *args, **kwargs)

    module = ModuleType("smoke_checks")
    module.__builtins__ = dict(vars(builtins), __import__=standard_only)
    exec(compile(programs[0], "smoke", "exec", optimize=2), vars(module))
    return module


def smoke_events(adapter, cpu):
    return [
        dict(forge=1, event="phase", phase="load"),
        dict(forge=1, event="phase", phase="train"),
        *(dict(forge=1, event="step", step=i, of=3, loss=loss, gpuMiB=0 if cpu else 91,
               seconds=0.2) for i, loss in enumerate([2, 1.2345, 3.5], 1)),
        dict(forge=1, event="phase", phase="save"),
        dict(forge=1, event="done", adapter=str(adapter), loss=2.2448),
    ]


def smoke_result(events, code=0, stderr=""):
    return SimpleNamespace(returncode=code, stderr=stderr,
                           stdout="".join(json.dumps(event) + "\n" for event in events))


class SmokeEventTests(unittest.TestCase):
    def setUp(self):
        self.smoke = read_smoke()
        folder = tempfile.TemporaryDirectory(prefix="smoke test ")
        self.addCleanup(folder.cleanup)
        root = Path(folder.name).resolve()
        self.paths = (root / "train env" / "python.exe", root / "train" / "forge_train.py",
                      root / "base model", root / "pairs.jsonl", root / "adapter")
        self.adapter = self.paths[-1]
        self.events = smoke_events(self.adapter, True)

    def test_cpu_and_gpu_commands_match_the_actual_trainer_parser(self):
        python, trainer, base, data, adapter = map(str, self.paths)
        expected = [
            python, "-u", trainer, "--model", base, "--data", data, "--out", adapter,
            "--kind", "pairs", "--ask", "question", "--answer", "answer",
            "--rows", "3", "--passes", "2", "--tokens", "32", "--accumulate", "2",
            "--rank", "4", "--rate", "0.0002", "--steps", "3",
        ]
        for cpu in (True, False):
            command = self.smoke.trainer_command(*self.paths, cpu)
            self.assertEqual(command, expected + (["--cpu"] if cpu else []))
            self.assertIs(forge_train.read_arguments(command[3:]).cpu, cpu)

    def test_the_second_step_joins_the_two_passes_in_the_real_loop(self):
        _, _, base, data, adapter = self.paths
        base.mkdir()
        (base / "config.json").write_bytes(b"{}")
        (base / "model.safetensors").touch()
        rows = [dict(question=q, answer=a) for q, a in
                (("one", "two"), ("three", "four"), ("five", "six"))]
        data.write_text("".join(json.dumps(row) + "\n" for row in rows), encoding="utf-8")
        tokenizer = Mock(spec_set=["chat_template", "apply_chat_template", "encode"])
        tokenizer.chat_template = "pairs"
        tokenizer.apply_chat_template.side_effect = ["one", "three", "five"]
        tokenizer.encode.side_effect = [[1, 2], [3, 4], [5, 6]]
        parts = Mock(spec_set=["load", "read_parquet", "train_example", "step", "save"])
        parts.read_parquet.side_effect = AssertionError("Expected JSON Lines")
        parts.load.return_value = tokenizer, "model", "optimizer"
        parts.train_example.side_effect = [2, 2, 1, 1, 3, 3]
        out = Output()
        args = self.smoke.trainer_command(*self.paths, True)[3:]
        with patch.object(os, "environ", {}):
            code = forge_train.main(args, parts, out, iter([0, 1, 2, 3]).__next__)
        result = SimpleNamespace(returncode=code, stdout=out.getvalue(), stderr="")
        self.assertEqual(self.smoke.check_training(result, adapter, True), [2, 1, 3])
        calls = [call.load(base, 4, 0.0002, True)]
        for left, right in ((1, 3), (5, 1), (3, 5)):
            calls.extend([call.train_example("model", [i, i + 1], 2) for i in (left, right)])
            calls.append(call.step("optimizer"))
        self.assertEqual(parts.mock_calls, calls + [call.save("model", adapter)])
        self.assertEqual(len(out.flushes), 7)

    def test_seven_events_allow_logs_and_rising_loss_in_both_modes(self):
        for cpu in (True, False):
            result = smoke_result(smoke_events(self.adapter, cpu), stderr='{"forge": 1}')
            result.stdout = 'loading\n{"progress": 1}\n' + result.stdout + "finished\n"
            self.assertEqual(self.smoke.check_training(result, self.adapter, cpu),
                             [2, 1.2345, 3.5])

    def test_two_steps_and_a_consistent_done_are_still_too_few(self):
        events = self.events[:4] + self.events[5:]
        events[3]["loss"] = 1
        events[-1]["loss"] = 1.5
        with self.assertRaises(ValueError):
            self.smoke.check_training(smoke_result(events), self.adapter, True)

    def test_only_the_requested_absolute_adapter_is_valid(self):
        for other in ("adapter", str(self.adapter.parent / "another"), ""):
            self.events[-1]["adapter"] = other
            with self.subTest(other=other), self.assertRaises(ValueError):
                self.smoke.check_training(smoke_result(self.events), self.adapter, True)

    def test_stderr_done_and_success_text_cannot_replace_exit_and_stdout(self):
        for result in (smoke_result(self.events, code=1), smoke_result([]),
                       smoke_result(self.events[:-1], stderr=json.dumps(self.events[-1]))):
            with self.assertRaises(ValueError):
                self.smoke.check_training(result, self.adapter, True)

    def test_missing_extra_reordered_and_error_events_fail(self):
        events = self.events
        for i in range(7):
            for bad in (events[:i] + events[i + 1:], events[:i] + [events[i]] + events[i:],
                        events[:i] + [events[(i + 1) % 7]] + events[i + 1:]):
                with self.subTest(index=i), self.assertRaises(ValueError):
                    self.smoke.check_training(smoke_result(bad), self.adapter, True)
        error = dict(forge=1, event="error", kind="other", text="failure")
        for bad in (events + [error], [error] + events, events[:-1] + [error]):
            with self.assertRaises(ValueError):
                self.smoke.check_training(smoke_result(bad), self.adapter, True)

    def test_malformed_or_duplicate_claims_cannot_hide_among_logs(self):
        for line in ('{"forge":', '{"event": "step"}', '{"forge": 1}', '{"forge": 2}',
                     '{"event": "done", "forge": 1}', '{"forge": 1, "event": "unknown"}',
                     '{"forge": 1, "event": "phase", "phase": "load"} junk'):
            result = smoke_result(self.events)
            result.stdout = line + "\n" + result.stdout
            with self.subTest(line=line), self.assertRaises(ValueError):
                self.smoke.check_training(result, self.adapter, True)
        for name in ("forge", "event", "loss"):
            result = smoke_result(self.events)
            key = json.dumps(name) + ": "
            result.stdout = result.stdout.replace(key, key + "null, " + key, 1)
            with self.subTest(key=name), self.assertRaises(ValueError):
                self.smoke.check_training(result, self.adapter, True)

    def test_required_keys_types_rounding_and_ranges_are_strict(self):
        numbers = [False, True, "1", None, math.inf, -math.inf, math.nan]
        for i, values in (
            (0, {"phase": ["train", {"load": 1}]}),
            (2, {"forge": [True, 1.0, 2, "1"], "event": [[], "error"],
                 "step": [True, 1.0, "1", 2], "of": [3.0, True, "3", 2],
                 "loss": numbers + [2.00001], "seconds": numbers + [-1, 1.22],
                 "gpuMiB": [0.0, True, False, -1, 1]}),
            (6, {"loss": numbers + [2.2449, 2.24483], "adapter": [False, []]}),
        ):
            for key, bad in values.items():
                for value in bad + [Ellipsis]:
                    events = smoke_events(self.adapter, True)
                    if value is Ellipsis:
                        del events[i][key]
                    else:
                        events[i][key] = value
                    with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                        self.smoke.check_training(smoke_result(events), self.adapter, True)
        for value in (0, -1, 1.0, True, 2**63):
            events = smoke_events(self.adapter, False)
            events[4]["gpuMiB"] = value
            with self.subTest(memory=value), self.assertRaises(ValueError):
                self.smoke.check_training(smoke_result(events), self.adapter, False)


PAIR_WORDS = [("one", "two"), ("three", "four"), ("five", "six")]
PAIR_IDS = [[1, 4, 7, 5, 8, 2], [1, 4, 9, 5, 10, 2], [1, 4, 11, 5, 12, 2]]
SMOKE_VOCAB = dict(zip(
    "pad bos eos unk user assistant zero one two three four five six seven eight nine".split(),
    range(16), strict=True,
))
SMOKE_CONFIG = dict(
    architectures=["LlamaForCausalLM"], hidden_size=32, intermediate_size=64,
    num_hidden_layers=2, num_attention_heads=4, num_key_value_heads=4, head_dim=8,
    max_position_embeddings=64, vocab_size=16, pad_token_id=0, bos_token_id=1, eos_token_id=2,
    tie_word_embeddings=False, attention_bias=False, mlp_bias=False, use_cache=False,
)
SMOKE_LOCAL = dict(local_files_only=True, trust_remote_code=False, token=False)
SMOKE_TEMPLATE = ("{{ bos_token }}{% for message in messages %} {{ message['role'] }}"
                  " {{ message['content'] }}{% endfor %} {{ eos_token }}")
SMOKE_SITES = [
    ("self_attn.q_proj", "attn_q", 32, 32), ("self_attn.k_proj", "attn_k", 32, 32),
    ("self_attn.v_proj", "attn_v", 32, 32), ("self_attn.o_proj", "attn_output", 32, 32),
    ("mlp.gate_proj", "ffn_gate", 32, 64), ("mlp.up_proj", "ffn_up", 32, 64),
    ("mlp.down_proj", "ffn_down", 64, 32),
]


def smoke_adapter_config():
    return dict(peft_type="LORA", task_type="CAUSAL_LM", r=4, lora_alpha=8, bias="none",
                lora_dropout=0.0, init_lora_weights=True, use_rslora=False, use_dora=False,
                target_modules=[site.split(".")[1] for site, *_ in SMOKE_SITES],
                modules_to_save=None, rank_pattern={}, alpha_pattern={}, lora_bias=False)


def write_smoke_adapter(folder):
    folder.mkdir()
    (folder / "adapter_config.json").write_text(json.dumps(smoke_adapter_config()),
                                               encoding="utf-8")
    (folder / "adapter_model.safetensors").write_bytes(b"stand-in")


class SmokeFactor:
    def __init__(self, rows, columns, start):
        self.shape = (rows, columns)
        self.values = [[float(start + row * columns + col) / 8192 for col in range(columns)]
                       for row in range(rows)]
        self.reads = 0

    def is_floating_point(self):
        return True

    def float(self):
        return self

    def tolist(self):
        self.reads += 1
        return self.values


def smoke_factors():
    result = {}
    start = 1
    for block in (0, 1):
        for site, _, width, height in SMOKE_SITES:
            for part, rows, cols in (("A", 4, width), ("B", height, 4)):
                name = f"base_model.model.model.layers.{block}.{site}.lora_{part}.weight"
                result[name] = SmokeFactor(rows, cols, start)
                start += rows * cols
    return result


def smoke_base_weights():
    shapes = {"model.embed_tokens.weight": (16, 32), "lm_head.weight": (16, 32),
              "model.norm.weight": (32,)}
    for i in (0, 1):
        prefix = f"model.layers.{i}."
        for site, _, width, height in SMOKE_SITES:
            shapes[prefix + site + ".weight"] = (height, width)
        for norm in ("input_layernorm", "post_attention_layernorm"):
            shapes[prefix + norm + ".weight"] = (32,)
    return {name: SimpleNamespace(shape=shape, dtype="float32") for name, shape in shapes.items()}


class SmokePackages:
    """The files and the reloaded objects are independent of the constructor calls."""

    def __init__(self, test, base, adapter):
        self.test, self.base, self.adapter = test, base, adapter
        self.config = dict(SMOKE_CONFIG, model_type="llama")
        self.weights = smoke_base_weights()
        self.factors = smoke_factors()
        self.actions = []
        self.reopened = Mock(name="reopened", spec_set=["get_vocab", "apply_chat_template", "encode",
                                      "chat_template"])
        self.reopened.chat_template = SMOKE_TEMPLATE
        self.reopened.get_vocab.return_value = dict(SMOKE_VOCAB)
        self.reopened.apply_chat_template.side_effect = [
            f"bos user {q} assistant {a} eos" for q, a in PAIR_WORDS
        ]
        self.ids = [row.copy() for row in PAIR_IDS]
        self.reopened.encode.side_effect = self.ids
        self.tokenizer = SimpleNamespace(pre_tokenizer=None)
        self.model = Mock(spec_set=["float", "save_pretrained"])
        self.model.float.return_value = self.model
        self.model.save_pretrained.side_effect = self.save_model
        self.fast = Mock(spec_set=["save_pretrained"])
        self.fast.save_pretrained.side_effect = self.save_tokenizer
        self.config_class = Mock(spec_set=["from_pretrained"], return_value="config")
        self.config_class.from_pretrained.return_value = SimpleNamespace(**self.config)
        self.auto = Mock(spec_set=["from_pretrained"])
        self.auto.from_pretrained.return_value = self.reopened
        self.modules = {
            "torch": SimpleNamespace(device=self.device, float32="float32",
                                     manual_seed=lambda seed: self.actions.append(("seed", seed))),
            "transformers": SimpleNamespace(
                LlamaConfig=self.config_class, LlamaForCausalLM=self.make_model,
                PreTrainedTokenizerFast=self.wrap, AutoTokenizer=self.auto),
            "tokenizers": SimpleNamespace(
                models=SimpleNamespace(WordLevel=self.words),
                pre_tokenizers=SimpleNamespace(WhitespaceSplit=lambda: "spaces"),
                Tokenizer=self.make_tokenizer),
            "safetensors.torch": SimpleNamespace(load_file=self.load_file),
        }
        self.loads = []

    def load(self, name):
        self.loads.append(name)
        return self.modules[name]

    @contextmanager
    def device(self, name):
        self.test.assertEqual(name, "cpu")
        self.actions.append("cpu")
        yield
        self.actions.append("leave")

    def make_model(self, config):
        self.test.assertEqual(config, "config")
        self.actions.append("model")
        return self.model

    def save_model(self, path, *, safe_serialization):
        self.test.assertEqual(path, self.base)
        self.test.assertIs(safe_serialization, True)
        (path / "config.json").write_text(json.dumps(self.config), encoding="utf-8")
        (path / "model.safetensors").write_bytes(b"stand-in")

    def words(self, *, vocab, unk_token):
        self.test.assertEqual((vocab, unk_token), (SMOKE_VOCAB, "unk"))
        return "word level"

    def make_tokenizer(self, model):
        self.test.assertEqual(model, "word level")
        return self.tokenizer

    def wrap(self, *, tokenizer_object, **kwargs):
        self.test.assertIs(tokenizer_object, self.tokenizer)
        self.test.assertEqual(tokenizer_object.pre_tokenizer, "spaces")
        self.test.assertEqual(kwargs, dict(pad_token="pad", bos_token="bos", eos_token="eos",
                                           unk_token="unk", chat_template=SMOKE_TEMPLATE))
        self.actions.append("wrap")
        return self.fast

    def save_tokenizer(self, path):
        self.test.assertEqual(path, self.base)
        (path / "tokenizer.json").write_bytes(b"{}")

    def load_file(self, path, *, device):
        self.test.assertEqual(device, "cpu")
        if path == self.base / "model.safetensors":
            self.actions.append("read base")
            return self.weights
        self.test.assertEqual(path, self.adapter / "adapter_model.safetensors")
        self.actions.append("read adapter")
        return self.factors


class SmokeFixtureTests(unittest.TestCase):
    def setUp(self):
        self.smoke = read_smoke()
        folder = tempfile.TemporaryDirectory(prefix="smoke test ")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()
        self.base, self.data, self.adapter = (self.root / name for name in
                                              ("base model", "data.jsonl", "adapter"))
        self.packages = SmokePackages(self, self.base, self.adapter)

    def test_builds_on_cpu_and_reopens_local_model_and_tokenizer(self):
        p = self.packages
        self.smoke.build_fixture(self.base, self.data, p.load)
        self.assertEqual(p.loads, ["torch", "transformers", "tokenizers", "safetensors.torch"])
        self.assertEqual(p.actions, ["cpu", ("seed", 42), "model", "leave", "wrap", "read base"])
        self.assertEqual(p.config_class.mock_calls, [
            call(**SMOKE_CONFIG, dtype="float32"), call.from_pretrained(self.base, **SMOKE_LOCAL),
        ])
        self.assertEqual(p.model.mock_calls,
                         [call.float(), call.save_pretrained(self.base, safe_serialization=True)])
        self.assertEqual(p.fast.mock_calls, [call.save_pretrained(self.base)])
        self.assertEqual(p.auto.mock_calls, [call.from_pretrained(self.base, **SMOKE_LOCAL)])
        calls = [call.get_vocab()]
        for q, a in PAIR_WORDS:
            messages = [{"role": "user", "content": q}, {"role": "assistant", "content": a}]
            calls.append(call.apply_chat_template(messages, tokenize=False,
                                                  add_generation_prompt=False))
            calls.append(call.encode(f"bos user {q} assistant {a} eos", add_special_tokens=False))
        self.assertEqual(p.reopened.mock_calls, calls)
        lines = self.data.read_bytes().decode("utf-8").splitlines()
        self.assertEqual([json.loads(line) for line in lines],
                         [{"question": q, "answer": a} for q, a in PAIR_WORDS])
        self.assertFalse(self.adapter.exists())

    def test_existing_fixture_or_rows_are_never_reused(self):
        build = self.smoke.build_fixture
        for item in (self.data, self.base):
            item.write_bytes(b"old")
            with self.assertRaises(ValueError):
                build(self.base, self.data, self.packages.load)
            self.assertEqual(item.read_bytes(), b"old")
            item.unlink()
        self.assertEqual(self.packages.loads, [])

    def test_saved_architecture_settings_and_base_weights_are_checked(self):
        check = self.smoke.check_base
        p = self.packages
        self.base.mkdir()
        p.save_model(self.base, safe_serialization=True)
        args = (self.base, p.modules["torch"], p.modules["transformers"], p.load_file)
        config = self.base / "config.json"
        for key in p.config:
            config.write_text(json.dumps(dict(p.config, **{key: "wrong"})), encoding="utf-8")
            with self.subTest(key=key), self.assertRaises(ValueError):
                check(*args)
        config.write_text(json.dumps(p.config), encoding="utf-8")
        with patch.object(p.config_class.from_pretrained.return_value, "head_dim", 4):
            with self.assertRaises(ValueError):
                check(*args)
        tensor = p.weights["lm_head.weight"]
        for attr, value in (("shape", (32, 16)), ("dtype", "float16")):
            with patch.object(tensor, attr, value), self.assertRaises(ValueError):
                check(*args)
        with patch.dict(p.weights, {}, clear=True), self.assertRaises(ValueError):
            check(*args)
        with self.assertRaises(OSError):
            check(*args[:-1], Mock(side_effect=OSError("unreadable")))
        (self.base / "model.safetensors").write_bytes(b"")
        with self.assertRaises(ValueError):
            check(*args)

    def test_each_reopened_pair_must_render_and_encode_exactly(self):
        check = self.smoke.check_tokenizer
        self.base.mkdir()
        for index in range(3):
            for wrong in ("text", "ids", "vocabulary", "template"):
                p = SmokePackages(self, self.base, self.adapter)
                p.save_tokenizer(self.base)
                if wrong == "text":
                    texts = [f"bos user {q} assistant {a} eos" for q, a in PAIR_WORDS]
                    texts[index] = "wrong"
                    p.reopened.apply_chat_template.side_effect = texts
                elif wrong == "ids":
                    p.ids[index][2] = 3
                elif wrong == "vocabulary":
                    p.reopened.get_vocab.return_value["nine"] = 3
                else:
                    p.reopened.chat_template = ""
                with self.subTest(index=index, wrong=wrong), self.assertRaises(ValueError):
                    check(self.base, p.modules["transformers"])

    def test_reads_both_factors_at_all_fourteen_sites_on_cpu(self):
        check = self.smoke.check_adapter
        write_smoke_adapter(self.adapter)
        p = self.packages
        values = check(self.adapter, p.load_file)
        self.assertEqual(p.actions, ["read adapter"])
        self.assertEqual(len(values), 28)
        self.assertEqual(values, {key: tensor.values for key, tensor in p.factors.items()})
        self.assertTrue(all(tensor.reads == 1 for tensor in p.factors.values()))
        for name, tensor in p.factors.items():
            if ".lora_B." in name:
                tensor.values = [[0.0] * 4 for _ in tensor.values]
        name = "base_model.model.model.layers.1.mlp.down_proj.lora_B.weight"
        p.factors[name].values[-1][-1] = -0.25
        self.assertEqual(check(self.adapter, p.load_file)[name][-1][-1], -0.25)

    def test_adapter_files_must_exist_and_be_nonempty_before_reading(self):
        check = self.smoke.check_adapter
        with self.assertRaises(ValueError):
            check(self.adapter, self.packages.load_file)
        write_smoke_adapter(self.adapter)
        for name in ("adapter_config.json", "adapter_model.safetensors"):
            path = self.adapter / name
            saved = path.read_bytes()
            path.unlink()
            for missing in (True, False):
                if not missing:
                    path.touch()
                with self.subTest(file=name, missing=missing), self.assertRaises(ValueError):
                    check(self.adapter, self.packages.load_file)
            path.write_bytes(saved)
        self.assertEqual(self.packages.actions, [])

    def test_saved_lora_settings_must_justify_the_zero_b_assumption(self):
        check = self.smoke.check_adapter
        write_smoke_adapter(self.adapter)
        path = self.adapter / "adapter_config.json"
        bad = dict(peft_type="OTHER", task_type="OTHER", r=8, lora_alpha=4, bias="all",
                   lora_dropout=0.1, target_modules=["lm_head"], lora_bias=True,
                   modules_to_save=["lm_head"], invocation_string="invoke",
                   alora_invocation_tokens=[1], rank_pattern={"q_proj": 2},
                   alpha_pattern={"v_proj": 1}, use_rslora=True, use_dora=True,
                   init_lora_weights="gaussian", use_qalora=True, trainable_token_indices=[2])
        for key, value in list(bad.items()) + [
            ("init_lora_weights", 1), ("use_rslora", 0), ("init_lora_weights", False),
            ("use_rslora", None), ("init_lora_weights", None), ("use_dora", None),
        ]:
            config = smoke_adapter_config()
            if value is None:
                del config[key]
            else:
                config[key] = value
            path.write_text(json.dumps(config), encoding="utf-8")
            with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                check(self.adapter, self.packages.load_file)
        self.assertEqual(self.packages.actions, [])

    def test_missing_b_leaves_an_unpaired_a_even_when_other_b_values_changed(self):
        check = self.smoke.check_adapter
        write_smoke_adapter(self.adapter)
        del self.packages.factors["base_model.model.model.layers.1.mlp.down_proj.lora_B.weight"]
        with self.assertRaises(ValueError):
            check(self.adapter, self.packages.load_file)

    def test_wrong_keys_shapes_types_and_nonfinite_factors_fail(self):
        check = self.smoke.check_adapter
        write_smoke_adapter(self.adapter)
        p = self.packages
        for bad in ("missing A", "extra head", "extra embedding", "transpose", "integer",
                    "NaN", "Infinity", "-Infinity"):
            p.factors = smoke_factors()
            name = next(iter(p.factors))
            first = p.factors[name]
            if bad == "missing A":
                del p.factors[name]
            elif bad.startswith("extra"):
                p.factors[bad] = first
            elif bad == "transpose":
                first.shape = (32, 4)
            elif bad == "integer":
                first.is_floating_point = lambda: False
            else:
                first.values[-1][-1] = float(bad)
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                check(self.adapter, p.load_file)

    def test_all_zero_b_is_no_evidence_of_an_update(self):
        check = self.smoke.check_adapter
        write_smoke_adapter(self.adapter)
        for key, tensor in self.packages.factors.items():
            if ".lora_B." in key:
                tensor.values = [[0.0] * 4 for _ in tensor.values]
        with self.assertRaises(ValueError):
            check(self.adapter, self.packages.load_file)


class SmokeConvertTests(unittest.TestCase):
    def setUp(self):
        self.smoke = read_smoke()
        folder = tempfile.TemporaryDirectory(prefix="convert test ")
        self.addCleanup(folder.cleanup)
        root = Path(folder.name).resolve()
        self.source = root / "llama.cpp"
        self.source.mkdir()
        self.converter = self.source / "convert_lora_to_gguf.py"
        self.converter.touch()
        self.python = root / "convert env" / "python.exe"
        self.base, self.adapter = root / "source model", root / "run adapter"
        self.output = root / "result file.gguf"
        self.paths = self.python, self.source, self.base, self.adapter, self.output

    def test_converter_uses_only_the_second_interpreter_and_explicit_local_paths(self):
        def run(args, *, timeout):
            self.output.write_bytes(b"GGUF")
            return smoke_result([])

        invoke = Mock(side_effect=run)
        self.smoke.convert(*self.paths, invoke)
        self.assertEqual(invoke.mock_calls, [call([
            str(self.python), str(self.converter), "--base", str(self.base),
            "--outfile", str(self.output), str(self.adapter),
        ], timeout=300)])

    def test_nonzero_converter_exit_fails_even_with_a_new_file(self):
        def failed(args, *, timeout):
            self.output.write_bytes(b"GGUF")
            return SimpleNamespace(returncode=1, stdout="success", stderr="")

        with self.assertRaises(ValueError):
            self.smoke.convert(*self.paths, failed)
        self.assertTrue(self.output.is_file())

    def test_converter_must_make_a_new_nonempty_file_at_the_requested_path(self):
        convert = self.smoke.convert
        invoke = Mock(return_value=SimpleNamespace(returncode=0, stdout="success", stderr=""))
        with self.assertRaises(ValueError):
            convert(*self.paths, invoke)

        def empty(args, *, timeout):
            self.output.touch()
            return smoke_result([])

        invoke.side_effect = empty
        with self.assertRaises(ValueError):
            convert(*self.paths, invoke)
        self.output.write_bytes(b"old")
        with self.assertRaises(ValueError):
            convert(*self.paths, invoke)
        self.assertEqual(invoke.call_count, 2)
        self.assertEqual(self.output.read_bytes(), b"old")


def smoke_gguf_values(factors, order=(0, 4, 1, 5, 2, 6, 3, 7)):
    # Explicit row order from the pinned Llama conversion, per head.
    values = {}
    for block in (0, 1):
        for site, target, _, _ in SMOKE_SITES:
            for part in ("A", "B"):
                name = f"base_model.model.model.layers.{block}.{site}.lora_{part}.weight"
                rows = [row.copy() for row in factors[name]]
                if part == "B" and target in ("attn_q", "attn_k"):
                    rows = [rows[i + j] for i in (0, 8, 16, 24) for j in order]
                values[f"blk.{block}.{target}.weight.lora_{part.lower()}"] = rows
    return values


class SmokeReader:
    def __init__(self, test, source, output, matrices):
        self.test = test
        self.output = output
        self.folder = source / "gguf-py"
        self.calls = []
        self.mapping = Mock(spec_set=["close"])
        kind = SimpleNamespace(UINT32="u32", UINT64="u64", STRING="str", FLOAT32="f32")
        self.gguf = SimpleNamespace(
            __file__=str(self.folder / "gguf" / "__init__.py"), GGUFValueType=kind,
            GGMLQuantizationType=SimpleNamespace(F32="F32"),
            Keys=SimpleNamespace(Adapter=SimpleNamespace(
                ALORA_INVOCATION_TOKENS="adapter.alora.invocation_tokens")),
        )
        self.module = SimpleNamespace(__file__=str(self.folder / "gguf" / "gguf_reader.py"),
                                      GGUFReader=self.open)
        self.fields = {
            key: SimpleNamespace(types=[field_type], contents=lambda v=value: v)
            for key, field_type, value in (
                ("GGUF.version", "u32", 3), ("GGUF.tensor_count", "u64", 28),
                ("general.type", "str", "adapter"), ("general.architecture", "str", "llama"),
                ("adapter.type", "str", "lora"), ("adapter.lora.alpha", "f32", 8.0),
            )
        }
        self.data = SimpleNamespace(_mmap=self.mapping)
        self.data_offset, self.alignment = 256, 32
        self.tensors = []
        offset = self.data_offset
        for name, rows in matrices.items():
            height, width = len(rows), len(rows[0])
            data = SimpleNamespace(shape=(height, width), tolist=lambda r=rows: r)
            size = height * width
            self.tensors.append(SimpleNamespace(
                name=name, shape=(width, height), data=data, tensor_type="F32",
                n_bytes=size * 4, n_elements=size, data_offset=offset,
            ))
            offset += size * 4
        self.tensors.reverse()

    def load(self, name):
        self.test.assertEqual(sys.path[0], str(self.folder))
        self.calls.append(name)
        return {"gguf": self.gguf, "gguf.gguf_reader": self.module}[name]

    def open(self, path, *, mode):
        self.test.assertEqual((path, mode), (self.output, "r"))
        self.calls.append("open")
        return self


class SmokeGgufTests(unittest.TestCase):
    def setUp(self):
        self.smoke = read_smoke()
        folder = tempfile.TemporaryDirectory(prefix="reader test ")
        self.addCleanup(folder.cleanup)
        root = Path(folder.name).resolve()
        self.source, self.output = root / "local source", root / "result file.gguf"
        self.output.write_bytes(b"GGUF" + bytes(252 + 17408))
        self.factors = {k: t.values for k, t in smoke_factors().items()}
        self.matrices = smoke_gguf_values(self.factors)
        self.reader = SmokeReader(self, self.source, self.output, self.matrices)

    def read(self):
        before = sys.path.copy()
        self.reader.mapping.reset_mock()
        self.reader.calls.clear()
        try:
            return self.smoke.read_gguf(self.source, self.output, self.reader.load)
        finally:
            self.assertEqual(sys.path, before)
            if "open" in self.reader.calls:
                self.assertEqual(self.reader.mapping.mock_calls, [call.close()])

    def test_reads_pinned_source_in_read_only_mode_and_checks_every_factor(self):
        values = self.read()
        self.assertEqual(self.reader.calls, ["gguf", "gguf.gguf_reader", "open"])
        self.assertEqual(len(values), 28)
        self.assertEqual(sum(len(row) for matrix in values.values() for row in matrix), 4352)
        self.assertEqual(values, self.matrices)
        self.assertTrue(self.smoke.matches(values, self.factors))

    def test_wrong_magic_or_a_reader_from_another_tree_fails(self):
        read = self.smoke.read_gguf
        for module in (self.reader.gguf, self.reader.module):
            with patch.object(module, "__file__", str(self.source / "other.py")):
                with self.assertRaises(ValueError):
                    self.read()
            self.assertNotIn("open", self.reader.calls)
        self.output.write_bytes(b"wrong" + bytes(18000))
        with self.assertRaises(ValueError):
            read(self.source, self.output, self.reader.load)

    def test_missing_wrong_or_mistyped_metadata_and_invocation_tokens_fail(self):
        fields = self.reader.fields
        for key, field in list(fields.items()):
            for bad in ("missing", "type", "value"):
                with self.subTest(key=key, bad=bad), patch.dict(fields):
                    if bad == "missing":
                        del fields[key]
                    else:
                        fields[key] = SimpleNamespace(
                            types=["wrong"] if bad == "type" else field.types,
                            contents=field.contents if bad == "type" else lambda: 0,
                        )
                    with self.assertRaises(ValueError):
                        self.read()
        fields["adapter.alora.invocation_tokens"] = SimpleNamespace(contents=lambda: [1])
        with self.assertRaises(ValueError):
            self.read()
        self.reader.mapping.close.assert_called_once_with()

    def test_duplicate_missing_extra_and_unexpected_names_fail(self):
        tensors = self.reader.tensors
        for bad in (tensors[1:], tensors + tensors[:1], tensors[1:] + tensors[1:2]):
            with patch.object(self.reader, "tensors", bad), self.assertRaises(ValueError):
                self.read()
        with patch.object(tensors[0], "name", "other"), self.assertRaises(ValueError):
            self.read()

    def test_type_shape_alignment_bounds_overlap_and_payload_sizes_are_checked(self):
        tensor, other = self.reader.tensors[:2]
        for attr, bad in (
            ("tensor_type", "F16"), ("shape", tensor.data.shape), ("n_elements", 1),
            ("n_bytes", tensor.n_bytes - 4), ("data_offset", other.data_offset),
            ("data_offset", 224), ("data_offset", tensor.data_offset - 1),
            ("data_offset", tensor.data_offset + 32),
        ):
            with self.subTest(attr=attr, bad=bad), patch.object(tensor, attr, bad):
                with self.assertRaises(ValueError):
                    self.read()
        with patch.object(tensor.data, "shape", tensor.shape), self.assertRaises(ValueError):
            self.read()
        for attr, bad in (("alignment", 0), ("alignment", 3), ("data_offset", 255)):
            with patch.object(self.reader, attr, bad), self.assertRaises(ValueError):
                self.read()

    def test_nonfinite_values_and_read_or_close_errors_cannot_pass(self):
        for value in (math.nan, math.inf, -math.inf):
            self.matrices["blk.0.ffn_gate.weight.lora_a"][3][30] = value
            with self.assertRaises(ValueError):
                self.read()
        self.matrices["blk.0.ffn_gate.weight.lora_a"][3][30] = 1.0
        with patch.object(self.reader.tensors[0].data, "tolist", side_effect=OSError()):
            with self.assertRaises(OSError):
                self.read()
        self.reader.mapping.close.side_effect = OSError()
        with self.assertRaises(OSError):
            self.read()

    def test_one_changed_finite_value_in_any_of_the_28_factors_fails(self):
        matches = self.smoke.matches
        for name, rows in self.matrices.items():
            saved = rows[-1][-1]
            rows[-1][-1] = -0.5
            with self.subTest(name=name):
                self.assertFalse(matches(self.matrices, self.factors))
            rows[-1][-1] = saved
        for bad in ({}, dict(self.matrices, extra=[])):
            self.assertFalse(matches(bad, self.factors))

    def test_missing_or_inverse_query_and_key_permutations_fail(self):
        matches = self.smoke.matches
        for order in (range(8), (0, 2, 4, 6, 1, 3, 5, 7)):
            wrong = smoke_gguf_values(self.factors, order)
            self.assertFalse(matches(wrong, self.factors))
            for name, rows in wrong.items():
                if rows != self.matrices[name]:
                    with self.subTest(name=name), patch.dict(self.matrices, {name: rows}):
                        self.assertFalse(matches(self.matrices, self.factors))


class SmokeWrapperTests(unittest.TestCase):
    def test_one_ps7_process_receives_the_literal_and_separate_arguments(self):
        source = SMOKE_TOOL.read_text(encoding="ascii")
        before, body = source.split("$program = @'\n")
        program, after = body.split("\n'@\n")
        self.assertTrue(before.startswith("#Requires -Version 7.4\n"), "Missing PS 7 wrapper")
        self.assertEqual(source.count("\n$program = @'\n"), 1)
        self.assertEqual(source.count("\n'@\n"), 1)
        self.assertIn("[switch]$Cpu", before)
        self.assertIn("[Parameter(Mandatory)][string]$Source", before)
        self.assertIn(r'[string]$TrainPython = "$env:LOCALAPPDATA\Forge\train\env\Scripts\python.exe"',
                      before)
        self.assertIn(r'[string]$ConvertPython = "$env:LOCALAPPDATA\Forge\train\convert\Scripts\python.exe"',
                      before)
        self.assertIn("$ErrorActionPreference = 'Stop'", before)
        self.assertIn("$mode = if ($Cpu) { 'cpu' } else { 'gpu' }", after)
        self.assertIn("$info.FileName = $TrainPython", after)
        self.assertIn("$info.UseShellExecute = $false", after)
        self.assertIn("$info.Environment.Clear()", after)
        for key in ("HF_HUB_OFFLINE", "HF_HUB_DISABLE_IMPLICIT_TOKEN", "HF_HUB_DISABLE_TELEMETRY",
                    "PYTHONUTF8", "PYTHONNOUSERSITE"):
            self.assertIn("'" + key + "'", after)
        self.assertIn("'-I', '-B', '-X', 'utf8', '-',", after)
        self.assertIn("$PSCommandPath, $Source, $TrainPython, $ConvertPython, $mode", after)
        self.assertIn("$info.ArgumentList.Add($value)", after)
        self.assertIn("$process.StartInfo = $info", after)
        self.assertEqual(after.count("$process.Start()"), 1)
        self.assertIn("if (-not $process.Start())", after)
        self.assertIn("$process.StandardInput.WriteAsync($program).Wait(30000)", after)
        self.assertIn("$process.StandardInput.Close()", after)
        self.assertIn("$process.StandardOutput.ReadToEndAsync()", after)
        self.assertIn("$process.StandardError.ReadToEndAsync()", after)
        self.assertIn("$process.WaitForExit(1500000)", after)
        self.assertIn("$process.Kill($true)", after)
        self.assertIn("$code = $process.ExitCode", after)
        self.assertIn("catch {", after)
        self.assertIn("$code = 1", after)
        self.assertTrue(after.rstrip().endswith("exit $code"))
        self.assertNotRegex(before + after, r"(?i)Start-Process|Invoke-Expression|"
                            r"\.Arguments\s*=|\$env:\w+\s*=|Set-Content|Out-File|\.ps1\b")
        self.assertIn('if __name__ == "__main__":', program)
        self.assertIn("sys.argv[1:]", program)
        self.assertIn("raise SystemExit(code)", program)
        self.assertNotRegex(program, r"(?m)^\s*assert\b")


class SmokeJob:
    """Supply every external operation. Never follow a recorded command."""

    def __init__(self, test, cpu=True, fault=""):
        self.test = test
        self.smoke = test.smoke
        self.cpu, self.fault = cpu, fault
        self.events, self.commands, self.caches = [], [], []
        self.env = {"SYSTEMROOT": "system", "WINDIR": "windows"}
        self.versions = dict(torch="2.13.0+cpu" if cpu else "2.13.0+cu130", peft="0.22.0",
                             transformers="5.27.1", tokenizers="0.23.3", safetensors="0.8.0",
                             pyarrow="26.0.1")
        self.args = [str(SMOKE_TOOL), str(test.source), str(test.train), str(test.convert),
                     "cpu" if cpu else "gpu"]

    @contextmanager
    def temporary(self, *, prefix):
        self.events.append("create")
        with tempfile.TemporaryDirectory(prefix=prefix, dir=self.test.root) as folder:
            self.root = Path(folder)
            self.test.assertIn(" ", self.root.name)
            self.base = self.root / "base model"
            self.data = self.root / "pairs.jsonl"
            self.adapter = self.root / "adapter"
            self.output = self.root / "adapter.gguf"
            self.packages = SmokePackages(self.test, self.base, self.adapter)
            try:
                yield folder
            finally:
                self.events.append("cleanup")
        if self.fault == "cleanup":
            raise OSError("private detail")

    def check_env(self, env, hide_gpu):
        required = {"HF_HUB_OFFLINE", "HF_HUB_DISABLE_IMPLICIT_TOKEN", "HF_HUB_DISABLE_TELEMETRY",
                    "DO_NOT_TRACK", "PYTHONUTF8", "PYTHONNOUSERSITE", "PYTHONDONTWRITEBYTECODE"}
        self.test.assertTrue(all(env[key] == "1" for key in required))
        keys = required | {"SYSTEMROOT", "WINDIR", "HF_HOME", "HF_HUB_CACHE",
                           "TMP", "TEMP", "USERPROFILE", "HOME"}
        if hide_gpu:
            keys.add("CUDA_VISIBLE_DEVICES")
            self.test.assertEqual(env["CUDA_VISIBLE_DEVICES"], "-1")
        keys.add("USERNAME")
        self.test.assertEqual(set(env), keys)
        self.test.assertTrue(env["USERNAME"] == "smoke")
        self.test.assertEqual((env["SYSTEMROOT"], env["WINDIR"]), ("system", "windows"))
        for key in ("TMP", "TEMP", "USERPROFILE", "HOME", "HF_HOME", "HF_HUB_CACHE"):
            self.test.assertIn(self.root, Path(env[key]).parents)
        cache = Path(env["HF_HUB_CACHE"])
        self.test.assertNotIn(cache, self.caches)
        self.test.assertEqual(list(cache.iterdir()), [])
        self.caches.append(cache)
        (cache / "used").touch()

    def load(self, name):
        if not self.packages.loads:
            self.check_env(self.env, True)
            self.events.append("fixture")
            if self.fault == "fixture":
                raise RuntimeError("private detail")
        return self.packages.load(name)

    def version(self, name):
        if self.fault == "version":
            return "private detail"
        return self.versions[name]

    def run(self, command, *, cwd, env, timeout, input, capture_output, encoding, shell, check):
        self.test.assertEqual(cwd, self.root)
        self.test.assertIs(capture_output, True)
        self.test.assertIs(shell, False)
        self.test.assertIs(check, False)
        self.test.assertEqual(encoding, "utf-8")
        step = len(self.commands)
        self.commands.append(command)
        self.test.assertEqual(timeout, (600, 300, 120)[step])
        self.check_env(env, step != 0 or self.cpu)
        if step == 0:
            self.events.append("training")
            self.test.assertEqual(input, "")
            trainer = SMOKE_TOOL.parents[1] / "train" / "forge_train.py"
            self.test.assertEqual(command, self.smoke.trainer_command(
                self.test.train, trainer, self.base, self.data, self.adapter, self.cpu))
            self.test.assertTrue(self.data.is_file())
            self.test.assertFalse(self.adapter.exists())
            if self.fault == "start":
                raise OSError("private detail")
            if self.fault == "timeout":
                raise TimeoutError("private detail")
            if self.fault != "missing adapter":
                write_smoke_adapter(self.adapter)
            if self.fault == "bad adapter":
                self.packages.factors.popitem()
            events = smoke_events(self.adapter, self.cpu)
            if self.fault == "events":
                events.pop()
            return smoke_result(events, code=int(self.fault == "trainer exit"),
                                stderr="private detail")
        if step == 1:
            self.events.append("conversion")
            self.test.assertEqual(input, "")
            self.test.assertEqual(self.packages.actions[-1], "read adapter")
            self.test.assertEqual(command, [
                str(self.test.convert), str(self.test.source / "convert_lora_to_gguf.py"),
                "--base", str(self.base), "--outfile", str(self.output), str(self.adapter),
            ])
            if self.fault != "missing result":
                self.output.write_bytes(b"GGUF" + bytes(252 + 17408))
            return smoke_result([], code=int(self.fault == "converter exit"))
        self.events.append("inspection")
        self.test.assertEqual(command, [str(self.test.convert), "-I", "-B", "-X", "utf8", "-",
                                        "inspect", str(self.test.source), str(self.output)])
        literal = SMOKE_TOOL.read_text(encoding="ascii").split("$program = @'\n")[1].split("\n'@\n")[0]
        self.test.assertEqual(input, literal)
        factors = {k: t.values for k, t in self.packages.factors.items()}
        matrices = smoke_gguf_values(factors)
        if self.fault == "changed":
            matrices["blk.0.ffn_up.weight.lora_a"][0][0] = 9.0
        reader = SmokeReader(self.test, self.test.source, self.output, matrices)
        if self.fault == "bad metadata":
            del reader.fields["adapter.type"]
        denied = Mock(side_effect=AssertionError("Unexpected operation during inspection"))
        code, text = self.smoke.entry(command[6:], reader.load, denied, denied, denied, env)
        denied.assert_not_called()
        reader.mapping.close.assert_called_once_with()
        if self.fault == "inspection exit":
            code = 1
        if self.fault == "malformed":
            text = "private detail"
        return SimpleNamespace(stdout=text, stderr="private detail", returncode=code)

    def execute(self):
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            result = self.smoke.entry(self.args, self.load, self.run, self.temporary,
                                      self.version, self.env)
        self.test.assertEqual((out.getvalue(), err.getvalue()), ("", ""))
        if self.events:
            self.test.assertFalse(self.root.exists())
        return result


class SmokeControllerTests(unittest.TestCase):
    def setUp(self):
        self.smoke = read_smoke()
        if not hasattr(self.smoke, "entry"):
            self.fail("Missing in-memory smoke entry")
        folder = tempfile.TemporaryDirectory(prefix="job test ")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()
        self.train = self.root / "train python.exe"
        self.convert = self.root / "convert python.exe"
        self.train.touch()
        self.convert.touch()
        self.source = self.root / "sparse source"
        self.pins = {}
        self.paths = []
        for name in ("convert_lora_to_gguf.py", "conversion/llama.py", "gguf-py/gguf/gguf_reader.py",
                     "conversion/__init__.py", "gguf-py/gguf/__init__.py"):
            path = self.source / name
            path.parent.mkdir(parents=True, exist_ok=True)
            # Non-script markers in place of the three source blobs and package files.
            marker = b"\0" + name.encode("ascii")
            path.write_bytes(marker + b"\r\n")
            self.paths.append(path)
            if path.name != "__init__.py":
                self.pins[name] = hashlib.sha256(marker + b"\n").hexdigest()
        self.sentinel = self.root / "caller file"
        self.sentinel.write_bytes(b"keep")

    def test_three_source_files_are_pinned_before_loading_any_package(self):
        self.assertEqual(self.smoke.PINS, {
            "convert_lora_to_gguf.py": "9d278b02b1a7a848372f893015c078d150b5c0590859310c1a133440e772ff95",
            "conversion/llama.py": "9bfa155bc5439619813202130757dc07623dd6f21928a59f129ff295e2355a3d",
            "gguf-py/gguf/gguf_reader.py": "d665e1b9f909688a8cea7a78e1012df6ed253ceb9c068241ce498ba646806e34",
        })
        job = SmokeJob(self)
        self.assertEqual(job.execute(), (1, "setup failed - source pin mismatch"))
        self.assertEqual(job.events, [])
        for name in self.pins:
            with self.subTest(file=name), patch.dict(self.smoke.PINS, self.pins):
                self.smoke.PINS[name] = "0" * 64
                job = SmokeJob(self)
                self.assertEqual(job.execute(), (1, "setup failed - source pin mismatch"))
                self.assertEqual(job.events, [])

    def test_requires_the_fixed_trainer_distinct_files_and_local_source(self):
        with patch.dict(self.smoke.PINS, self.pins):
            for index, bad in ((0, self.root / "tools" / SMOKE_TOOL.name), (1, self.root),
                               (2, self.root), (3, self.train), (3, self.root / "missing"),
                               (4, "unknown")):
                job = SmokeJob(self)
                job.args[index] = str(bad)
                with self.subTest(index=index, value=bad):
                    code, text = job.execute()
                    self.assertEqual(code, 1)
                    self.assertTrue(text.startswith("setup failed - "))
                    self.assertEqual(job.events, [])
            for path in self.paths:
                content = path.read_bytes()
                path.unlink()
                try:
                    job = SmokeJob(self)
                    with self.subTest(file=path.name):
                        self.assertEqual(job.execute()[0], 1)
                        self.assertEqual(job.events, [])
                finally:
                    path.write_bytes(content)

    def test_runs_both_modes_with_isolated_caches_and_a_small_summary(self):
        roots = []
        for cpu in (True, False):
            job = SmokeJob(self, cpu)
            with patch.dict(self.smoke.PINS, self.pins):
                code, text = job.execute()
            self.assertEqual((code, job.events), (0, [
                "create", "fixture", "training", "conversion", "inspection", "cleanup",
            ]), text)
            self.assertEqual(len(job.commands), 3)
            self.assertEqual(len(job.caches), 4)
            self.assertEqual(job.commands[0][-1] == "--cpu", cpu)
            self.assertNotIn(job.root, roots)
            roots.append(job.root)
            for part in (["CPU" if cpu else "GPU", "Python", "steps=3", "losses=2,1.2345,3.5",
                          "adapter=28", "nonzero B", "GGUF=28", "4352", "17408", "F32"]
                         + list(job.versions.values())):
                self.assertIn(part, text)
            self.assertLess(len(text), 400)
            self.assertNotRegex(text, r"private|question|[/\\\r\n]|SYSTEMROOT|HF_HOME")
            self.assertEqual(self.sentinel.read_bytes(), b"keep")

    def test_first_failure_aborts_later_stages_and_never_exposes_raw_output(self):
        stages = ["create", "fixture", "training", "conversion", "inspection"]
        for fault, stage, count in (
            ("fixture", "fixture", 0), ("version", "fixture", 0),
            ("start", "training", 1), ("timeout", "training", 1),
            ("trainer exit", "training", 1), ("events", "training", 1),
            ("missing adapter", "adapter", 1), ("bad adapter", "adapter", 1),
            ("converter exit", "conversion", 2), ("missing result", "conversion", 2),
            ("bad metadata", "inspection", 3), ("malformed", "inspection", 3),
            ("changed", "inspection", 3), ("cleanup", "cleanup", 3),
        ):
            with self.subTest(fault=fault), patch.dict(self.smoke.PINS, self.pins):
                job = SmokeJob(self, cpu=False, fault=fault)
                code, text = job.execute()
                self.assertEqual(code, 1)
                self.assertTrue(text.startswith(stage + " failed - "), text)
                self.assertNotRegex(text, r"private|question|steps=|[/\\\r\n]|SYSTEMROOT|HF_HOME")
                self.assertLess(len(text), 100)
                self.assertEqual(job.events, stages[:count + 2] + ["cleanup"])
                self.assertEqual(len(job.commands), count)
                self.assertEqual(self.sentinel.read_bytes(), b"keep")

    def test_inspection_exit_overrides_a_complete_matching_result(self):
        job = SmokeJob(self, fault="inspection exit")
        with patch.dict(self.smoke.PINS, self.pins):
            self.assertEqual(job.execute(), (1, "inspection failed - reader exit"))
        self.assertEqual(job.events[-2:], ["inspection", "cleanup"])

    def test_keeps_only_known_failure_reasons_and_hides_child_text(self):
        for fault, expected in (
            ("timeout", "training failed - timeout"),
            ("start", "training failed - system error"),
            ("malformed", "inspection failed - invalid JSON"),
            ("bad metadata", "inspection failed - wrong GGUF metadata"),
            ("inspection exit", "inspection failed - reader exit"),
        ):
            job = SmokeJob(self, fault=fault)
            run = job.run

            def invoke(*args, **kwargs):
                result = run(*args, **kwargs)
                if fault == "inspection exit" and len(job.commands) == 3:
                    result.stdout = "inspection failed - private detail"
                return result

            job.run = invoke
            with self.subTest(fault=fault), patch.dict(self.smoke.PINS, self.pins):
                self.assertEqual(job.execute(), (1, expected))

    def test_false_from_the_inspector_cannot_stand_for_a_zero_factor(self):
        job = SmokeJob(self)
        run = job.run

        def invoke(*args, **kwargs):
            result = run(*args, **kwargs)
            if len(job.commands) == 1:
                key = "base_model.model.model.layers.0.self_attn.q_proj.lora_A.weight"
                job.packages.factors[key].values[0][0] = 0.0
            if len(job.commands) == 3:
                matrices = json.loads(result.stdout)
                matrices["blk.0.attn_q.weight.lora_a"][0][0] = False
                result.stdout = json.dumps(matrices)
            return result

        job.run = invoke
        with patch.dict(self.smoke.PINS, self.pins):
            self.assertEqual(job.execute(), (1, "inspection failed - GGUF values differ"))

    def test_fixture_exceptions_name_only_the_failed_operation(self):
        cases = (
            ("prepare model", lambda p: (p.modules["torch"], "manual_seed")),
            ("create model config", lambda p: (p.modules["transformers"], "LlamaConfig")),
            ("create model", lambda p: (p.modules["transformers"], "LlamaForCausalLM")),
            ("save model", lambda p: (p.model, "save_pretrained")),
            ("build vocabulary", lambda p: (p.modules["tokenizers"].models, "WordLevel")),
            ("create tokenizer", lambda p: (p.modules["transformers"], "PreTrainedTokenizerFast")),
            ("save tokenizer", lambda p: (p.fast, "save_pretrained")),
            ("reopen base config", lambda p: (p.config_class, "from_pretrained")),
            ("read base weights", lambda p: (p.modules["safetensors.torch"], "load_file")),
            ("reopen tokenizer", lambda p: (p.auto, "from_pretrained")),
            ("read vocabulary", lambda p: (p.reopened, "get_vocab")),
            ("render chat", lambda p: (p.reopened, "apply_chat_template")),
            ("encode chat", lambda p: (p.reopened, "encode")),
        )
        for cpu in (True, False):
            for operation, target in cases:
                with self.subTest(cpu=cpu, operation=operation):
                    self.check_fixture_exception(cpu, operation, target)

    def check_fixture_exception(self, cpu, operation, target):
        job = SmokeJob(self, cpu)
        private = "unlisted package detail"
        error = OSError if operation == "read base weights" else RuntimeError
        failed = Mock(side_effect=error(private))

        @contextmanager
        def temporary(*, prefix):
            with SmokeJob.temporary(job, prefix=prefix) as folder:
                owner, name = target(job.packages)
                with patch.object(owner, name, failed):
                    yield folder

        with patch.dict(self.smoke.PINS, self.pins), patch.object(job, "temporary", temporary):
            code, text = job.execute()
        self.assertEqual(failed.call_count, 1)
        self.assertEqual(job.events, ["create", "fixture", "cleanup"])
        self.assertFalse(job.commands)
        self.assertEqual(code, 1)
        self.assertFalse(private in text)
        self.assertTrue(text == "fixture failed - " + operation)

    def test_fixture_read_failure_keeps_a_specific_validation_reason(self):
        for raw, expected in ((b"\xff", "read base config"), (b"{}", "wrong architecture")):
            job = SmokeJob(self)

            def save(base, *, safe_serialization):
                job.packages.save_model(base, safe_serialization=safe_serialization)
                (base / "config.json").write_bytes(raw)

            def load(name):
                job.packages.model.save_pretrained.side_effect = save
                return SmokeJob.load(job, name)

            with self.subTest(reason=expected), patch.dict(self.smoke.PINS, self.pins):
                with patch.object(job, "load", load):
                    code, text = job.execute()
                self.assertEqual(job.events, ["create", "fixture", "cleanup"])
                self.assertFalse(job.commands)
                self.assertEqual(code, 1)
                self.assertTrue(text == "fixture failed - " + expected)

    def test_fixture_pair_write_failure_does_not_reach_training(self):
        job = SmokeJob(self)
        original = Path.open
        failed = Mock(side_effect=OSError("unlisted package detail"))

        def open_file(path, *args, **kwargs):
            if path == getattr(job, "data", None):
                return failed(*args, **kwargs)
            return original(path, *args, **kwargs)

        with patch.dict(self.smoke.PINS, self.pins), patch.object(Path, "open", open_file):
            code, text = job.execute()
        failed.assert_called_once_with("x", encoding="utf-8", newline="\n")
        self.assertFalse(job.commands)
        self.assertEqual(job.events, ["create", "fixture", "cleanup"])
        self.assertEqual(code, 1)
        self.assertTrue(text == "fixture failed - write pairs")

    def test_fixture_diagnostics_end_before_training_in_both_modes(self):
        for cpu in (True, False):
            for fault, reason in (("fixture", "fixture failed - load packages"),
                                  ("version", "fixture failed - bad package version"),
                                  ("trainer exit", "training failed - trainer exit"),
                                  ("", "")):
                job = SmokeJob(self, cpu, fault)
                with self.subTest(cpu=cpu, fault=fault), patch.dict(self.smoke.PINS, self.pins):
                    code, text = job.execute()
                    self.assertEqual(code, int(bool(fault)))
                    self.assertEqual(job.events[-1], "cleanup")
                    if fault:
                        self.assertTrue(text == reason)
                        self.assertEqual(len(job.commands), int(fault == "trainer exit"))
                    else:
                        mode = "CPU" if cpu else "GPU"
                        names = ("torch", "transformers", "peft", "tokenizers", "safetensors", "pyarrow")
                        versions = " ".join(f"{k}={job.versions[k]}" for k in names)
                        expected = (f"{mode} Python={sys.version.split()[0]} {versions} "
                                    "steps=3 losses=2,1.2345,3.5 adapter=28 nonzero B "
                                    "GGUF=28 4352 F32 values matched 17408 bytes")
                        self.assertTrue(text == expected)
                        self.assertEqual(len(job.commands), 3)

    def test_smoke_cache_name_in_offline_environments(self):
        sparse = dict(SYSTEMROOT="system", WINDIR="windows", TMP="prior", TEMP="prior",
                      HF_HUB_OFFLINE="1", HF_HUB_DISABLE_IMPLICIT_TOKEN="1", HF_HUB_DISABLE_TELEMETRY="1",
                      DO_NOT_TRACK="1", PYTHONUTF8="1", PYTHONNOUSERSITE="1", PYTHONDONTWRITEBYTECODE="1",
                      CUDA_VISIBLE_DEVICES="-1")
        supplied = dict(sparse, LOGNAME="first", USER="second", LNAME="third", USERNAME="fourth",
                        TORCHINDUCTOR_CACHE_DIR="other", TRITON_CACHE_DIR="other", XDG_CACHE_HOME="other",
                        HF_HOME="other", HF_HUB_CACHE="other", HOME="other", USERPROFILE="other",
                        CUDA_VISIBLE_DEVICES="7", UNRELATED="other")
        for case, source in (("sparse", sparse), ("supplied", supplied)):
            with tempfile.TemporaryDirectory(dir=self.root) as folder:
                job = SmokeJob(self, cpu=False)
                job.root = Path(folder)
                for stage in ("fixture", "training", "conversion", "inspection"):
                    with self.subTest(case=case, stage=stage):
                        hide_gpu = stage != "training"
                        parent = source.copy()
                        child = self.smoke.offline(job.root, stage, parent, hide_gpu)
                        self.assertTrue(parent == source)
                        job.check_env(child, hide_gpu)
                        home = job.root / stage
                        self.assertTrue(all(Path(child[k]) == home for k in
                                            ("HF_HOME", "HOME", "USERPROFILE", "TMP", "TEMP")))
                        self.assertTrue(Path(child["HF_HUB_CACHE"]) == home / "hub")
                        self.assertTrue("USERNAME" in child, "Missing USERNAME in offline environment")
                        order = ("LOGNAME", "USER", "LNAME", "USERNAME")
                        name = next((child[k] for k in order if child.get(k)), None)
                        self.assertTrue(name == "smoke")

    def test_smoke_cache_name_before_imports_and_child_calls(self):
        for cpu in (True, False):
            job = SmokeJob(self, cpu)
            seen = []

            def observe(env, hide_gpu):
                seen.append((Path(env["HF_HOME"]).name, hide_gpu, env.get("USERNAME") == "smoke"))
                SmokeJob.check_env(job, env, hide_gpu)

            with self.subTest(cpu=cpu), patch.dict(self.smoke.PINS, self.pins):
                with patch.object(job, "check_env", observe):
                    code, _ = job.execute()
                self.assertEqual(seen, [("fixture", True, True), ("training", cpu, True),
                                        ("conversion", True, True), ("inspection", True, True)])
                self.assertEqual(len(job.commands), 3)
                self.assertEqual(code, 0)


class JsonBlocks(io.RawIOBase):
    """Give one block per read. Refuse any read after the last one supplied."""

    def __init__(self, blocks):
        super().__init__()
        self.blocks = iter(blocks)
        self.requests = []

    def readable(self):
        return True

    def read(self, size=-1):
        self.requests.append(size)
        block = next(self.blocks, None)
        if self.closed or size <= 0 or block is None:
            raise AssertionError("Unexpected read")
        if isinstance(block, OSError):
            raise block
        if len(block) > size:
            raise AssertionError("Requested fewer bytes than the supplied block")
        return block


class JsonFileCase(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = Path(folder.name) / "my rows.jsonl"
        self.parquet = Mock(side_effect=AssertionError("Unexpected Parquet read"))
        self.addCleanup(self.parquet.assert_not_called)

    def read(self, count):
        return forge_train.read_rows(str(self.path), count, self.parquet)

    def accepted(self, data, count):
        self.path.write_bytes(data)
        try:
            rows = self.read(count)
        except (ValueError, RecursionError):
            raise self.failureException("Rejected a valid prefix") from None
        self.assertIs(type(rows), list)
        return rows

    def rejected(self, data, count, reason):
        self.path.write_bytes(data)
        with self.assertRaises(ValueError) as caught:
            self.read(count)
        error = caught.exception
        self.assertTrue(type(error) is ValueError and str(error) == reason, "Expected " + reason)


class JsonLineTests(JsonFileCase):
    @contextmanager
    def source(self, *blocks):
        self.path.touch()
        stream = JsonBlocks(blocks)

        def open_input(path, mode="r", *, encoding=None):
            self.assertTrue(path == self.path and not stream.closed)
            if mode == "rb" and encoding is None:
                return stream
            self.assertTrue(mode == "r" and encoding == "utf-8-sig")
            return io.TextIOWrapper(stream, encoding=encoding)

        with patch.object(Path, "open", autospec=True, side_effect=open_input) as opened:
            yield
        self.assertEqual(opened.call_count, 1)
        self.assertTrue(stream.closed)
        self.assertEqual(len(stream.requests), len(blocks))

    def test_invalid_utf8_in_the_same_block_only_matters_inside_the_limit(self):
        for case, end in enumerate((b"\n", b"\r", b"\r\n"), 1):
            data = b"{}" + end + b'{"unused":"\xff"}'
            with self.subTest(case=case, count=1):
                self.assertTrue(self.accepted(data, 1) == [{}])
            with self.subTest(case=case, count=2):
                self.rejected(data, 2, "Invalid UTF-8 on line 2.")

    def test_encoding_errors_name_the_physical_line(self):
        for case, tail in enumerate((b"\xfe", b'{"x":"\xc0\x80"}', b'{"x":"\xed\xa0\x80"}',
                                     b'{"x":"\xf0\x9f\x98'), 1):
            with self.subTest(case=case):
                self.rejected(b'\r\n{}\r \n' + tail, 2, "Invalid UTF-8 on line 4.")
        utf16 = b"\xff\xfe{\x00}\x00"
        self.rejected(utf16, 1, "Invalid UTF-8 on line 1.")

    def test_one_bom_only_at_byte_zero_and_no_trim_or_encoding_guess(self):
        bom = b"\xef\xbb\xbf"
        for case, data in enumerate((bom + bom + b"{}", b"{\x00}\x00", b"\x1c{}", b"{}\xc2\xa0"), 1):
            with self.subTest(case=case):
                self.rejected(data, 1, "Invalid JSON on line 1.")
        self.rejected(bom + b"{}\r" + bom + b"{}", 2, "Invalid JSON on line 2.")
        self.rejected(b"{}\n\n{", 2, "Invalid JSON on line 3.")

    def test_python_blank_lines_and_unicode_inside_an_unterminated_object(self):
        blanks = "\t\v\f\x1c\x1d\x1e\x1f \x85\xa0\u1680\u2000\u200a\u2028\u2029\u202f\u205f\u3000"
        value = " \u00e9\ufeff\x85\u2028\u2029\U0001f600 "
        data = '\ufeff\r' + blanks + '\r\n\n \t{"text":"' + value + '"} \t'
        self.assertTrue(self.accepted(data.encode("utf-8"), 9) == [{"text": value}])
        self.rejected(data.encode("utf-8") + b"\r[", 9, "Invalid JSON on line 5.")

    def test_short_reads_split_bom_character_and_crlf(self):
        head = '\ufeff{"text":"\U0001f600"}\r'.encode("utf-8")
        with self.source(*(head[i:i + 1] for i in range(len(head))), b"\n\r", b"\n\n{}", b""):
            self.assertTrue(self.read(3) == [{"text": "\U0001f600"}, {}])
        with self.source(b"{}\r", b"\n\n\r", b"x\n"):
            with self.assertRaises(ValueError) as caught:
                self.read(2)
            self.assertTrue(str(caught.exception) == "Invalid JSON on line 4.")

    def test_stop_on_cr_without_reading_again_even_at_the_maximum(self):
        with self.source(b"{}\r"):
            self.assertTrue(self.read(1) == [{}])
        with self.source(*([b"{}\n" * 1000] * 19), b"{}\n" * 999 + b"{}\r"):
            self.assertEqual(len(self.read(30000)), 20000)

    def test_input_error_before_the_limit_propagates_and_closes_the_stream(self):
        fault = OSError("Read failed")
        with self.source(b"{}\n{", fault):
            with self.assertRaises(OSError) as caught:
                self.read(2)
            self.assertIs(caught.exception, fault)

    def test_long_row_and_short_file_end(self):
        value = "  " + "abcd\u00e9" * 50000 + "  "
        data = ('{"text":"' + value + '"}\r{}').encode("utf-8")
        self.assertTrue(self.accepted(data, 200) == [{"text": value}, {}])
        self.assertTrue(self.accepted(b"\xef\xbb\xbf \n\r\n", 1) == [])

    def test_recipes_count_unusable_objects_without_replacement(self):
        for count in (1, 200, 2000, 20000):
            data = b"{}\n" * (count - 1) + b"\n{}\n"
            with self.subTest(count=count):
                rows = self.accepted(data + b'{"text":"next"}\n', count)
                self.assertEqual(len(rows), count)
                tokenizer = Tokenizer({})
                examples, skipped = forge_train.make_examples(rows, tokenizer, 2, "text", "text", None, None)
                self.assertTrue(not examples and skipped == count and not tokenizer.calls)
            with self.subTest(count=count, case=2):
                self.assertEqual(len(self.accepted(data + b"\xff", count)), count)

    def test_bad_object_on_line_20001_inside_and_outside_the_limit(self):
        prefix = b"{}\n" * 19999 + b"\n"
        bad = b'{"text":"ok",}'
        self.rejected(prefix + bad, 20000, "Invalid JSON on line 20001.")
        checked = prefix + b'{"text":"last"}\r'
        for case, tail in enumerate((bad, b"\n" + bad, b"\xff", b"\n\xff"), 1):
            with self.subTest(case=case):
                rows = self.accepted(checked + tail, 20000)
                self.assertTrue(len(rows) == 20000 and rows[-1] == {"text": "last"})

    def test_oversized_request_caps_only_json_lines(self):
        data = b"{}\n" * 20000
        self.assertEqual(len(self.accepted(data + b"{}", 20001)), 20000)
        self.assertEqual(len(self.accepted(data + b"{", 30000)), 20000)
        path = self.path.with_suffix(".parquet")
        path.touch()
        reader = Mock(return_value=[{}])
        self.assertTrue(forge_train.read_rows(path, 30000, reader) == [{}])
        reader.assert_called_once_with(path, 30000)

    def test_reopen_the_path_after_equal_size_and_date_edits(self):
        original = b'{"text":"a"}\n'
        self.assertTrue(self.accepted(original, 1) == [{"text": "a"}])
        facts = self.path.stat()
        for case, key in enumerate(("text", "next"), 1):
            with self.subTest(case=case):
                self.path.write_bytes(('{"' + key + '":"b"}\n').encode("ascii"))
                os.utime(self.path, ns=(facts.st_atime_ns, facts.st_mtime_ns))
                now = self.path.stat()
                self.assertTrue((now.st_size, now.st_mtime_ns) == (facts.st_size, facts.st_mtime_ns))
                self.assertTrue(self.read(1) == [{key: "b"}])


# Shared JSON Lines cases. Each line follows the first object and a blank line.
JSON_PREFIX = b'\xef\xbb\xbf{"text":"first"}\r\n\x1c\r'
JSON_CASES = (
    r'{"text":"\ud83d\ude00","unused":["\u0000"]}',
    r'{"text":"\\ud83d","unused":"\"}][{\\","copy":"ok"}',
    r'{"text":"first","\u0074ext":"last","Text":"other"}',
    r'{"text":"ok","unused":-42,"n":1.5e-3}',
    r'{"text":"\ud83d"}',
    r'{"text":"ok","unused":{"bad":["\ude00"]}}',
    r'{"text":"ok","unused":{"\ud83d":0}}',
    r'{"text":"ok","unused":["\ud83d"],"unused":1}',
    r'{"text":"ok","unused":"\ud83dX\ude00"}',
    r'{"text":"ok","unused":NaN}',
    r'{"text":"ok","unused":Infinity}',
    r'{"text":"ok","unused":-Infinity}',
    r'{"text":"ok",}',
    r'["text"]',
    r'{"text":"ok"} {"text":"more"}',
    r'{"text":"ok","unused":{"x":"\udc00","x":0}}',
)
DEPTH_ERROR = "Line 3 has more than 64 levels of objects and lists."
INTEGER_ERROR = "Line 3 has a whole number with more than 4,300 digits."
PAIR_ERROR = "Line 3 has an incomplete Unicode escape pair. Replace it with the full character."
SYNTAX_ERROR = "Invalid JSON on line 3."
OBJECT_ERROR = "Expected a JSON object on line 3."


def long_json_cases():
    digits = "7" * 4301
    middle = (
        "[" * 63 + "0" + "]" * 63, "[" * 64 + "0" + "]" * 64,
        "-" + digits[:-1], "-" + digits, '"' + digits + '"',
        "-" + digits + ".0", "-" + digits + "e0",
    )
    return tuple('{"text":"ok","unused":' + item + ',"unused":0}' for item in middle)


class JsonObjectTests(JsonFileCase):
    def row(self, line):
        rows = self.accepted(JSON_PREFIX + line.encode("ascii"), 2)
        self.assertTrue(len(rows) == 2 and rows[0] == {"text": "first"})
        self.assertIs(type(rows[1]), dict)
        return rows[1]

    def invalid(self, line, reason):
        self.rejected(JSON_PREFIX + line.encode("ascii"), 2, reason)

    def test_shared_line_counts_lengths_and_digests(self):
        for lines, count, size, digest in (
            (JSON_CASES, 16, 554, "caf76633e38f61e2b0f3a3dbbe6037920fdcee59969e467e114c08792453debf"),
            (long_json_cases(), 7, 22015, "fb8050d2a4d398943c850e05b875c7545eeab4240301a45a25eb305ec139d2ed"),
        ):
            data = ("\n".join(lines) + "\n").encode("ascii")
            self.assertEqual((len(lines), len(data), hashlib.sha256(data).hexdigest()), (count, size, digest))

    def test_shared_literal_lines(self):
        results = (
            {"text": "\U0001f600", "unused": ["\x00"]},
            {"text": r"\ud83d", "unused": '"}][{\\', "copy": "ok"},
            {"text": "last", "Text": "other"},
            {"text": "ok", "unused": -42, "n": 0.0015},
            PAIR_ERROR, PAIR_ERROR, PAIR_ERROR, PAIR_ERROR, PAIR_ERROR,
            SYNTAX_ERROR, SYNTAX_ERROR, SYNTAX_ERROR, SYNTAX_ERROR, OBJECT_ERROR, SYNTAX_ERROR, PAIR_ERROR,
        )
        for case, (line, expected) in enumerate(zip(JSON_CASES, results, strict=True), 1):
            with self.subTest(case=case):
                if isinstance(expected, str):
                    self.invalid(line, expected)
                else:
                    self.assertTrue(list(self.row(line).items()) == list(expected.items()))

    def test_shared_long_lines_before_duplicate_removal(self):
        failures = {2: DEPTH_ERROR, 4: INTEGER_ERROR}
        for case, line in enumerate(long_json_cases(), 1):
            with self.subTest(case=case):
                if case in failures:
                    self.invalid(line, failures[case])
                else:
                    row = self.row(line)
                    self.assertTrue(list(row.items()) == [("text", "ok"), ("unused", 0)])
                    self.assertIs(type(row["unused"]), int)

    def test_nested_objects_count_the_root_and_ignore_quoted_delimiters(self):
        value = '"\\' + "[{" * 100 + '\\"' + "}]" * 100 + "\\"
        inside = json.dumps(value)
        line = '{"x":' * 64 + inside + "}" * 64
        node = self.row(line)
        for _ in range(64):
            self.assertTrue(type(node) is dict and list(node) == ["x"])
            node = node["x"]
        self.assertTrue(node == value)
        too_deep = '{"x":' + line + "}"
        self.invalid(too_deep, DEPTH_ERROR)

    def test_mixed_containers_are_checked_before_python_recursion(self):
        for case, levels in enumerate((32, 1200), 1):
            with self.subTest(case=case):
                line = '{"x":[' * levels + "{}" + "]}" * levels
                try:
                    self.invalid(line, DEPTH_ERROR)
                except RecursionError:
                    raise self.failureException("Nesting reached the runtime limit") from None

    def test_integer_tokens_keep_their_type_and_count_digits_without_sign(self):
        digits = "7" * 4300
        magnitude = (10 ** 4300 - 1) // 9 * 7
        for case, (sign, expected) in enumerate((("", magnitude), ("-", -magnitude)), 1):
            with self.subTest(case=case):
                token = sign + digits
                row = self.row('{"text":' + token + "}")
                self.assertTrue(type(row["text"]) is int and row["text"] == expected)
                self.assertTrue(forge_train.make_messages(row, "text", "text", None, None) is None)
                too_long = '{"unused":[' + token + "7]}"
                self.invalid(too_long, INTEGER_ERROR)

    def test_digit_limit_excludes_text_fractions_and_exponents(self):
        digits = "9" * 4301
        row = self.row('{"text":"' + digits + '","a":0.' + digits + ',"b":1e-' + digits +
                       ',"c":' + digits + '.0,"d":' + digits + 'E0}')
        self.assertTrue(row["text"] == digits)
        self.assertTrue(all(type(row[k]) is float for k in "abcd"))
        self.assertTrue(row["a"] == 1.0 and row["b"] == 0.0)
        self.assertTrue(math.isinf(row["c"]) and math.isinf(row["d"]))

    def test_lone_escape_in_a_key_or_nested_array(self):
        for case, escape in enumerate((r"\ud800", r"\uDBFF", r"\udc00", r"\uDFFF"), 1):
            for index, line in enumerate(('{"' + escape + '":0}', '{"x":[["' + escape + '"]]}',
                                          '{"chat":[{"' + escape + '":"ok"}]}'), 1):
                with self.subTest(case=case, index=index):
                    self.invalid(line, PAIR_ERROR)
        row = self.row(r'{"\ud800\udc00":"\udbff\udfff","x":"\\udc00"}')
        self.assertTrue(row == {"\U00010000": "\U0010ffff", "x": r"\udc00"})

    def test_invalid_values_hidden_by_decoded_duplicates_or_a_parent(self):
        lines = (
            r'{"x":"\ud800","\u0078":"ok"}',
            r'{"a":{"v":[["\udc00"]]},"\u0061":{}}',
            r'{"messages":[{"role":"\ud800","\u0072ole":"user"}]}',
            r'{"messages":[{"\udfff":1}],"messages":[]}',
            r'{"x":[{"v":"\ud800","v":"ok"}]}',
            r'{"x":"\ud800\\udc00"}',
        )
        for case, line in enumerate(lines, 1):
            with self.subTest(case=case):
                self.invalid(line, PAIR_ERROR)

    def test_bare_constants_are_invalid_json_even_in_unused_fields(self):
        for case, token in enumerate(("NaN", "Infinity", "-Infinity"), 1):
            with self.subTest(case=case):
                self.invalid('{"x":' + token + ',"x":0}', SYNTAX_ERROR)

    def test_strict_json_grammar_and_top_level(self):
        for case, line in enumerate(('{"a":1,}', '{} // x', '{}{}', '{"x":01}', '{"x":"\t"}',
                                     r'{"x":"\uDDD"}', '{"x":+1}', '/* x */ {}', '{"a":1.}'), 1):
            with self.subTest(case=case):
                self.invalid(line, SYNTAX_ERROR)
        for case, line in enumerate(("[]", "true", "42", "null", '"s"'), 1):
            with self.subTest(case=case):
                self.invalid(line, OBJECT_ERROR)

    def test_duplicate_chat_fields_keep_order_and_role_fallback(self):
        row = self.row(r'{"chat":[{"role":"gpt","content":"old","\u0072ole":"human",'
                       r'"Content":"other","\u0063ontent":" first "},'
                       r'{"role":"user","content":"\u001c","from":"gpt","value":"next\u0000"}]}')
        first = row["chat"][0]
        fields = [("role", "human"), ("content", " first "), ("Content", "other")]
        self.assertTrue(list(first.items()) == fields)
        messages = forge_train.make_messages(row, "chat", "chat", None, None)
        self.assertTrue(messages == [{"role": "user", "content": " first "},
                                     {"role": "assistant", "content": "next\x00"}])
        for case, (line, expected) in enumerate(((r'{"text":"\u001c"}', None),
                                                 (r'{"text":" \u0000 "}', " \x00 ")), 1):
            with self.subTest(case=case):
                actual = forge_train.make_messages(self.row(line), "text", "text", None, None)
                self.assertTrue(actual == expected)

    def test_first_bad_line_wins_over_a_later_invalid_byte(self):
        for case, (line, reason) in enumerate(((long_json_cases()[1], DEPTH_ERROR),
                                               (long_json_cases()[3], INTEGER_ERROR),
                                               (JSON_CASES[4], PAIR_ERROR)), 1):
            with self.subTest(case=case):
                data = b"\r\n\n{}\r\r" + line.encode("ascii") + b"\n\xff"
                self.rejected(data, 3, reason.replace("Line 3", "Line 5"))


class JsonRunTests(JsonFileCase):
    def setUp(self):
        super().setUp()
        self.folder = self.path.parent / "stand-in"
        self.folder.mkdir()
        for name in ("config.json", "weights.safetensors"):
            (self.folder / name).touch()
        self.adapter = self.path.parent / "adapter"

    def invoke(self, count, problem=None):
        argv = [
            "--model", str(self.folder), "--data", str(self.path), "--out", str(self.adapter),
            "--kind", "text", "--column", "text", "--rows", str(count), "--passes", "1",
            "--tokens", "8", "--accumulate", "1", "--rank", "8", "--rate", "0.0002",
            "--steps", "1", "--cpu",
        ]
        output = Output()
        tokenizer = Mock(spec=["encode"])
        model, optimizer = object(), object()
        parts = Mock(spec=["load", "read_parquet", "train_example", "step", "save"])
        parts.load.return_value = (tokenizer, model, optimizer)
        parts.read_parquet.side_effect = AssertionError("Unexpected Parquet read")
        clock = Mock(side_effect=[1, 2])
        if problem:
            for action in (tokenizer.encode, parts.train_example, parts.step, parts.save, clock):
                action.side_effect = AssertionError("Unexpected work after invalid input")
        else:
            tokenizer.encode.return_value = [7, 8]
            parts.train_example.return_value = 2.25

        with patch.dict(os.environ, {"HF_HUB_OFFLINE": "1"}), patch.object(
                forge_train, "make_examples", wraps=forge_train.make_examples) as examples:
            status = forge_train.main(argv, parts, output, clock)

        calls = [call.load(self.folder, 8, 0.0002, True)]
        expected = [{"forge": 1, "event": "phase", "phase": "load"}]
        if problem:
            expected.append({"forge": 1, "event": "error", "kind": "other", "text": "ValueError: " + problem})
        else:
            calls.extend([call.train_example(model, [7, 8], 1), call.step(optimizer),
                          call.save(model, self.adapter)])
            expected.extend([
                {"forge": 1, "event": "phase", "phase": "train"},
                {"forge": 1, "event": "step", "step": 1, "of": 1, "loss": 2.25, "gpuMiB": 0, "seconds": 1.0},
                {"forge": 1, "event": "phase", "phase": "save"},
                {"forge": 1, "event": "done", "adapter": str(self.adapter), "loss": 2.25},
            ])
        self.assertEqual(status, int(bool(problem)))
        self.assertTrue(output.getvalue() == "".join(json.dumps(event) + "\n" for event in expected),
                        "Expected only the exact events for this run")
        self.assertEqual(len(output.flushes), len(expected))
        self.assertTrue(parts.mock_calls == calls)
        if problem:
            self.assertFalse(examples.called or tokenizer.mock_calls or clock.called or self.adapter.exists())
        else:
            self.assertTrue(examples.call_count == 1 and clock.mock_calls == [call(), call()])
            self.assertTrue(tokenizer.mock_calls == [call.encode(" \U0001f600 ", add_special_tokens=True)])

    def test_replaced_file_reports_load_then_only_the_line_and_cause(self):
        cases = (
            (long_json_cases()[1].encode("ascii"), DEPTH_ERROR),
            (long_json_cases()[3].encode("ascii"), INTEGER_ERROR),
            (JSON_CASES[7].encode("ascii"), PAIR_ERROR),
            (b'{"unused":"\xff"}', "Invalid UTF-8 on line 3."),
        )
        for case, (tail, reason) in enumerate(cases, 1):
            with self.subTest(case=case):
                original = JSON_PREFIX + b"{}".ljust(len(tail))
                self.assertTrue(self.accepted(original, 2) == [{"text": "first"}, {}])
                facts = self.path.stat()
                replacement = self.path.with_suffix(".tmp")
                replacement.write_bytes(JSON_PREFIX + tail)
                os.utime(replacement, ns=(facts.st_atime_ns, facts.st_mtime_ns))
                replacement.replace(self.path)
                now = self.path.stat()
                self.assertTrue((now.st_size, now.st_mtime_ns) == (facts.st_size, facts.st_mtime_ns))
                self.invoke(2, reason)

    def test_supplementary_text_succeeds_with_a_damaged_tail(self):
        first = br'{"text":" \ud83d\ude00 "}' + b"\r"
        for case, tail in enumerate((b"", b"\n\xff", JSON_CASES[4].encode("ascii")), 1):
            with self.subTest(case=case):
                self.path.write_bytes(first + tail)
                self.invoke(1)


class MemoryCounterTests(unittest.TestCase):
    def kernel(self, read):
        import ctypes

        function = Mock(side_effect=read)
        kernel = SimpleNamespace(K32GetPerformanceInfo=function)
        self.enterContext(patch.object(sys, "platform", "win32"))
        self.enterContext(patch.object(ctypes, "windll", SimpleNamespace(kernel32=kernel), create=True))
        return function

    def test_windows_binding_uses_the_native_layout_and_current_page_counts(self):
        import ctypes

        seen = []
        entries = [(2**32 + 3 if ctypes.sizeof(ctypes.c_size_t) == 8 else 800000, 7), (5, 19)]

        def read(pointer, size):
            info = ctypes.cast(pointer, function.argtypes[0]).contents
            seen.append((size, info.cb))
            pages, extra = entries[len(seen) - 1]
            info.PageSize = 16384
            info.CommitTotal = pages
            info.CommitLimit = pages + extra
            info.CommitPeak = pages + 1
            info.PhysicalTotal = 900000
            info.PhysicalAvailable = 600000
            return 1

        function = self.kernel(read)
        for pages, extra in entries:
            self.assertEqual(forge_train._system_memory(), (
                pages * 16384, (pages + extra) * 16384, extra * 16384, 600000 * 16384,
            ))
        size = 104 if ctypes.sizeof(ctypes.c_void_p) == 8 else 56
        self.assertEqual(seen, [(size, size)] * 2)
        self.assertIs(function.restype, ctypes.c_int32)
        pointer, count = function.argtypes
        self.assertIs(count, ctypes.c_uint32)
        layout = pointer._type_
        self.assertIs(pointer, ctypes.POINTER(layout))
        fields = [
            "CommitTotal", "CommitLimit", "CommitPeak", "PhysicalTotal", "PhysicalAvailable",
            "SystemCache", "KernelTotal", "KernelPaged", "KernelNonpaged", "PageSize",
        ]
        tail = ["HandleCount", "ProcessCount", "ThreadCount"]
        self.assertEqual(layout._fields_, [
            ("cb", ctypes.c_uint32), *((key, ctypes.c_size_t) for key in fields),
            *((key, ctypes.c_uint32) for key in tail),
        ])
        self.assertEqual(ctypes.sizeof(layout), size)
        width = ctypes.sizeof(ctypes.c_size_t)
        for index, field in enumerate(fields, 1):
            self.assertEqual(getattr(layout, field).offset, index * width)
        self.assertEqual(layout.HandleCount.offset, 11 * width)

    def test_windows_failure_does_not_turn_stale_pages_into_bytes(self):
        import ctypes

        def read(pointer, size):
            info = ctypes.cast(pointer, function.argtypes[0]).contents
            info.PageSize = 8192
            info.CommitTotal = 17
            info.CommitLimit = 25
            return 0

        function = self.kernel(read)
        self.assertEqual(forge_train._system_memory(), (None,) * 4)
        function.side_effect = OSError("Counter missing.")
        self.assertEqual(forge_train._system_memory(), (None,) * 4)
        self.assertEqual(function.call_count, 2)

    def test_zero_and_inconsistent_page_counts(self):
        import ctypes

        def read(pointer, size):
            info = ctypes.cast(pointer, function.argtypes[0]).contents
            info.PageSize, info.CommitTotal, info.CommitLimit, info.PhysicalAvailable = counts
            info.PhysicalTotal = 10
            return 1

        function = self.kernel(read)
        cases = [
            ((0, 4, 5, 1), (None,) * 4),
            ((8192, 0, 4, 0), (0, 32768, 32768, 0)),
            ((8192, 4, 4, 11), (32768, 32768, 0, None)),
            ((8192, 4, 0, 1), (32768, None, None, 8192)),
            ((8192, 5, 4, 1), (40960, 32768, None, 8192)),
        ]
        for counts, expected in cases:
            with self.subTest(counts=counts):
                self.assertEqual(forge_train._system_memory(), expected)

    def test_other_systems_do_not_call_windows(self):
        function = self.kernel(AssertionError("Unexpected system call."))
        with patch.object(sys, "platform", "linux"):
            self.assertEqual(forge_train._system_memory(), (None,) * 4)
        function.assert_not_called()

    def test_gpu_reads_only_current_bytes_on_device_zero(self):
        cuda = Mock()
        cuda.is_initialized.return_value = True
        cuda.mem_get_info.return_value = (2**33, 2**34)
        cuda.memory_reserved.return_value = 2**32 + 3
        self.assertEqual(forge_train._gpu_memory(False, SimpleNamespace(cuda=cuda)),
                         (2**33, 2**34, 2**32 + 3))
        self.assertEqual(cuda.mock_calls, [
            call.is_initialized(), call.mem_get_info(0), call.memory_reserved(0),
        ])

    def test_no_cuda_access_on_cpu_or_before_initialization(self):
        cuda = Mock()
        torch = SimpleNamespace(cuda=cuda)
        self.assertEqual(forge_train._gpu_memory(True, torch), (None,) * 3)
        self.assertEqual(cuda.mock_calls, [])
        self.assertEqual(forge_train._gpu_memory(False, None), (None,) * 3)
        cuda.is_initialized.side_effect = [False, RuntimeError("Unavailable."), None]
        for _ in range(3):
            self.assertEqual(forge_train._gpu_memory(False, torch), (None,) * 3)
        self.assertEqual(cuda.mock_calls, [call.is_initialized()] * 3)

    def test_gpu_readings_fail_independently_and_keep_real_zero(self):
        cuda = Mock()
        cuda.is_initialized.return_value = True
        cases = [
            (OSError("No free count."), 5, (None, None, 5)),
            ((0, 16), RuntimeError("No reservation."), (0, 16, None)),
            ((1, 2), 0, (1, 2, 0)),
            ((-1, 2), True, (None, 2, None)),
            ((5, 4), -2, (None, 4, None)),
            ((None, 0), 2**64, (None, None, None)),
            ((False, 4), "3", (None, 4, None)),
            ((1, math.inf), math.nan, (1, None, None)),
            ((2, 4, 6), 1, (None, None, 1)),
        ]
        for index, (info, reserved, expected) in enumerate(cases):
            with self.subTest(case=index):
                cuda.mem_get_info.side_effect = [info]
                cuda.memory_reserved.side_effect = [reserved]
                self.assertEqual(forge_train._gpu_memory(False, SimpleNamespace(cuda=cuda)), expected)
        self.assertEqual(cuda.mem_get_info.call_args_list, [call(0)] * len(cases))
        self.assertEqual(cuda.memory_reserved.call_args_list, [call(0)] * len(cases))


class MemoryFileTests(unittest.TestCase):
    def setUp(self):
        from datetime import datetime, timezone

        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.adapter = self.root / "adapter"
        self.system = self.enterContext(patch.object(forge_train, "_system_memory"))
        self.system.return_value = (123, 456, 333, 789)
        self.wall = self.enterContext(patch.object(forge_train, "datetime"))
        self.wall.now.return_value = datetime(2026, 12, 13, 1, 2, 3, 456000, timezone.utc)
        self.time = self.enterContext(patch.object(forge_train, "time"))
        self.time.monotonic_ns.return_value = 5000000000

    def open_log(self, output, cpu=True):
        log = forge_train._MemoryLog(output, cpu)
        self.addCleanup(log.close)
        return log

    def test_each_line_is_readable_before_close_and_contains_only_measurements(self):
        from datetime import timezone

        cuda = Mock()
        cuda.is_initialized.return_value = True
        cuda.mem_get_info.return_value = (700, 900)
        cuda.memory_reserved.return_value = 123
        log = self.open_log(self.adapter, cpu=False)
        self.time.monotonic_ns.side_effect = [5001000000, 6250000000]
        log.sample("baseline")
        path, = self.root.glob("memory-*.jsonl")
        self.assertRegex(path.name, r"^memory-20261213T010203456000Z-[0-9a-f]{16}\.jsonl$")
        first = {
            "version": 1, "utc": "2026-12-13T01:02:03.456Z", "elapsedMs": 1, "mode": "gpu",
            "phase": "baseline", "step": None,
            "commitBytes": 123, "commitLimitBytes": 456, "commitRemainingBytes": 333,
            "physicalAvailableBytes": 789, "gpuFreeBytes": None, "gpuTotalBytes": None,
            "torchReservedBytes": None,
        }
        self.assertTrue(path.read_bytes().endswith(b"\n"), "The first line must be flushed.")
        self.assertEqual(json.loads(path.read_bytes()), first)
        log.sample("step", 1, SimpleNamespace(cuda=cuda))
        expected = dict(first, elapsedMs=1250, phase="step", step=1, gpuFreeBytes=700,
                        gpuTotalBytes=900, torchReservedBytes=123)
        raw = path.read_bytes()
        self.assertTrue(raw.endswith(b"\n"))
        self.assertNotIn(b"\r", raw)
        self.assertEqual([json.loads(line) for line in raw.decode("utf-8").splitlines()],
                         [first, expected])
        self.assertEqual(self.wall.now.call_args_list, [call(timezone.utc)] * 3)
        log.close()
        log.sample("done")
        self.assertEqual(path.read_bytes(), raw)
        self.assertEqual(self.system.call_count, 2)

    def test_cpu_keeps_missing_values_null_and_never_calls_cuda(self):
        self.system.return_value = (None,) * 4
        cuda = Mock()
        log = self.open_log(self.adapter)
        log.sample("train", torch=SimpleNamespace(cuda=cuda))
        path, = self.root.iterdir()
        row = json.loads(path.read_bytes())
        self.assertEqual(row["mode"], "cpu")
        self.assertEqual([value for key, value in row.items() if key.endswith("Bytes")], [None] * 7)
        self.assertEqual(cuda.mock_calls, [])

    def test_forge_log_stays_outside_the_run_and_preserves_neighbors_on_collision(self):
        runs = self.root / "_train" / "runs"
        runs.mkdir(parents=True)
        output = runs / "private label" / "adapter"
        neighbor = runs / "existing.txt"
        neighbor.write_bytes(b"original")
        with patch.object(os, "urandom", side_effect=[b"a" * 8, b"a" * 8, b"b" * 8]) as suffix:
            first = self.open_log(output)
            first.sample("baseline")
            first.close()
            old, = runs.glob("memory-*.jsonl")
            original = old.read_bytes()
            second = self.open_log(output)
            second.sample("done")
            second.close()
        self.assertEqual(suffix.call_args_list, [call(8)] * 3)
        self.assertFalse(output.parent.exists())
        self.assertEqual(neighbor.read_bytes(), b"original")
        self.assertEqual(old.read_bytes(), original)
        other, = set(runs.iterdir()) - {old, neighbor}
        self.assertEqual(json.loads(other.read_bytes())["phase"], "done")
        self.assertNotIn("private", other.name)
        self.assertNotIn(b"private", other.read_bytes())

    def test_direct_output_and_similar_paths_use_the_lexical_parent(self):
        paths = [
            "adapter", "sub/run/out", "other/runs/name/adapter", "_train/runs/adapter",
            "_train/runs/run/model", "_train/runs/run/extra/adapter", "old/../sub/new/adapter",
        ]
        with chdir(self.root):
            original_cwd = os.getcwd()
            self.assertTrue(self.root.samefile(original_cwd))
            for name in paths:
                with self.subTest(name=name):
                    output = Path(os.path.abspath(name))
                    with patch.object(Path, "resolve", side_effect=AssertionError("Followed a link.")):
                        log = self.open_log(name)
                        log.sample("save")
                        log.close()
                    self.assertFalse(output.exists())
                    log_path, = output.parent.glob("memory-*.jsonl")
                    self.assertEqual(json.loads(log_path.read_bytes())["phase"], "save")
                    self.assertEqual(os.getcwd(), original_cwd)

    def test_forge_uses_the_given_run_parent_even_if_the_run_points_elsewhere(self):
        runs = self.root / "_train" / "runs"
        runs.mkdir(parents=True)
        adapter = runs / "link" / "adapter"
        with patch.object(Path, "resolve", return_value=self.root / "other" / "adapter") as resolve:
            log = self.open_log(adapter)
            log.sample("baseline")
            log.close()
        resolve.assert_not_called()
        path, = runs.iterdir()
        self.assertEqual(json.loads(path.read_bytes())["phase"], "baseline")

    def test_open_write_flush_and_close_errors_are_quiet_and_disable_bad_files(self):
        for fault in ("open", "write", "flush", "close"):
            with self.subTest(fault=fault):
                handle = Mock(spec_set=["write", "flush", "close"])
                error = OSError("Private error.")
                with patch.object(Path, "open", autospec=True, return_value=handle) as opened:
                    if fault == "open":
                        opened.side_effect = error
                    else:
                        getattr(handle, fault).side_effect = error
                    log = self.open_log(self.adapter)
                    log.sample("baseline")
                    log.close()
                    log.sample("done")
                    log.close()
                self.assertEqual(opened.call_count, 1)
                self.assertEqual(opened.call_args.args[0].parent, self.root)
                self.assertEqual(opened.call_args.args[1], "x")
                self.assertEqual(opened.call_args.kwargs, {"encoding": "utf-8", "newline": "\n"})
                expected = int(fault != "open")
                self.assertEqual(handle.write.call_count, expected)
                self.assertEqual(handle.flush.call_count, int(fault in ("flush", "close")))
                self.assertEqual(handle.close.call_count, expected)

    def test_clock_errors_do_not_hide_other_counts(self):
        self.time.monotonic_ns.side_effect = OSError("No clock.")
        log = self.open_log(self.adapter)
        self.wall.now.side_effect = OverflowError("No time.")
        log.sample("load-start")
        path, = self.root.iterdir()
        row = json.loads(path.read_bytes())
        self.assertIsNone(row["elapsedMs"])
        self.assertIsNone(row["utc"])
        self.assertEqual(row["physicalAvailableBytes"], 789)


class MemoryTicks:
    """Allow a real sampling thread to take one tick at a time."""

    def __init__(self):
        import threading

        self.condition = threading.Condition()
        self.stopped = False
        self.requests = 0
        self.waits = []
        self.threads = []
        self.joins = []
        self.late = False

    def set(self):
        with self.condition:
            self.stopped = True
            self.condition.notify_all()

    def is_set(self):
        with self.condition:
            return self.stopped

    def wait(self, timeout=None):
        with self.condition:
            self.waits.append(timeout)
            self.condition.notify_all()
            if not self.condition.wait_for(lambda: self.stopped or self.requests >= len(self.waits), 5):
                self.late = True
                return True
            return self.stopped

    def tick(self, *, block=True):
        with self.condition:
            self.requests += 1
            self.condition.notify_all()
            if block:
                self.wait_until_idle()

    def wait_until_idle(self):
        with self.condition:
            if not self.condition.wait_for(lambda: len(self.waits) > self.requests or self.stopped, 5):
                raise AssertionError("The sampler did not finish the tick.")
            if self.stopped:
                raise AssertionError("The sampler stopped during a tick.")

    def thread(self, *args, **kwargs):
        import threading

        thread = threading.Thread(*args, **kwargs)
        join = thread.join

        def bounded_join(timeout=None):
            self.joins.append((self.is_set(), timeout))
            join(timeout if timeout is not None else 5)

        thread.join = bounded_join
        self.threads.append(thread)
        return thread


class RunMemoryTests(unittest.TestCase):
    def setUp(self):
        import threading
        from datetime import datetime, timezone

        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.model = self.root / "private model"
        self.model.mkdir()
        (self.model / "config.json").touch()
        (self.model / "weights.safetensors").touch()
        self.data = self.root / "private input.jsonl"
        self.data.write_text('{"text":"private sample"}' + "\n", encoding="utf-8")
        self.runs = self.root / "_train" / "runs"
        self.run_folder = self.runs / "private name"
        self.run_folder.mkdir(parents=True)
        self.adapter = self.run_folder / "adapter"
        self.enterContext(patch.dict(os.environ, {"HF_HUB_OFFLINE": "0", "FORGE_TEST": "private setting"}))
        self.system = self.enterContext(patch.object(forge_train, "_system_memory"))
        self.system.return_value = (300, 800, 500, 125)
        self.wall = self.enterContext(patch.object(forge_train, "datetime"))
        self.epoch = datetime(2026, 12, 13, 11, 12, 13, tzinfo=timezone.utc)
        self.wall.now.side_effect = lambda zone: self.epoch.replace(second=13 + self.seconds)
        self.seconds = 0
        self.timer = self.enterContext(patch.object(forge_train, "time"))
        self.timer.monotonic_ns.side_effect = lambda: (100 + self.seconds) * 10**9
        self.ticks = MemoryTicks()
        self.threads = SimpleNamespace(Thread=Mock(side_effect=self.ticks.thread),
                                       Event=Mock(return_value=self.ticks), Lock=threading.Lock)
        self.enterContext(patch.object(forge_train, "threading", self.threads, create=True))
        self.addCleanup(self.ticks.set)
        self.cuda = Mock()
        self.cuda.is_initialized.return_value = True
        self.cuda.mem_get_info.return_value = (101, 256)
        self.cuda.memory_reserved.return_value = 79
        self.parts = Mock(spec_set=[
            "torch", "has_gpu", "load", "read_parquet", "train_example", "step", "gpu_mib", "save",
        ])
        self.parts.torch = SimpleNamespace(cuda=self.cuda)
        self.parts.has_gpu.return_value = True
        self.parts.gpu_mib.return_value = 700
        self.parts.read_parquet.side_effect = AssertionError("Unexpected Parquet read.")
        self.tokenizer = Tokenizer({"private sample": [3, 1]})
        self.loaded = (self.tokenizer, object(), object())
        self.parts.load.return_value = self.loaded
        self.parts.train_example.return_value = 2.75

    def invoke(self, code, *, cpu=False, steps=1, passes=1):
        argv = [
            "--model", str(self.model), "--data", str(self.data), "--out", str(self.adapter),
            "--kind", "text", "--column", "text", "--rows", "1", "--passes", str(passes),
            "--tokens", "8", "--accumulate", "1", "--rank", "8", "--rate", "0.0002",
            "--steps", str(steps),
        ]
        if cpu:
            argv.append("--cpu")
        self.clock = Mock(side_effect=range(10, 10 + min(steps, passes) + 1))
        self.output = Output()
        stdout, stderr = io.StringIO(), io.StringIO()
        with redirect_stdout(stdout), redirect_stderr(stderr):
            status = forge_train.main(argv, self.parts, self.output, self.clock)
        self.assertEqual(status, code, self.output.getvalue())
        self.assertEqual(stdout.getvalue(), "")
        if code == 2:
            self.assertIn("--steps", stderr.getvalue())
        else:
            self.assertEqual(stderr.getvalue(), "")
        lines = self.output.getvalue().splitlines()
        self.assertEqual(len(lines), len(self.output.flushes))
        return [json.loads(line) for line in lines]

    def rows(self):
        files = list(self.runs.glob("memory-*.jsonl"))
        self.assertEqual(len(files), 1, "Expected one memory file beside the run folder.")
        data = files[0].read_bytes()
        self.assertTrue(data.endswith(b"\n"), "A complete sample must be visible now.")
        self.assertNotIn(b"private", data)
        return [json.loads(line) for line in data.decode("utf-8").splitlines()]

    def phases(self):
        return [(row["phase"], row["step"]) for row in self.rows()]

    def check_shutdown(self):
        self.assertEqual(self.threads.Thread.call_count, 1)
        self.assertEqual(self.threads.Event.call_count, 1)
        thread, = self.ticks.threads
        self.assertTrue(thread.daemon)
        self.assertFalse(thread.is_alive())
        self.assertTrue(self.ticks.stopped)
        self.assertFalse(self.ticks.late)
        self.assertTrue(all(value == 1.0 for value in self.ticks.waits))
        (signaled, timeout), = self.ticks.joins
        self.assertTrue(signaled)
        self.assertTrue(0 < timeout <= 2)

    def test_three_steps_flush_while_load_and_each_example_are_blocked(self):
        from shutil import rmtree

        self.cuda.is_initialized.return_value = False
        observations = []

        def tick():
            self.seconds += 1
            self.ticks.tick()
            observations.append(self.phases()[-1])

        def load(*args):
            observations.extend(self.phases())
            self.assertFalse(self.adapter.exists())
            self.assertEqual(os.environ["HF_HUB_OFFLINE"], "1")
            tick()
            self.cuda.is_initialized.return_value = True
            tick()
            return self.loaded

        read = forge_train.read_rows

        def data(*args):
            observations.append(self.phases()[-1])
            tick()
            return read(*args)

        def example(*args):
            observations.append(self.phases()[-1])
            tick()
            return 2.75

        def save(model, folder):
            self.assertTrue(folder.is_dir())
            observations.append(self.phases()[-1])

        self.parts.load.side_effect = load
        self.parts.train_example.side_effect = example
        self.parts.save.side_effect = save
        with patch.object(forge_train, "read_rows", side_effect=data):
            events = self.invoke(0, passes=3, steps=3)
        self.assertEqual(observations, [
            ("baseline", None), ("load-start", None), ("loading", None), ("loading", None),
            ("load-end", None), ("load-end", None), ("step-start", 1), ("training", 1),
            ("step-start", 2), ("training", 2), ("step-start", 3), ("training", 3), ("save", None),
        ])
        self.check_shutdown()
        self.assertEqual(self.ticks.waits, [1.0] * 7)
        self.assertEqual(self.clock.mock_calls, [call()] * 4)
        self.assertEqual(self.parts.gpu_mib.mock_calls, [call()] * 3)
        self.assertEqual(events, [
            {"forge": 1, "event": "phase", "phase": "load"},
            {"forge": 1, "event": "phase", "phase": "train"},
            *({"forge": 1, "event": "step", "step": index, "of": 3, "loss": 2.75,
               "gpuMiB": 700, "seconds": 1.0} for index in (1, 2, 3)),
            {"forge": 1, "event": "phase", "phase": "save"},
            {"forge": 1, "event": "done", "adapter": str(self.adapter), "loss": 2.75},
        ])
        expected = [
            ("baseline", None, 0), ("load-start", None, 0), ("loading", None, 1),
            ("loading", None, 2), ("load-end", None, 2), ("train", None, 3),
            ("step-start", 1, 3), ("training", 1, 4), ("step", 1, 4),
            ("step-start", 2, 4), ("training", 2, 5), ("step", 2, 5),
            ("step-start", 3, 5), ("training", 3, 6), ("step", 3, 6),
            ("save", None, 6), ("done", None, 6),
        ]
        rows = self.rows()
        self.assertEqual(len(rows), len(expected))
        for row, (phase, step, seconds) in zip(rows, expected):
            self.assertEqual(row, {
                "version": 1, "utc": f"2026-12-13T11:12:{13 + seconds}.000Z",
                "elapsedMs": seconds * 1000, "mode": "gpu", "phase": phase, "step": step,
                "commitBytes": 300, "commitLimitBytes": 800, "commitRemainingBytes": 500,
                "physicalAvailableBytes": 125, "gpuFreeBytes": 101 if seconds >= 2 else None,
                "gpuTotalBytes": 256 if seconds >= 2 else None,
                "torchReservedBytes": 79 if seconds >= 2 else None,
            })
        self.assertEqual(self.system.call_count, len(expected))
        self.assertEqual(self.cuda.mem_get_info.call_args_list, [call(0)] * (len(expected) - 3))
        self.assertEqual(self.cuda.memory_reserved.call_args_list, self.cuda.mem_get_info.call_args_list)
        self.cuda.max_memory_reserved.assert_not_called()
        rmtree(self.run_folder)
        self.assertEqual(self.rows(), rows)

    def test_short_cpu_run_stops_at_the_last_real_step(self):
        self.runs = self.root
        self.adapter = self.root / "direct output"
        accesses = []

        class CpuOnly:
            @property
            def cuda(self):
                accesses.append("cuda")
                raise AssertionError("Unexpected hardware access.")

        self.parts.torch = CpuOnly()
        events = self.invoke(0, cpu=True, steps=5)
        self.assertEqual(accesses, [])
        self.assertEqual(self.phases(), [
            ("baseline", None), ("load-start", None), ("load-end", None), ("train", None),
            ("step-start", 1), ("step", 1), ("save", None), ("done", None),
        ])
        for row in self.rows():
            self.assertEqual(row["mode"], "cpu")
            for field in ("gpuFreeBytes", "gpuTotalBytes", "torchReservedBytes"):
                self.assertIsNone(row[field])
        self.assertEqual(events[2], {"forge": 1, "event": "step", "step": 1, "of": 5,
                                     "loss": 2.75, "gpuMiB": 0, "seconds": 1.0})
        self.assertEqual(self.clock.mock_calls, [call(), call()])
        self.assertEqual(self.cuda.mock_calls, [])
        self.parts.has_gpu.assert_not_called()
        self.parts.gpu_mib.assert_not_called()
        self.check_shutdown()

    def test_each_completed_step_is_recorded_after_the_update(self):
        observed = []

        def update(optimizer):
            observed.append(sum(phase == "step" for phase, step in self.phases()))

        self.parts.step.side_effect = update
        self.invoke(0, passes=5, steps=5)
        self.assertEqual(observed, [0, 1, 2, 3, 4])
        self.assertEqual([step for phase, step in self.phases() if phase == "step"], [1, 2, 3, 4, 5])
        self.assertEqual(self.phases()[-2:], [("save", None), ("done", None)])
        self.check_shutdown()

    def test_bad_arguments_have_no_log_or_sampler(self):
        with patch.object(forge_train, "_open_memory_file") as opened:
            self.assertEqual(self.invoke(2, steps=0), [])
        self.assertEqual(self.parts.mock_calls, [])
        self.system.assert_not_called()
        opened.assert_not_called()
        self.threads.Thread.assert_not_called()
        self.assertFalse(list(self.root.rglob("memory-*")))

    def test_no_gpu_keeps_the_baseline_and_failure(self):
        self.parts.has_gpu.return_value = False
        self.assertEqual(self.invoke(1), [
            {"forge": 1, "event": "error", "kind": "no-gpu", "text": "No CUDA GPU was found."},
        ])
        self.assertEqual(self.phases(), [("baseline", None), ("error", None)])
        self.assertEqual(self.cuda.mock_calls, [])
        self.threads.Thread.assert_not_called()
        self.parts.load.assert_not_called()

    def test_load_oom_keeps_a_during_load_tick_and_the_original_error(self):
        self.cuda.is_initialized.return_value = False

        def fail(*args):
            if self.ticks.threads:
                self.ticks.tick()
            raise RuntimeError("CUDA out of memory in private layer.")

        self.parts.load.side_effect = fail
        self.assertEqual(self.invoke(1), [
            {"forge": 1, "event": "phase", "phase": "load"},
            {"forge": 1, "event": "error", "kind": "gpu-memory",
             "text": "CUDA out of memory in private layer."},
        ])
        self.assertEqual(self.phases(), [
            ("baseline", None), ("load-start", None), ("loading", None), ("error", None),
        ])
        self.assertTrue(all(row["commitBytes"] == 300 and row["gpuTotalBytes"] is None
                            for row in self.rows()))
        self.assertFalse(self.adapter.exists())
        self.clock.assert_not_called()
        self.check_shutdown()

    def test_load_end_is_visible_when_the_first_data_read_fails(self):
        self.data.unlink()
        events = self.invoke(1, cpu=True)
        self.assertEqual(events[-1]["kind"], "missing-file")
        self.assertEqual(self.phases(), [
            ("baseline", None), ("load-start", None), ("load-end", None), ("error", None),
        ])
        self.clock.assert_not_called()
        self.parts.train_example.assert_not_called()
        self.assertFalse(self.adapter.exists())
        self.check_shutdown()

    def test_failed_step_reports_the_step_in_progress_and_no_completion(self):
        self.parts.step.side_effect = RuntimeError("Private update failed.")
        events = self.invoke(1)
        self.assertEqual(events[-1], {"forge": 1, "event": "error", "kind": "other",
                                      "text": "RuntimeError: Private update failed."})
        self.assertEqual(self.phases()[-3:], [("train", None), ("step-start", 1), ("error", 1)])
        self.assertNotIn(b"Private", next(self.runs.glob("memory-*.jsonl")).read_bytes())
        self.assertFalse(self.adapter.exists())
        self.parts.gpu_mib.assert_not_called()
        self.check_shutdown()

    def test_interruption_in_the_first_example_has_no_false_final_line(self):
        self.parts.train_example.side_effect = KeyboardInterrupt()
        with self.assertRaises(KeyboardInterrupt):
            self.invoke(1, cpu=True)
        self.assertEqual(self.phases()[-2:], [("train", None), ("step-start", 1)])
        self.assertFalse(self.adapter.exists())
        self.check_shutdown()

    def test_failed_save_keeps_the_step_and_has_no_done_line(self):
        self.parts.save.side_effect = OSError(28, "Disk full.")
        events = self.invoke(1)
        self.assertEqual(events[-1]["kind"], "disk")
        self.assertEqual(self.phases()[-3:], [("step", 1), ("save", None), ("error", None)])
        self.check_shutdown()

    def test_unavailable_log_folder_does_not_change_success(self):
        with patch.object(forge_train, "_open_memory_file", side_effect=PermissionError()) as opened:
            events = self.invoke(0)
        opened.assert_called_once_with(str(self.adapter))
        self.assertEqual(events[-1]["event"], "done")
        self.assertFalse(list(self.runs.glob("memory-*")))
        self.system.assert_not_called()
        self.threads.Thread.assert_not_called()
        self.assertEqual(self.parts.step.call_count, 1)
        self.assertEqual(self.parts.save.call_count, 1)

    def test_failed_clock_and_cuda_counters_leave_the_step_and_system_counts(self):
        self.timer.monotonic_ns.side_effect = OSError("Private clock trouble.")
        self.cuda.mem_get_info.side_effect = RuntimeError("Private counter trouble.")
        self.cuda.memory_reserved.side_effect = ValueError("Bad reading.")
        events = self.invoke(0)
        self.assertEqual((events[2]["gpuMiB"], events[2]["seconds"]), (700, 1.0))
        self.assertEqual(events[-1]["event"], "done")
        self.assertEqual(self.clock.call_count, 2)
        self.assertGreater(self.cuda.mem_get_info.call_count, 0)
        for row in self.rows():
            self.assertIsNone(row["elapsedMs"])
            self.assertIsNone(row["gpuFreeBytes"])
            self.assertIsNone(row["torchReservedBytes"])
            self.assertEqual(row["commitBytes"], 300)
        self.check_shutdown()

    def test_failed_start_still_records_boundaries_and_the_real_training_error(self):
        self.threads.Thread.side_effect = None
        thread = self.threads.Thread.return_value
        thread.start.side_effect = RuntimeError("No thread.")
        self.parts.train_example.side_effect = ValueError("Bad private example.")
        events = self.invoke(1)
        self.assertEqual(events[-1], {"forge": 1, "event": "error", "kind": "other",
                                      "text": "ValueError: Bad private example."})
        self.assertEqual(self.phases(), [
            ("baseline", None), ("load-start", None), ("load-end", None),
            ("train", None), ("step-start", 1), ("error", 1),
        ])
        self.assertEqual(self.threads.Thread.call_count, 1)
        thread.start.assert_called_once_with()
        self.assertFalse(self.adapter.exists())

    def test_fault_in_the_sampler_keeps_the_boundary_samples(self):
        self.ticks.wait = Mock(side_effect=RuntimeError("Wait failure."))
        events = self.invoke(0)
        self.assertEqual(events[-1]["event"], "done")
        self.assertEqual(self.phases()[-3:], [("step", 1), ("save", None), ("done", None)])
        self.assertEqual(self.ticks.wait.call_count, 1)
        self.check_shutdown()

    def test_log_close_error_cannot_hide_the_model_load_failure(self):
        stream = Mock(spec_set=["write", "flush", "close"])
        stream.close.side_effect = OSError(28, "Log full.")
        self.parts.load.side_effect = RuntimeError("Out of memory in private layer.")
        with patch.object(forge_train, "_open_memory_file", return_value=stream):
            events = self.invoke(1)
        self.assertEqual(events[-1], {"forge": 1, "event": "error", "kind": "gpu-memory",
                                      "text": "Out of memory in private layer."})
        self.assertEqual([json.loads(item.args[0])["phase"] for item in stream.write.call_args_list],
                         ["baseline", "load-start", "error"])
        stream.close.assert_called_once_with()
        self.check_shutdown()

    def test_write_failure_mid_run_closes_the_log_and_keeps_the_step(self):
        stream = Mock(spec_set=["write", "flush", "close"])
        stream.flush.side_effect = [None, OSError("Write failed.")]
        with patch.object(forge_train, "_open_memory_file", return_value=stream):
            events = self.invoke(0, cpu=True)
        self.assertEqual(events[-1]["event"], "done")
        self.assertEqual(len(stream.write.mock_calls), 2)
        self.assertEqual(stream.flush.call_count, 2)
        stream.close.assert_called_once_with()
        self.assertEqual(self.parts.step.call_count, 1)
        self.assertEqual(self.clock.call_count, 2)
        self.check_shutdown()

    def test_tick_that_finishes_after_load_is_discarded(self):
        import threading

        entered = threading.Event()
        release = threading.Event()
        reader = forge_train.read_rows
        delayed = []
        self.addCleanup(release.set)

        def measure():
            if threading.current_thread() in self.ticks.threads:
                entered.set()
                delayed.append(release.wait(5))
                return 400, 900, 500, 222
            return 300, 800, 500, 125

        def load(*args):
            if self.ticks.threads:
                self.ticks.tick(block=False)
                self.assertTrue(entered.wait(5))
            return self.loaded

        def read(*args):
            release.set()
            if self.ticks.threads:
                self.ticks.wait_until_idle()
            return reader(*args)

        self.system.side_effect = measure
        self.parts.load.side_effect = load
        with patch.object(forge_train, "read_rows", side_effect=read):
            self.invoke(0)
        self.assertEqual(delayed, [True])
        self.assertEqual(self.phases()[:3], [("baseline", None), ("load-start", None), ("load-end", None)])
        self.assertNotIn(222, [row["physicalAvailableBytes"] for row in self.rows()])
        self.check_shutdown()

    def test_a_late_counter_cannot_write_after_the_run_ends(self):
        import threading

        entered = threading.Event()
        release = threading.Event()
        self.addCleanup(release.set)

        def counter():
            if threading.current_thread() in self.ticks.threads:
                entered.set()
                release.wait(5)
            return 11, 20, 9, 1

        def load(*args):
            if self.ticks.threads:
                thread, = self.ticks.threads
                # Model a timeout without waiting for wall time to pass.
                thread.join = lambda timeout=None: self.ticks.joins.append((self.ticks.is_set(), timeout))
                self.ticks.tick(block=False)
                self.assertTrue(entered.wait(5))
            return self.loaded

        self.system.side_effect = counter
        self.parts.load.side_effect = load
        try:
            self.invoke(0, cpu=True)
            before = self.rows()
            self.assertEqual(before[-1]["phase"], "done")
            self.assertTrue(self.ticks.stopped)
        finally:
            release.set()
            for thread in self.ticks.threads:
                threading.Thread.join(thread, 5)
        self.check_shutdown()
        self.assertEqual(self.rows(), before)

    def test_consecutive_runs_have_separate_files_clocks_and_samplers(self):
        first = self.ticks
        self.invoke(0)
        self.check_shutdown()
        path, = self.runs.glob("memory-*.jsonl")
        original = path.read_bytes()
        self.assertEqual(self.phases()[-1], ("done", None))
        self.ticks = MemoryTicks()
        self.addCleanup(self.ticks.set)
        self.threads.Event.reset_mock()
        self.threads.Event.return_value = self.ticks
        self.threads.Thread.reset_mock()
        self.threads.Thread.side_effect = self.ticks.thread
        self.seconds = 9
        self.adapter = self.runs / "another run" / "adapter"
        self.parts.load.side_effect = ValueError("Private cause.")
        self.invoke(1, cpu=True)
        self.check_shutdown()
        self.assertTrue(first.stopped)
        self.assertIsNot(first.threads[0], self.ticks.threads[0])
        self.assertEqual(path.read_bytes(), original)
        other, = set(self.runs.glob("memory-*.jsonl")) - {path}
        rows = [json.loads(line) for line in other.read_bytes().splitlines()]
        self.assertEqual([row["phase"] for row in rows], ["baseline", "load-start", "error"])
        self.assertTrue(all(row["elapsedMs"] == 0 and row["mode"] == "cpu" for row in rows))
        self.assertNotIn(b"Private", other.read_bytes())


class EntryMemoryTests(unittest.TestCase):
    def script(self, code, *, broken=None):
        import ctypes
        import threading

        entry = AdapterTests()
        self.addCleanup(entry.doCleanups)
        entry.setUp()
        argv = entry.entry_args(cpu=False)
        snapshots = []
        closed = []
        open_path = Path.open

        def watch(path, *args, **kwargs):
            handle = open_path(path, *args, **kwargs)
            if path.name.startswith("memory-") and path.suffix == ".jsonl":
                flush = handle.flush

                def remember():
                    flush()
                    snapshots.append([row[0] for row in entry.requests])

                handle.flush = remember
                closed.append(handle)
            return handle

        kernel = SimpleNamespace(K32GetPerformanceInfo=Mock(return_value=0))
        with (
            patch.object(ctypes, "windll", SimpleNamespace(kernel32=kernel), create=True),
            patch.object(Path, "open", watch),
            patch.object(threading, "Thread", side_effect=RuntimeError("No sampler.")),
        ):
            entry.run_source(argv, code, broken=broken)
        paths = list(entry.adapter.parent.glob("memory-*.jsonl"))
        self.assertEqual(len(paths), 1, "The script must log each valid invocation.")
        self.assertEqual(len(closed), 1)
        self.assertTrue(closed[0].closed)
        rows = [json.loads(line) for line in paths[0].read_bytes().splitlines()]
        self.assertEqual(snapshots[0], [])
        self.assertEqual(snapshots[1], [row[0] for row in entry.requests])
        self.assertEqual(rows[0]["phase"], "baseline")
        self.assertEqual(rows[0]["mode"], "gpu")
        return entry, [row["phase"] for row in rows]

    def test_script_flushes_baseline_before_torch_and_keeps_import_failure(self):
        entry, phases = self.script(1, broken="torch")
        self.assertEqual(phases, ["baseline", "error"])
        entry.check_streams({"event": "error", "kind": "other", "text": "ImportError: Cannot load torch."})
        entry.check_no_training()
        self.assertEqual(entry.torch.mock_calls, [])

    def test_script_records_the_gpu_run_without_changing_step_time_or_peak(self):
        entry, phases = self.script(0)
        self.assertEqual(phases, [
            "baseline", "load-start", "load-end", "train", "step-start", "step", "save", "done",
        ])
        entry.torch.cuda.max_memory_reserved.assert_called_once_with(0)
        entry.check_entry_step(cpu=False)

    def test_stalled_tick_flush_cannot_hold_the_trainer_or_race_close(self):
        import threading

        run = RunMemoryTests()
        self.addCleanup(run.doCleanups)
        run.setUp()
        lock = threading.Lock()
        entered = threading.Event()
        release = threading.Event()
        attempts = []
        closed = []

        class BusyLock:
            def acquire(self, blocking=True, timeout=-1):
                if entered.is_set() and not release.is_set() and lock.locked():
                    attempts.append((blocking, timeout))
                    if not blocking or timeout >= 0:
                        # The writer still holds the handle after the deadline.
                        return False
                    release.set()
                return lock.acquire(blocking, timeout)

            def release(self):
                lock.release()

            def __enter__(self):
                return self.acquire()

            def __exit__(self, *args):
                self.release()

        def flush():
            if threading.current_thread() in run.ticks.threads:
                entered.set()
                release.wait(5)

        def load(*args):
            thread, = run.ticks.threads
            thread.join = lambda timeout=None: run.ticks.joins.append((run.ticks.is_set(), timeout))
            run.ticks.tick(block=False)
            self.assertTrue(entered.wait(5))
            return run.loaded

        run.threads.Lock = BusyLock
        run.parts.load.side_effect = load
        stream = Mock(spec_set=["write", "flush", "close"])
        stream.flush.side_effect = flush
        stream.close.side_effect = lambda: closed.append(release.is_set())
        try:
            with patch.object(forge_train, "_open_memory_file", return_value=stream):
                events = run.invoke(0, cpu=True)
            self.assertEqual(events[-1]["event"], "done")
            self.assertTrue(attempts)
            self.assertTrue(all(not block or 0 <= delay <= 1 for block, delay in attempts),
                            "The trainer must bound the wait for a busy writer.")
            self.assertFalse(release.is_set())
            self.assertEqual(closed, [])
        finally:
            release.set()
            for thread in run.ticks.threads:
                threading.Thread.join(thread, 5)
        self.assertEqual(closed, [True])
        self.assertEqual([json.loads(item.args[0])["phase"] for item in stream.write.call_args_list],
                         ["baseline", "load-start", "loading"])
        run.check_shutdown()


class MemoryPathTests(unittest.TestCase):
    def setUp(self):
        self.case = RunMemoryTests()
        self.addCleanup(self.case.doCleanups)
        self.case.setUp()
        self.base = self.case.root / "private destination"
        self.original = self.case.data.read_bytes()
        self.first = "memory-20261213T111213000000Z-6161616161616161.jsonl"
        self.second = "memory-20261213T111213000000Z-6262626262626262.jsonl"

    def check_missing(self, *, model=False):
        run = self.case
        source = run.model if model else run.data
        self.assertFalse(source.exists())
        expected = [] if model else [{"forge": 1, "event": "phase", "phase": "load"}]
        reason = "Model folder not found" if model else "Data file or folder not found"
        expected.append({"forge": 1, "event": "error", "kind": "missing-file", "text": f"{reason}: {source}"})
        events = run.invoke(1, cpu=True)
        self.assertEqual(events, expected)
        self.assertEqual(run.output.getvalue(), "".join(json.dumps(row) + "\n" for row in expected))
        self.assertFalse(source.exists(), "Logging created the missing input.")
        self.assertFalse(run.adapter.exists())
        if model:
            run.parts.load.assert_not_called()
        else:
            run.parts.load.assert_called_once_with(run.model, 8, 0.0002, True)
        run.parts.train_example.assert_not_called()
        run.parts.save.assert_not_called()
        run.clock.assert_not_called()

    def check_no_log(self):
        self.assertFalse(list(self.case.root.rglob("memory-*")))
        self.case.system.assert_not_called()
        self.case.threads.Thread.assert_not_called()

    def check_file(self, path, phases):
        self.assertTrue(path.is_file())
        raw = path.read_bytes()
        self.assertNotIn(b"private", raw)
        self.assertNotIn(b"not found", raw)
        self.assertNotIn(str(self.case.root).encode("utf-8"), raw)
        rows = [json.loads(line) for line in raw.splitlines()]
        self.assertEqual([row["phase"] for row in rows], phases)

    def test_missing_model_cannot_become_the_log_folder(self):
        run = self.case
        run.model = self.base / "absent model"
        run.adapter = run.model / "adapter"
        self.check_missing(model=True)
        self.assertFalse(self.base.exists())
        self.check_no_log()

    def test_missing_data_stays_absent_after_the_model_load(self):
        run = self.case
        run.data = self.base / "absent data"
        run.adapter = run.data / "adapter"
        self.check_missing()
        self.assertFalse(self.base.exists())
        self.check_no_log()

    def test_deep_output_parent_cannot_create_a_missing_relative_input(self):
        run = self.case
        with chdir(run.root):
            run.data = Path("missing rows")
            run.adapter = run.root / "old" / ".." / run.data / "nested" / "child" / "adapter"
            self.check_missing()
        self.check_no_log()

    def test_first_run_parent_cannot_create_a_missing_model(self):
        run = self.case
        run.model = self.base
        run.adapter = self.base / "_train" / "runs" / "first" / "adapter"
        self.check_missing(model=True)
        self.check_no_log()

    def test_disjoint_direct_parent_preserves_load_and_data_read_order(self):
        run = self.case
        run.adapter = self.base / "nested" / "adapter"
        actions = []
        original_open = Path.open

        def opened(path, mode="r", *args, **kwargs):
            actions.append((path, mode))
            return original_open(path, mode, *args, **kwargs)

        def load(*args):
            actions.append(("load", run.adapter.exists()))
            return run.loaded

        run.parts.load.side_effect = load
        with (
            patch.object(os, "urandom", return_value=b"a" * 8),
            patch.object(Path, "open", opened),
            patch.object(Path, "resolve", side_effect=AssertionError("Unexpected link lookup.")) as resolve,
        ):
            events = run.invoke(0, cpu=True)
        resolve.assert_not_called()
        log = run.adapter.parent / self.first
        self.assertEqual(actions, [(log, "x"), ("load", False), (run.data, "rb")])
        self.assertEqual(run.data.read_bytes(), self.original)
        self.assertEqual(events[-1]["adapter"], str(run.adapter))
        self.assertTrue(run.adapter.is_dir())
        self.check_file(log, [
            "baseline", "load-start", "load-end", "train", "step-start", "step", "save", "done",
        ])

    def test_first_run_creates_only_runs_and_the_log_before_load(self):
        run = self.case
        run.runs = self.base / "_train" / "runs"
        run.run_folder = run.runs / "first"
        run.adapter = run.run_folder / "adapter"
        seen = []

        def load(*args):
            seen.extend(run.runs.glob("memory-*.jsonl"))
            self.assertFalse(run.run_folder.exists())
            self.assertFalse(run.adapter.exists())
            for path in seen:
                self.check_file(path, ["baseline", "load-start"])
            return run.loaded

        self.assertFalse(run.runs.exists())
        run.parts.load.side_effect = load
        with patch.object(os, "urandom", return_value=b"a" * 8):
            events = run.invoke(0, cpu=True)
        self.assertEqual(seen, [run.runs / self.first])
        self.assertEqual(set(run.runs.iterdir()), {run.run_folder, seen[0]})
        self.assertEqual(list(run.run_folder.iterdir()), [run.adapter])
        self.assertEqual(events[-1]["adapter"], str(run.adapter))
        self.assertEqual(run.data.read_bytes(), self.original)
        self.assertEqual(run.phases()[-1], ("done", None))

    def check_output_collision(self, folder, *, forge=False, upper=False):
        run = self.case
        requested = folder / (self.first.upper() if upper else self.first)
        run.adapter = requested / "adapter" if forge else requested
        at_load = []

        def load(*args):
            at_load.append((requested.exists(), (folder / self.second).is_file()))
            return run.loaded

        run.parts.load.side_effect = load
        with patch.object(os, "urandom", side_effect=[b"a" * 8, b"b" * 8]) as suffix:
            events = run.invoke(0, cpu=True)
        self.assertEqual(at_load, [(False, True)])
        self.assertEqual(suffix.call_args_list, [call(8), call(8)])
        self.assertEqual(events[-1]["adapter"], str(run.adapter))
        self.assertTrue(run.adapter.is_dir())
        self.assertEqual(run.data.read_bytes(), self.original)
        self.assertEqual([path for path in folder.iterdir() if path.is_file()], [folder / self.second])

    def test_generated_name_cannot_take_the_adapter(self):
        self.check_output_collision(self.base)

    def test_generated_name_cannot_take_the_disposable_run(self):
        self.check_output_collision(self.case.runs, forge=True)

    def test_case_only_output_collision_is_skipped_on_both_platforms(self):
        self.check_output_collision(self.base, upper=True)

    def check_input_collision(self, *, model):
        run = self.case
        if model:
            run.model = self.base / self.first
        else:
            run.data = self.base / self.first
        run.adapter = self.base / "adapter"
        with patch.object(os, "urandom", side_effect=[b"a" * 8, b"b" * 8]) as suffix:
            self.check_missing(model=model)
        self.assertEqual(suffix.call_args_list, [call(8), call(8)])
        self.assertEqual(list(self.base.iterdir()), [self.base / self.second])
        phases = ["baseline", "error"] if model else ["baseline", "load-start", "load-end", "error"]
        self.check_file(self.base / self.second, phases)

    def test_generated_name_cannot_take_the_missing_model(self):
        self.check_input_collision(model=True)

    def test_generated_name_cannot_become_the_missing_data(self):
        self.check_input_collision(model=False)

    def test_no_fallback_after_four_reserved_names(self):
        run = self.case
        run.adapter = self.base / self.first
        with patch.object(os, "urandom", return_value=b"a" * 8) as suffix:
            events = run.invoke(0, cpu=True)
        self.assertEqual(suffix.call_args_list, [call(8)] * 4)
        self.assertEqual(events[-1]["event"], "done")
        self.assertTrue(run.adapter.is_dir())
        self.assertFalse([path for path in run.root.rglob("memory-*") if path.is_file()])
        run.system.assert_not_called()

    def test_existing_data_and_neighbor_are_untouched_on_collision(self):
        run = self.case
        self.base.mkdir()
        run.data = self.base / self.first
        run.data.write_bytes(self.original)
        neighbor = self.base / self.second
        neighbor.write_bytes(b"earlier log")
        run.adapter = self.base / "adapter"
        expected = self.base / "memory-20261213T111213000000Z-6363636363636363.jsonl"
        with patch.object(os, "urandom", side_effect=[b"a" * 8, b"b" * 8, b"c" * 8]) as suffix:
            events = run.invoke(0, cpu=True)
        self.assertEqual(suffix.call_args_list, [call(8)] * 3)
        self.assertEqual(events[-1]["event"], "done")
        self.assertTrue(expected.is_file())
        self.assertEqual(neighbor.read_bytes(), b"earlier log")
        self.assertEqual(run.data.read_bytes(), self.original)
        self.assertEqual(set(self.base.iterdir()), {run.data, neighbor, run.adapter, expected})


class PhysicalMemoryTests(unittest.TestCase):
    def use_counters(self, total=0, available=0, limit=5):
        import ctypes

        def read(pointer, size):
            info = ctypes.cast(pointer, function.argtypes[0]).contents
            info.PageSize = 8192
            info.CommitTotal = 4
            info.CommitLimit = limit
            if total:
                info.PhysicalTotal = total
                info.PhysicalAvailable = available
            return 1

        api = MemoryCounterTests()
        self.addCleanup(api.doCleanups)
        function = api.kernel(read)
        return function

    def cpu_samples(self):
        case = RunTests()
        self.addCleanup(case.doCleanups)
        case.setUp()
        events = case.invoke(case.argv() + ["--cpu"], 0)
        self.assertEqual(events[-1]["event"], "done")
        case.parts.has_gpu.assert_not_called()
        case.parts.gpu_mib.assert_not_called()
        path, = case.adapter.parent.glob("memory-*.jsonl")
        rows = [json.loads(line) for line in path.read_bytes().splitlines()]
        self.assertTrue(rows and all(row["mode"] == "cpu" for row in rows))
        self.assertEqual(rows[0]["phase"], "baseline")
        self.assertEqual(rows[-1]["phase"], "done")
        return [(row["commitBytes"], row["commitLimitBytes"], row["commitRemainingBytes"],
                 row["physicalAvailableBytes"]) for row in rows]

    def test_zero_physical_total_leaves_available_ram_unknown(self):
        api = self.use_counters()
        self.assertEqual(forge_train._system_memory(), (32768, 40960, 8192, None))
        self.assertEqual(api.call_count, 1)

    def test_missing_physical_counts_are_null_in_the_cpu_log(self):
        self.use_counters()
        for counts in self.cpu_samples():
            self.assertEqual(counts, (32768, 40960, 8192, None))

    def test_positive_total_keeps_a_real_zero_in_the_cpu_log(self):
        self.use_counters(total=10)
        for counts in self.cpu_samples():
            self.assertEqual(counts, (32768, 40960, 8192, 0))

    def test_missing_commit_limit_keeps_available_ram_in_the_cpu_log(self):
        self.use_counters(total=10, available=2, limit=0)
        for counts in self.cpu_samples():
            self.assertEqual(counts, (32768, None, None, 16384))

    def test_cpu_log_uses_the_system_reader_on_this_platform(self):
        for counts in self.cpu_samples():
            if sys.platform != "win32":
                self.assertTrue(all(value is None for value in counts), "Unexpected Windows readings.")
                continue
            self.assertTrue(all(type(value) is int and value >= 0 for value in counts),
                            "Expected whole byte counts from Windows.")
            used, limit, remaining, available = counts
            self.assertTrue(0 < used <= limit and remaining == limit - used,
                            "Expected consistent commit counts in the same sample.")
