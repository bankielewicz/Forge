using System;
using System.Linq;
using System.Net.Sockets;
using Xunit;

namespace Forge.Native.Tests {
    public class LoadProgressFeedTests {
        static string Progress(string current, string stagesJson, string value) {
            return "data: {\"data\":{\"progress\":{\"current\":\"" + current + "\",\"stages\":" + stagesJson + ",\"value\":" + value + "}}}";
        }

        [Fact]
        public void Progress_SetsStageIndexCountAndValue() {
            var p = new LlamaLoadProgress();
            p.Feed(Progress("tensors", "[\"meta\",\"tensors\",\"warmup\"]", "0.5"));
            Assert.Equal("tensors", p.Stage);
            Assert.Equal(1, p.StageIndex);
            Assert.Equal(3, p.StageCount);
            Assert.Equal(0.5, p.Value);
        }

        [Fact]
        public void Loaded_SetsOneAndTheLastStage() {
            var p = new LlamaLoadProgress();
            p.Feed(Progress("meta", "[\"meta\",\"tensors\",\"warmup\"]", "0.2"));
            p.Feed("data: {\"data\":{\"status\":\"loaded\"}}");
            Assert.Equal(1.0, p.Value);
            Assert.Equal(2, p.StageIndex);
        }

        [Fact]
        public void Loaded_WithNoStages_KeepsIndexZero() {
            var p = new LlamaLoadProgress();
            p.Feed("data: {\"data\":{\"status\":\"loaded\"}}");
            Assert.Equal(1.0, p.Value);
            Assert.Equal(0, p.StageIndex);
        }

        [Theory]
        [InlineData("-1", 0.0)]
        [InlineData("2.5", 1.0)]
        [InlineData("\"half\"", 0.0)]
        [InlineData("1", 1.0)]
        [InlineData("0", 0.0)]
        public void Value_IsKeptFromZeroToOne(string value, double want) {
            var p = new LlamaLoadProgress();
            p.Feed(Progress("meta", "[\"meta\"]", value));
            Assert.Equal(want, p.Value);
        }

        [Theory]
        [InlineData("Bad Name")]
        [InlineData("tensors<script>")]
        [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        public void StageName_OnlyAShortPlainWord(string name) {
            var p = new LlamaLoadProgress();
            p.Feed(Progress(name, "[\"meta\"]", "0.3"));
            Assert.Equal("", p.Stage);
            Assert.Equal(0.3, p.Value);
        }

        [Fact]
        public void Stages_AtMostSixteen_AndOnlyStringsMatch() {
            var p = new LlamaLoadProgress();
            // stage names are letters and _ only
            var many = "[" + string.Join(",", Enumerable.Range(0, 20).Select(i => "\"s" + (char)('a' + i) + "\"")) + "]";
            p.Feed(Progress("sd", many, "0.1"));
            Assert.Equal(16, p.StageCount);
            Assert.Equal(3, p.StageIndex);
            p.Feed(Progress("sb", "[1,\"sb\"]", "0.1"));
            Assert.Equal(2, p.StageCount);
            Assert.Equal(1, p.StageIndex);
        }

        [Fact]
        public void NoCurrentStageOrStages_GivesEmptyStage() {
            var p = new LlamaLoadProgress();
            p.Feed("data: {\"data\":{\"progress\":{\"value\":0.4}}}");
            Assert.Equal("", p.Stage);
            Assert.Equal(0, p.StageCount);
            Assert.Equal(0.4, p.Value);
            p.Feed("data: {\"data\":{\"progress\":{\"current\":7,\"stages\":\"x\",\"value\":0.6}}}");
            Assert.Equal(0, p.StageCount);
            Assert.Equal(0.6, p.Value);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("event: progress")]
        [InlineData("data: {not json")]
        [InlineData("data: {\"data\":5}")]
        [InlineData("data: {\"other\":{}}")]
        [InlineData("data: {\"data\":{\"status\":\"loading\"}}")]
        [InlineData("data: {\"data\":{\"status\":5}}")]
        [InlineData("data: {\"data\":{\"progress\":5}}")]
        public void LinesThatAreNotProgress_ChangeNothing(string line) {
            var p = new LlamaLoadProgress();
            p.Feed(Progress("meta", "[\"meta\",\"tensors\"]", "0.25"));
            p.Feed(line);
            Assert.Equal("meta", p.Stage);
            Assert.Equal(2, p.StageCount);
            Assert.Equal(0.25, p.Value);
        }

        [Fact]
        public void ALineThatIsTooLong_ChangesNothing() {
            var p = new LlamaLoadProgress();
            var line = Progress("meta", "[\"meta\"]", "0.7") + new string(' ', 200001);
            p.Feed(line);
            Assert.Equal(0.0, p.Value);
            Assert.Equal("", p.Stage);
        }

        [Fact]
        public void Stop_SetsEverythingBack() {
            var p = new LlamaLoadProgress();
            p.Feed(Progress("tensors", "[\"meta\",\"tensors\"]", "0.5"));
            p.Stop();
            Assert.Equal(0, p.Status);
            Assert.Equal("", p.Stage);
            Assert.Equal(0, p.StageIndex);
            Assert.Equal(0, p.StageCount);
            Assert.Equal(0.0, p.Value);
        }
    }

    public class LoadProgressRunTests {
        const string Line1 = "data: {\"data\":{\"progress\":{\"current\":\"tensors\",\"stages\":[\"meta\",\"tensors\"],\"value\":0.5}}}";
        const string Line2 = "data: {\"data\":{\"progress\":{\"current\":\"tensors\",\"stages\":[\"meta\",\"tensors\"],\"value\":0.9}}}";

        [Fact]
        public void Events_AreReadAndTheStreamIsAskedAgainAfterItEnds() {
            using (var srv = new TinyServer((i, h) => TinyServer.Events(Line1))) {
                var p = new LlamaLoadProgress();
                p.Start(srv.Url("/models/sse"));
                try {
                    Assert.True(Wait.Until(() => p.Value == 0.5));
                    Assert.Equal(200, p.Status);
                    Assert.Equal("tensors", p.Stage);
                    Assert.True(Wait.Until(() => srv.Count >= 2), "asked again after the stream ended");
                    Assert.StartsWith("GET /models/sse ", srv.Heads.First());
                    Assert.DoesNotContain("Authorization", srv.Heads.First());
                } finally { p.Stop(); }
            }
        }

        [Theory]
        [InlineData(401)]
        [InlineData(403)]
        [InlineData(404)]
        public void ARefusal_IsNotAskedAgain(int code) {
            using (var srv = new TinyServer((i, h) => TinyServer.Code(code) )) {
                var p = new LlamaLoadProgress();
                p.Start(srv.Url("/models/sse"));
                try {
                    Assert.True(Wait.Until(() => p.Status == code));
                    System.Threading.Thread.Sleep(1200);
                    Assert.Equal(1, srv.Count);
                } finally { p.Stop(); }
            }
        }

        [Fact]
        public void AnotherCode_IsAskedAgain() {
            using (var srv = new TinyServer((i, h) => TinyServer.Code(503, "loading"))) {
                var p = new LlamaLoadProgress();
                p.Start(srv.Url("/models/sse"));
                try {
                    Assert.True(Wait.Until(() => srv.Count >= 2));
                    Assert.Equal(503, p.Status);
                } finally { p.Stop(); }
            }
        }

        [Fact]
        public void NoServer_KeepsStatusZeroAndAsksAgain() {
            // a port that is held for the whole test and does not listen: no other test can take it
            using (var held = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)) {
                held.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                int port = ((System.Net.IPEndPoint)held.LocalEndPoint).Port;
                var p = new LlamaLoadProgress();
                p.Start("http://127.0.0.1:" + port + "/models/sse");
                try {
                    System.Threading.Thread.Sleep(1000);
                    Assert.Equal(0, p.Status);
                } finally { p.Stop(); }
            }
        }

        [Fact]
        public void WithAKey_OneRequestOnTheGivenConnectionOnly() {
            using (var srv = new TinyServer((i, h) => TinyServer.Events(Line1))) {
                var sock = TinyServer.Connect(srv.Port);
                var p = new LlamaLoadProgress();
                p.Start(srv.Url("/models/sse"), "fake-key-123", sock);
                try {
                    Assert.True(Wait.Until(() => p.Value == 0.5));
                    System.Threading.Thread.Sleep(1200);
                    Assert.Equal(1, srv.Count);
                    Assert.Equal(1, srv.Connections);
                    Assert.Contains("Authorization: Bearer fake-key-123", srv.Heads.First());
                } finally { p.Stop(); }
            }
        }

        [Fact]
        public void WithAKeyAndNoConnection_StatusIsMinusOne() {
            using (var srv = new TinyServer((i, h) => TinyServer.Events(Line1))) {
                var p = new LlamaLoadProgress();
                p.Start(srv.Url("/models/sse"), "fake-key-123", null);
                try {
                    Assert.True(Wait.Until(() => p.Status == -1));
                    Assert.Equal(0, srv.Count);
                } finally { p.Stop(); }
            }
        }

        [Fact]
        public void AStoppedReader_WritesNothingLater() {
            using (var srv = new TinyServer((i, h) => i == 0 ? TinyServer.Events(Line1, "<HOLD>" + Line2) : null)) {
                var p = new LlamaLoadProgress();
                p.Start(srv.Url("/models/sse"));
                Assert.True(Wait.Until(() => p.Value == 0.5));
                p.Stop();
                srv.Release();
                System.Threading.Thread.Sleep(600);
                Assert.Equal(0.0, p.Value);
                Assert.Equal(0, p.Status);
            }
        }

        [Fact]
        public void ASecondStart_StopsTheFirstReader() {
            using (var srv = new TinyServer((i, h) => i == 0 ? TinyServer.Events(Line1, "<HOLD>" + Line2) : TinyServer.Code(404))) {
                var p = new LlamaLoadProgress();
                p.Start(srv.Url("/models/sse"));
                Assert.True(Wait.Until(() => p.Value == 0.5));
                p.Start(srv.Url("/models/sse"));
                Assert.True(Wait.Until(() => p.Status == 404));
                srv.Release();
                System.Threading.Thread.Sleep(600);
                Assert.Equal(0.0, p.Value);
                p.Stop();
            }
        }
    }
}
