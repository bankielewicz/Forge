// TR-3.5. The page and the trainer use one step count.
using System;
using System.Collections.Generic;
using System.Globalization;
using Xunit;

namespace Forge.Native.Tests {
    public class TrainPlanTests {
        const string Model = @"C:\Models\_train\sources\Qwen2.5-7B-Instruct";
        const string Data = @"C:\Models\_train\datasets\gsm8k\train";
        const string Output = @"C:\Models\_train\runs\gsm8k-tune\adapter";

        [Fact]
        public void QuickTry_OnGsm8kGivesTheWholeSampleCall() {
            var recipe = TrainPlan.QuickTry;
            Assert.Equal(50, recipe.Steps(7473));
            var expected = new[] {
                "--model", Model, "--data", Data, "--out", Output,
                "--kind", "pairs", "--ask", "question", "--answer", "answer",
                "--rows", "200", "--passes", "1", "--tokens", "512", "--accumulate", "4",
                "--rank", "8", "--rate", "0.0002", "--steps", "50"
            };
            Assert.Equal(expected, TrainPlan.Arguments(Model, Data, Output, "pairs", "question", "answer", recipe, 7473));
        }

        static void CheckRecipe(Recipe recipe, string name, int rows, int passes, int tokens, int accumulate,
                                int rank, double rate, int steps) {
            Assert.Equal(name, recipe.Name);
            Assert.Equal(rows, recipe.Rows);
            Assert.Equal(passes, recipe.Passes);
            Assert.Equal(tokens, recipe.Tokens);
            Assert.Equal(accumulate, recipe.Accumulate);
            Assert.Equal(rank, recipe.Rank);
            Assert.Equal(rate, recipe.Rate);
            Assert.Equal(steps, recipe.Steps(int.MaxValue));
        }

        [Fact]
        public void Recipes_SetAllNumbersAndLimitTheRows() {
            CheckRecipe(TrainPlan.QuickTry, "Quick try", 200, 1, 512, 4, 8, 0.0002, 50);
            CheckRecipe(TrainPlan.Standard, "Standard", 2000, 2, 1024, 8, 16, 0.0002, 500);
            CheckRecipe(TrainPlan.Thorough, "Thorough", 20000, 3, 2048, 8, 16, 0.0001, 7500);
        }

        [Fact]
        public void ShortData_CountsWholeStepsAcrossPasses() {
            Assert.Equal(2, TrainPlan.QuickTry.Steps(11));
            Assert.Equal(1, TrainPlan.Standard.Steps(4));
            Assert.Equal(4, TrainPlan.Thorough.Steps(11));
            Assert.Equal(2802, TrainPlan.Thorough.Steps(7473));
            var args = TrainPlan.Arguments(Model, Data, Output, "pairs", "ask me", "reply", TrainPlan.Thorough, 11);
            Assert.Equal(new[] {
                "--model", Model, "--data", Data, "--out", Output,
                "--kind", "pairs", "--ask", "ask me", "--answer", "reply",
                "--rows", "20000", "--passes", "3", "--tokens", "2048", "--accumulate", "8",
                "--rank", "16", "--rate", "0.0001", "--steps", "4"
            }, args);
        }

        [Theory]
        [InlineData("chat", "conversations")]
        [InlineData("text", "text")]
        public void SingleColumn_KeepsEachPathAsOneValue(string kind, string column) {
            const string model = @"C:\My Models\source";
            const string data = @"C:\My Data\local set.jsonl";
            const string output = @"C:\My Runs\new adapter";
            var args = TrainPlan.Arguments(model, data, output, kind, column, null, TrainPlan.Standard, 32);
            Assert.Equal(new[] {
                "--model", model, "--data", data, "--out", output,
                "--kind", kind, "--column", column,
                "--rows", "2000", "--passes", "2", "--tokens", "1024", "--accumulate", "8",
                "--rank", "16", "--rate", "0.0002", "--steps", "8"
            }, args);
        }

        [Theory]
        [InlineData("chat", "messages", null)]
        [InlineData("pairs", "prompt", "completion")]
        [InlineData("text", "text", null)]
        public void EveryRecipe_UsesAPointAndLeavesOutTheCpuSwitch(string kind, string column, string answer) {
            var before = CultureInfo.CurrentCulture;
            try {
                CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
                Assert.Equal(",", CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator);
                foreach (var recipe in new[] { TrainPlan.QuickTry, TrainPlan.Standard, TrainPlan.Thorough }) {
                    var args = TrainPlan.Arguments(Model, Data, Output, kind, column, answer, recipe, 7473);
                    Assert.NotNull(args);
                    Assert.DoesNotContain("--cpu", args);
                    Assert.Equal(recipe == TrainPlan.Thorough ? "0.0001" : "0.0002", args[Array.IndexOf(args, "--rate") + 1]);
                    Assert.Equal(recipe.Steps(7473).ToString(CultureInfo.InvariantCulture), args[Array.IndexOf(args, "--steps") + 1]);
                    Assert.Equal(args, TrainPlan.Arguments(Model, Data, Output, kind, column, answer, recipe, 7473));
                }
            } finally {
                CultureInfo.CurrentCulture = before;
            }
        }

        [Fact]
        public void LessThanOneStep_GivesNoCall() {
            foreach (var recipe in new[] { TrainPlan.QuickTry, TrainPlan.Standard, TrainPlan.Thorough }) {
                int first = (recipe.Accumulate + recipe.Passes - 1) / recipe.Passes;
                Assert.Equal(0, recipe.Steps(first - 1));
                Assert.Null(TrainPlan.Arguments(Model, Data, Output, "text", "text", null, recipe, first - 1));
                Assert.Null(TrainPlan.Arguments(Model, Data, Output, "text", "text", null, recipe, 0));
                Assert.Equal(1, recipe.Steps(first));
                var args = TrainPlan.Arguments(Model, Data, Output, "text", "text", null, recipe, first);
                Assert.Equal("1", args[args.Length - 1]);
            }
        }

        [Theory]
        [InlineData("image", "name", null)]
        [InlineData("chat", null, null)]
        [InlineData("pairs", "question", "")]
        public void InvalidColumnsOrKind_GiveNoCall(string kind, string column, string answer) {
            Assert.Null(TrainPlan.Arguments(Model, Data, Output, kind, column, answer, TrainPlan.QuickTry, 200));
        }

        static IEnumerable<string> BlankValues() {
            yield return null;
            yield return "";
            yield return " \t\u001c\u00a0\r\n";
            const string spaces = "\t\n\v\f\r\u001c\u001d\u001e\u001f \u0085\u00a0\u1680"
                + "\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a"
                + "\u2028\u2029\u202f\u205f\u3000";
            foreach (char c in spaces) yield return c.ToString();
        }

        static void CheckBadPath(string path) {
            var recipe = TrainPlan.QuickTry;
            Assert.Null(TrainPlan.Arguments(path, Data, Output, "text", "text", null, recipe, 200));
            Assert.Null(TrainPlan.Arguments(Model, path, Output, "text", "text", null, recipe, 200));
            Assert.Null(TrainPlan.Arguments(Model, Data, path, "text", "text", null, recipe, 200));
        }

        [Fact]
        public void BlankPath_GivesNoCall() {
            Assert.All(BlankValues(), CheckBadPath);
        }

        [Theory]
        [InlineData("-")]
        [InlineData("-train.jsonl")]
        [InlineData("--cpu")]
        public void PathStartingWithADash_GivesNoCall(string path) {
            CheckBadPath(path);
        }

        [Fact]
        public void BlankRequiredColumn_GivesNoCall() {
            var recipe = TrainPlan.QuickTry;
            Assert.All(BlankValues(), name => {
                Assert.Null(TrainPlan.Arguments(Model, Data, Output, "chat", name, null, recipe, 200));
                Assert.Null(TrainPlan.Arguments(Model, Data, Output, "text", name, null, recipe, 200));
                Assert.Null(TrainPlan.Arguments(Model, Data, Output, "pairs", name, "reply", recipe, 200));
                Assert.Null(TrainPlan.Arguments(Model, Data, Output, "pairs", "ask", name, recipe, 200));
            });
        }

        static void CheckZero(string value, Func<string, string[]> arguments) {
            // Report the position and list length without printing a zero character.
            var lengths = new[] {
                arguments("\0")?.Length,
                arguments("\0" + value)?.Length,
                arguments(value.Insert(value.Length / 2, "\0"))?.Length,
                arguments(value + "\0")?.Length
            };
            Assert.All(lengths, length => Assert.Null(length));
        }

        [Fact]
        public void ZeroInModelPath_GivesNoCall() {
            CheckZero(Model, path => TrainPlan.Arguments(path, Data, Output, "text", "text", null, TrainPlan.QuickTry, 4));
        }

        [Fact]
        public void ZeroInDataPath_GivesNoCall() {
            CheckZero(Data, path => TrainPlan.Arguments(Model, path, Output, "text", "text", null, TrainPlan.QuickTry, 4));
        }

        [Fact]
        public void ZeroInOutputPath_GivesNoCall() {
            CheckZero(Output, path => TrainPlan.Arguments(Model, Data, path, "text", "text", null, TrainPlan.QuickTry, 4));
        }

        [Theory]
        [InlineData("text", "text")]
        [InlineData("chat", "messages")]
        [InlineData("pairs", "question")]
        [InlineData("pairs", "--cpu")]
        public void ZeroInColumnOrQuestion_GivesNoCall(string kind, string column) {
            CheckZero(column, name => TrainPlan.Arguments(Model, Data, Output, kind, name,
                kind == "pairs" ? "answer" : null, TrainPlan.QuickTry, 4));
        }

        [Theory]
        [InlineData("answer")]
        [InlineData("--cpu")]
        public void ZeroInAnswer_GivesNoCall(string answer) {
            CheckZero(answer, name => TrainPlan.Arguments(Model, Data, Output, "pairs", "question", name, TrainPlan.QuickTry, 4));
        }

        [Theory]
        [InlineData("text")]
        [InlineData("chat")]
        public void SingleColumn_IgnoresAnUnusedAnswer(string kind) {
            const string model = "C:\\Mod\u00e8les\\My Model";
            const string column = " caf\u00e9 ";
            var expected = new[] {
                "--model", model, "--data", Data, "--out", Output, "--kind", kind, "--column", column,
                "--rows", "200", "--passes", "1", "--tokens", "512", "--accumulate", "4",
                "--rank", "8", "--rate", "0.0002", "--steps", "1"
            };
            Assert.Equal(expected, TrainPlan.Arguments(model, Data, Output, kind, column, null, TrainPlan.QuickTry, 4));
            Assert.Equal(expected, TrainPlan.Arguments(model, Data, Output, kind, column, "a\0b", TrainPlan.QuickTry, 4));
        }

        [Fact]
        public void Pair_PreservesANonblankControlAndJoinsADashName() {
            var args = TrainPlan.Arguments(Model, Data, Output, "pairs", "\u0001", "--cpu", TrainPlan.QuickTry, 4);
            Assert.Equal(new[] {
                "--model", Model, "--data", Data, "--out", Output, "--kind", "pairs",
                "--ask", "\u0001", "--answer=--cpu",
                "--rows", "200", "--passes", "1", "--tokens", "512", "--accumulate", "4",
                "--rank", "8", "--rate", "0.0002", "--steps", "1"
            }, args);
        }

        [Theory]
        [InlineData("pairs", "--cpu", "answer", "--ask=--cpu", "--answer", "answer")]
        [InlineData("pairs", "question", "--cpu", "--ask", "question", "--answer=--cpu")]
        [InlineData("text", "--cpu", null, "--column=--cpu")]
        [InlineData("chat", "--cpu", null, "--column=--cpu")]
        [InlineData("chat", "-q", null, "--column=-q")]
        [InlineData("text", "--", null, "--column=--")]
        [InlineData("pairs", "-q", "--", "--ask=-q", "--answer=--")]
        [InlineData("pairs", "--cpu=x y", "-a=b", "--ask=--cpu=x y", "--answer=-a=b")]
        [InlineData("pairs", "=lead", "two words", "--ask", "=lead", "--answer", "two words")]
        [InlineData("pairs", " -q ", " reply ", "--ask", " -q ", "--answer", " reply ")]
        [InlineData("text", "\u001c=\u001f", null, "--column", "\u001c=\u001f")]
        [InlineData("text", "\u001b", null, "--column", "\u001b")]
        [InlineData("text", "\u200b", null, "--column", "\u200b")]
        public void ColumnNames_JoinOnlyThoseStartingWithADash(string kind, string column, string answer,
                                                              params string[] columns) {
            var expected = new List<string> { "--model", Model, "--data", Data, "--out", Output, "--kind", kind };
            expected.AddRange(columns);
            expected.AddRange(new[] {
                "--rows", "200", "--passes", "1", "--tokens", "512", "--accumulate", "4",
                "--rank", "8", "--rate", "0.0002", "--steps", "50"
            });
            var args = TrainPlan.Arguments(Model, Data, Output, kind, column, answer, TrainPlan.QuickTry, 200);
            Assert.Equal(expected.ToArray(), args);
            Assert.DoesNotContain("--cpu", args);
        }
    }
}
