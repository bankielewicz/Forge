import io
import json
import math
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path
from unittest.mock import Mock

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
