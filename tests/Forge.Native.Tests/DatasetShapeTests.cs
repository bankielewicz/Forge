// TR-2.1 and TR-2.5. Only the tests read JSON. The rule gets the columns.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Forge.Native.Tests {
    public class DatasetShapeTests {
        static Column Text(string name) {
            return new Column { Name = name, Type = "string" };
        }

        static Column ListOf(string name, params string[] fields) {
            return new Column { Name = name, Type = "list", ItemFields = fields };
        }

        static DatasetShape Read(params Column[] columns) {
            return DatasetShape.Read(columns, true, true, false, false);
        }

        static DatasetShape Saved(string file) {
            var columns = new List<Column>();
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", file)))) {
                foreach (var feature in doc.RootElement.GetProperty("features").EnumerateArray()) {
                    var type = feature.TryGetProperty("type", out var nested) ? nested : feature;
                    columns.Add(new Column {
                        Name = feature.GetProperty("name").GetString(),
                        Type = type.GetProperty("dtype").GetString()
                    });
                }
            }
            return DatasetShape.Read(columns, true, true, false, false);
        }

        static void Pair(DatasetShape shape, string ask, string answer) {
            Assert.Equal(DataMark.Ready, shape.Mark);
            Assert.Equal("pairs", shape.Kind);
            Assert.Equal(ask, shape.Ask);
            Assert.Equal(answer, shape.Answer);
            Assert.Null(shape.Column);
            Assert.Equal("Forge can use the two columns as questions and answers.", shape.Why);
        }

        static void NotReady(DatasetShape shape, DataMark mark, string why) {
            Assert.Equal(mark, shape.Mark);
            Assert.Equal(why, shape.Why);
            Assert.Null(shape.Kind);
            Assert.Null(shape.Column);
            Assert.Null(shape.Ask);
            Assert.Null(shape.Answer);
        }

        // From hf-dataset-first-rows-2026-12-11.json, features of openai/gsm8k.
        [Fact]
        public void Gsm8k_ReadsQuestionsAndAnswers() {
            Pair(Saved("gsm8k.json"), "question", "answer");
        }

        // From hf-dataset-list-2026-12-11.json, Salesforce/wikitext, cardData.dataset_info[0].features.
        [Fact]
        public void Wikitext_ReadsPlainText() {
            var shape = Saved("wikitext.json");
            Assert.Equal(DataMark.Ready, shape.Mark);
            Assert.Equal("text", shape.Kind);
            Assert.Equal("text", shape.Column);
            Assert.Null(shape.Ask);
            Assert.Null(shape.Answer);
            Assert.Equal("Forge can use the text column.", shape.Why);
        }

        [Theory]
        [InlineData("instruction", "output")]
        [InlineData("prompt", "completion")]
        [InlineData("prompt", "response")]
        [InlineData("question", "answer")]
        [InlineData("input", "output")]
        public void KnownPair_UsesBothTextColumnsInEitherOrder(string ask, string answer) {
            Pair(Read(Text(ask), Text(answer)), ask, answer);
            Pair(Read(Text(answer), Text(ask)), ask, answer);
        }

        [Fact]
        public void SeveralMatches_UseTheFirstPairBeforePlainText() {
            var columns = new List<Column> {
                Text("text"), Text("input"), Text("output"), Text("answer"),
                Text("question"), Text("response"), Text("prompt"), Text("completion"), Text("instruction")
            };
            Pair(Read(columns.ToArray()), "instruction", "output");
            columns.RemoveAt(columns.Count - 1);
            Pair(Read(columns.ToArray()), "prompt", "completion");
            columns.RemoveAt(columns.Count - 1);
            Pair(Read(columns.ToArray()), "prompt", "response");
            columns.RemoveAt(columns.Count - 1);
            Pair(Read(columns.ToArray()), "question", "answer");
            columns.RemoveAt(4);
            Pair(Read(columns.ToArray()), "input", "output");
        }

        [Theory]
        [InlineData("messages", "role", "content")]
        [InlineData("messages", "from", "value")]
        [InlineData("conversations", "role", "content")]
        [InlineData("conversations", "from", "value")]
        public void ChatList_ComesBeforePairsAndText(string name, string role, string content) {
            var shape = Read(Text("text"), Text("input"), Text("output"), ListOf(name, content, "extra", role));
            Assert.Equal(DataMark.Ready, shape.Mark);
            Assert.Equal("chat", shape.Kind);
            Assert.Equal(name, shape.Column);
            Assert.Null(shape.Ask);
            Assert.Null(shape.Answer);
            Assert.Equal("Forge can use the chat list.", shape.Why);
            var args = TrainPlan.Arguments("model", "data", "out", shape.Kind, shape.Column, null, TrainPlan.QuickTry, 8);
            Assert.Equal(name, args[Array.IndexOf(args, "--column") + 1]);
        }

        [Fact]
        public void BothChatLists_UseMessagesFirst() {
            var shape = Read(ListOf("conversations", "from", "value"), ListOf("messages", "role", "content"));
            Assert.Equal("messages", shape.Column);
        }

        [Fact]
        public void Chat_NeedsAListWithBothFieldsAndAKnownName() {
            var cases = new[] {
                Text("messages"), ListOf("messages", "role"), ListOf("messages", "role", "value"),
                ListOf("conversations", "from", "content"), ListOf("history", "role", "content"),
                new Column { Name = "messages", Type = "list" },
                new Column { Name = "messages", Type = "struct", ItemFields = new[] { "role", "content" } }
            };
            foreach (var column in cases)
                NotReady(Read(column), DataMark.NotForTraining, "Forge does not know its columns.");
            Assert.Equal("text", Read(Text("messages"), Text("text")).Kind);
        }

        [Fact]
        public void KnownNames_StillNeedText() {
            var shape = Read(Text("question"), new Column { Name = "answer", Type = "int32" },
                new Column { Name = "text", Type = "image" });
            NotReady(shape, DataMark.NotForTraining, "Forge does not know its columns.");
        }

        [Fact]
        public void ChatInTheDatasetName_DoesNotMakeAChatList() {
            var datasets = new Dictionary<string, Column[]> {
                { "example/chat", new[] { Text("subject"), Text("reply") } },
                { "example/plain", new[] { Text("subject"), Text("reply") } }
            };
            foreach (var dataset in datasets) {
                var shape = Read(dataset.Value);
                NotReady(shape, DataMark.NeedsMapping, "Select one column for the question and one for the answer.");
            }
        }

        [Fact]
        public void Selection_KeepsTheTwoNamesInTheChosenOrder() {
            var columns = new[] { Text("reply"), Text("subject line"), Text("note") };
            Assert.Equal(DataMark.NeedsMapping, Read(columns).Mark);
            var shape = DatasetShape.Read(columns, true, true, false, false, "subject line", "reply");
            Pair(shape, "subject line", "reply");
            var args = TrainPlan.Arguments("model", "data", "out", shape.Kind, shape.Ask, shape.Answer, TrainPlan.Standard, 8);
            Assert.Equal("subject line", args[Array.IndexOf(args, "--ask") + 1]);
            Assert.Equal("reply", args[Array.IndexOf(args, "--answer") + 1]);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("\t")]
        [InlineData("\u001c")]
        [InlineData("\u001d")]
        [InlineData("\u001e")]
        [InlineData("\u001f")]
        [InlineData(" \t\u001c\u00a0\r\n")]
        public void BlankName_LeavesOnlyOneUsableColumn(string blank) {
            var columns = new[] { Text(blank), Text("reply") };
            const string why = "Forge does not know its columns.";
            NotReady(Read(columns), DataMark.NotForTraining, why);
            NotReady(DatasetShape.Read(columns, true, true, false, false, blank, "reply"), DataMark.NotForTraining, why);
            NotReady(DatasetShape.Read(columns, true, true, false, false, "reply", blank), DataMark.NotForTraining, why);
        }

        [Fact]
        public void BlankSelection_LeavesTheOrdinaryMark() {
            const string blank = " \u001f";
            var unknown = new[] { Text("subject"), Text("reply"), Text(blank) };
            NotReady(DatasetShape.Read(unknown, true, true, false, false, blank, "reply"),
                DataMark.NeedsMapping, "Select one column for the question and one for the answer.");
            var known = new[] { Text("question"), Text("answer"), Text(blank) };
            Pair(DatasetShape.Read(known, true, true, false, false, "answer", blank), "question", "answer");
            var plain = new[] { Text("text"), Text(blank) };
            var shape = DatasetShape.Read(plain, true, true, false, false, blank, "text");
            Assert.Equal(DataMark.Ready, shape.Mark);
            Assert.Equal("text", shape.Kind);
            Assert.Equal("text", shape.Column);
        }

        [Fact]
        public void BlankSelection_LeavesAValidChatListReady() {
            var columns = new[] { ListOf("messages", "role", "content"), Text("reply"), Text(" ") };
            var shape = DatasetShape.Read(columns, true, true, false, false, "reply", " ");
            Assert.Equal(DataMark.Ready, shape.Mark);
            Assert.Equal("chat", shape.Kind);
            Assert.Equal("messages", shape.Column);
            Assert.Null(shape.Ask);
            Assert.Null(shape.Answer);
        }

        [Theory]
        [InlineData("", "")]
        [InlineData("", "text")]
        [InlineData("te", "xt")]
        [InlineData("text", "")]
        public void NameWithZero_LeavesOnlyOneUsableColumn(string before, string after) {
            var columns = new[] { Text("reply"), Text(before + "\0" + after) };
            NotReady(Read(columns), DataMark.NotForTraining, "Forge does not know its columns.");
        }

        static DatasetShape WithBadSelection(bool badQuestion, params Column[] otherColumns) {
            const string bad = "subject\0line";
            var columns = new List<Column> { Text(bad), Text("reply") };
            columns.AddRange(otherColumns);
            return DatasetShape.Read(columns, true, true, false, false,
                badQuestion ? bad : "reply", badQuestion ? "reply" : bad);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SelectionWithZero_CannotMakeAPair(bool badQuestion) {
            NotReady(WithBadSelection(badQuestion), DataMark.NotForTraining, "Forge does not know its columns.");
            NotReady(WithBadSelection(badQuestion, Text("note")), DataMark.NeedsMapping,
                "Select one column for the question and one for the answer.");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SelectionWithZero_LeavesPlainTextReady(bool badQuestion) {
            var shape = WithBadSelection(badQuestion, Text("text"));
            Assert.Equal(DataMark.Ready, shape.Mark);
            Assert.Equal("text", shape.Kind);
            Assert.Equal("text", shape.Column);
            Assert.Null(shape.Ask);
            Assert.Null(shape.Answer);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SelectionWithZero_LeavesTheKnownPairReady(bool badQuestion) {
            var shape = WithBadSelection(badQuestion, Text("answer"), Text("question"));
            Assert.NotEqual("reply", badQuestion ? shape.Answer : shape.Ask);
            Pair(shape, "question", "answer");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SelectionWithZero_LeavesTheChatListReady(bool badQuestion) {
            var shape = WithBadSelection(badQuestion, ListOf("messages", "role", "content"));
            Assert.Equal(DataMark.Ready, shape.Mark);
            Assert.Equal("chat", shape.Kind);
            Assert.Equal("messages", shape.Column);
            Assert.Null(shape.Ask);
            Assert.Null(shape.Answer);
        }

        [Fact]
        public void TwoUsableNames_StillAllowAnExactChoice() {
            var columns = new[] { Text("topic"), Text("unused\0name"), Text("Topic") };
            NotReady(Read(columns), DataMark.NeedsMapping, "Select one column for the question and one for the answer.");
            Pair(DatasetShape.Read(columns, true, true, false, false, "Topic", "topic"), "Topic", "topic");
        }

        [Fact]
        public void ZeroInAKnownName_DoesNotMakeAnAutomaticMatch() {
            var shape = Read(ListOf("messages\0", "role", "content"), Text("question\0"), Text("answer"), Text("text"));
            Assert.Equal(DataMark.Ready, shape.Mark);
            Assert.Equal("text", shape.Kind);
            Assert.Equal("text", shape.Column);
        }

        [Fact]
        public void SelectedPair_WinsOverAChatList() {
            var columns = new[] { ListOf("messages", "role", "content"), Text("reply"), Text("subject line") };
            Assert.Equal("chat", Read(columns).Kind);
            Pair(DatasetShape.Read(columns, true, true, false, false, "subject line", "reply"), "subject line", "reply");
        }

        [Fact]
        public void Selection_PreservesSpacesAroundAName() {
            var columns = new[] { Text(" subject line "), Text("\u001creply\u001f") };
            var shape = DatasetShape.Read(columns, true, true, false, false, " subject line ", "\u001creply\u001f");
            Pair(shape, " subject line ", "\u001creply\u001f");
        }

        [Fact]
        public void Selection_StillNeedsAccessParquetAndText() {
            var columns = new[] { Text("subject"), Text("reply") };
            NotReady(DatasetShape.Read(columns, false, false, true, false, "subject", "reply"), DataMark.NeedsToken,
                "This version of Forge cannot open gated datasets. Choose a public dataset.");
            NotReady(DatasetShape.Read(columns, false, false, false, false, "subject", "reply"), DataMark.NotForTraining,
                "Hugging Face has no Parquet files for it.");
            NotReady(DatasetShape.Read(columns, false, true, false, false, "subject", "reply"), DataMark.NotForTraining,
                "It has no text.");
        }

        [Theory]
        [InlineData("subject", "subject")]
        [InlineData("missing", "reply")]
        [InlineData("subject", "count")]
        [InlineData("subject", null)]
        public void Selection_NeedsTwoDifferentTextColumns(string ask, string answer) {
            var columns = new[] { Text("subject"), Text("reply"), new Column { Name = "count", Type = "int32" } };
            var shape = DatasetShape.Read(columns, true, true, false, false, ask, answer);
            NotReady(shape, DataMark.NeedsMapping, "Select one column for the question and one for the answer.");
        }

        [Fact]
        public void GatedData_NeedsATokenBeforeItCanBeReady() {
            var columns = new[] { Text("question"), Text("answer") };
            const string why = "This version of Forge cannot open gated datasets. Choose a public dataset.";
            NotReady(DatasetShape.Read(columns, true, true, true, false), DataMark.NeedsToken, why);
            NotReady(DatasetShape.Read(null, false, false, true, false), DataMark.NeedsToken, why);
            NotReady(DatasetShape.Read(columns, true, true, true, false, "answer", "question"), DataMark.NeedsToken, why);
            Pair(DatasetShape.Read(columns, true, true, true, true), "question", "answer");
        }

        [Fact]
        public void GatedData_UsesTheChosenPairOnlyWithAccess() {
            var columns = new[] { Text("subject"), Text("reply") };
            Pair(DatasetShape.Read(columns, true, true, true, true, "subject", "reply"), "subject", "reply");
            NotReady(DatasetShape.Read(columns, true, true, true, false, "subject", "reply"), DataMark.NeedsToken,
                "This version of Forge cannot open gated datasets. Choose a public dataset.");
        }

        [Fact]
        public void MissingParquetOrText_StopsEvenAKnownPair() {
            var columns = new[] { Text("question"), Text("answer") };
            NotReady(DatasetShape.Read(columns, true, false, false, false), DataMark.NotForTraining,
                "Hugging Face has no Parquet files for it.");
            NotReady(DatasetShape.Read(columns, false, true, false, false), DataMark.NotForTraining, "It has no text.");
            NotReady(DatasetShape.Read(null, true, true, false, false), DataMark.NotForTraining,
                "Forge does not know its columns.");
        }
    }
}
