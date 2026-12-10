using System;
using System.Linq;
using Xunit;

namespace Forge.Native.Tests {
    public class StatsTests {
        [Fact]
        public void Get_GivesCodeAndBody_WithTheKeyHeader() {
            using (var srv = new TinyServer((i, h) => TinyServer.Ok("llamacpp:tokens 5"))) {
                using (var st = new LlamaStats(TinyServer.Connect(srv.Port))) {
                    var r = st.Get(srv.Url("/metrics"), "fake-key-123").Result;
                    Assert.Equal(new[] { "200", "llamacpp:tokens 5" }, r);
                    Assert.Contains("Authorization: Bearer fake-key-123", srv.Heads.First());
                    Assert.False(st.Spent);
                }
            }
        }

        [Fact]
        public void Get_WithNoKey_SendsNoKeyHeader() {
            using (var srv = new TinyServer((i, h) => TinyServer.Code(404, "nope"))) {
                using (var st = new LlamaStats(TinyServer.Connect(srv.Port))) {
                    var r = st.Get(srv.Url("/slots"), "").Result;
                    Assert.Equal(new[] { "404", "nope" }, r);
                    Assert.DoesNotContain("Authorization", srv.Heads.First());
                }
            }
        }

        [Fact]
        public void Requests_UseTheOneConnection() {
            using (var srv = new TinyServer((i, h) => TinyServer.Ok("n" + i))) {
                using (var st = new LlamaStats(TinyServer.Connect(srv.Port))) {
                    Assert.Equal("n0", st.Get(srv.Url("/metrics"), "").Result[1]);
                    Assert.Equal("n1", st.Get(srv.Url("/slots"), "").Result[1]);
                    Assert.Equal(1, srv.Connections);
                    Assert.False(st.Spent);
                }
            }
        }

        [Fact]
        public void ConnectionClose_MakesItSpent_AndNoSecondConnectionIsMade() {
            using (var srv = new TinyServer((i, h) => TinyServer.Ok("last", "Connection: close\r\n"))) {
                using (var st = new LlamaStats(TinyServer.Connect(srv.Port))) {
                    var r = st.Get(srv.Url("/metrics"), "").Result;
                    Assert.Equal("200", r[0]);
                    Assert.True(st.Spent);
                    var r2 = st.Get(srv.Url("/metrics"), "").Result;
                    Assert.Equal(new[] { "0", "" }, r2);
                    Assert.Equal(1, srv.Connections);
                }
            }
        }

        [Fact]
        public void AConnectionThatEnds_GivesCodeZero_AndSpent() {
            using (var srv = new TinyServer((i, h) => null)) {
                using (var st = new LlamaStats(TinyServer.Connect(srv.Port))) {
                    Assert.Equal(new[] { "0", "" }, st.Get(srv.Url("/metrics"), "").Result);
                    Assert.Equal(new[] { "0", "" }, st.Get(srv.Url("/metrics"), "").Result);
                    Assert.True(st.Spent);
                    Assert.Equal(1, srv.Connections);
                }
            }
        }

        [Fact]
        public void ABodyOverFourMegabytes_GivesCodeZero() {
            var big = new string('x', (4 << 20) + 10);
            using (var srv = new TinyServer((i, h) => TinyServer.Ok(big))) {
                using (var st = new LlamaStats(TinyServer.Connect(srv.Port))) {
                    Assert.Equal("0", st.Get(srv.Url("/metrics"), "").Result[0]);
                }
            }
        }

        [Fact]
        public void Dispose_ClosesASocketThatWasNeverUsed() {
            using (var srv = new TinyServer((i, h) => TinyServer.Ok("x"))) {
                var sock = TinyServer.Connect(srv.Port);
                Assert.True(Wait.Until(() => srv.Connections == 1));
                new LlamaStats(sock).Dispose();
                Assert.True(Wait.Until(() => srv.ClosedByClient == 1), "the server side saw the end of the connection");
            }
        }

        [Fact]
        public void Dispose_AfterUse_ClosesTheConnection() {
            using (var srv = new TinyServer((i, h) => TinyServer.Ok("x"))) {
                var st = new LlamaStats(TinyServer.Connect(srv.Port));
                Assert.Equal("200", st.Get(srv.Url("/metrics"), "").Result[0]);
                st.Dispose();
                Assert.True(Wait.Until(() => srv.ClosedByClient == 1));
                st.Dispose();
            }
        }
    }
}
