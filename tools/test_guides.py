"""Check the two contributor guides offline. Never run commands from Markdown."""

from pathlib import Path
import re
import unittest


ROOT = Path(__file__).resolve().parents[1]
GUIDES = ("AGENTS.md", "CLAUDE.md")
COMMANDS = (
    r"pwsh -NoProfile -File .\tools\Build-Native.ps1 -BuildDir $buildDir",
    r"pwsh -NoProfile -STA -ExecutionPolicy Bypass -File .\Forge.ps1 -SelfTest",
    r"pwsh -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-Native.ps1 -BuildDir $buildDir -Threshold 95",
    'python -B -m unittest discover -s train -p "test_*.py"',
    "python -B ./tools/test_guides.py",
)
SOURCES = (
    "github.com/ggml-org/llama.cpp/discussions/16578",
    "github.com/jesdga95/basalt/blob/main/docs/configuration/gpus.md",
    "huggingface.co/blog/smollm3",
    "unsloth.ai/docs/blog/fine-tuning-llms-with-blackwell-rtx-50-series-and-unsloth",
    "www.infoq.com/presentations/mixture-expert-models/",
    "techcommunity.microsoft.com/blog/educatordeveloperblog/the-hidden-architecture-of-nano-architectures/4493391",
    "developer.nvidia.com/blog/benchmarking-llm-inference-at-scale-with-aiperf/",
)


def research_rules(text):
    return text.partition("## Resolve ambiguity\n")[2].partition("\n## ")[0]


def commands(text, shell="powershell"):
    pattern = rf"^```{re.escape(shell)}\n(.*?)^```$"
    blocks = re.findall(pattern, text, re.MULTILINE | re.DOTALL)
    return [line.strip() for block in blocks for line in block.splitlines()]


class GuideTests(unittest.TestCase):
    def setUp(self):
        self.guides = {name: (ROOT / name).read_text(encoding="utf-8") for name in GUIDES}

    def test_shared_rules(self):
        for name, text in self.guides.items():
            with self.subTest(guide=name):
                section = research_rules(text).lower()
                for term in ("AI lab", "NVIDIA", "hardware", "firmware", "graphics designer", "data scientist",
                             "senior architect", "senior developer", "public", "open-source", "MVP"):
                    self.assertIn(term.lower(), section)
                for term in ("-Snapshot", "Test-UserFileBlocked", "95%", "Windows commit",
                             "trainer-smoke", "approved mockups", "approved captures"):
                    self.assertIn(term, text)

    def test_claude_imports_the_shared_sources(self):
        self.assertEqual(self.guides["CLAUDE.md"].splitlines().count("@AGENTS.md"), 1)
        section = research_rules(self.guides["AGENTS.md"])
        links = re.findall(r"\[([^\]]+)\]\(https://([^)]+)\)", section)
        for source in SOURCES:
            with self.subTest(source=source):
                labels = [label for label, url in links if url == source]
                self.assertEqual(len(labels), 1)
                if source.endswith("/16578"):
                    self.assertIn("DGX Spark", labels[0])

    def test_build_folder_uses_the_full_checkout_path(self):
        # The native scripts can replace a marked output from another worktree.
        for name, text in self.guides.items():
            with self.subTest(guide=name):
                lines = commands(text)
                setup = [
                    "$worktree = (Get-Item -LiteralPath .).FullName",
                    "$bytes = [Text.Encoding]::UTF8.GetBytes($worktree)",
                    "$worktreeId = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))",
                    r"$buildDir = Join-Path 'C:\Projects\_buildtmp' ('forge-' + $worktreeId.Substring(0, 24))",
                ]
                self.assertEqual([line for line in lines if line.startswith("$")], setup)
                self.assertIn(COMMANDS[0], lines)
                self.assertLess(lines.index(setup[-1]), lines.index(COMMANDS[0]))

    def test_documented_commands(self):
        for name, text in self.guides.items():
            with self.subTest(guide=name):
                lines = commands(text)
                steps = [line for line in lines if line.startswith(("pwsh ", "python "))]
                self.assertEqual(steps, list(COMMANDS))

    def test_wsl_commands(self):
        expected = [
            'python3 -B -m unittest discover -s train -p "test_*.py"',
            "python3 -B ./tools/test_guides.py",
        ]
        for name, text in self.guides.items():
            with self.subTest(guide=name):
                self.assertEqual(commands(text, "bash"), expected)


if __name__ == "__main__":
    unittest.main()
