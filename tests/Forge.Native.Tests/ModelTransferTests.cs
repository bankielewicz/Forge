// The record of one part of a model, and the exact files of that model. The lines in this file are written by hand and their
// digests come from sha256sum, so the expected form never comes from the code under test.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Native.Tests {
    public class ModelTransferTests {
        const string Repo = "example/Small-GGUF", Group = "small", Leaf = "small.gguf", Rel = "one/small.gguf";
        const string Zeros40 = "2c34ce1df23b838c5abf2a7f6437cca3d3067ed509ff25f11df6b11b582b51eb";     // of 40 zero bytes
        const string Zeros35 = "0d5535e13cc9708d0ff0289af2fae27e564b6bcbcd9242f5140d96957744a517";
        const string Nothing = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        const string PlainSet = "49467189f262edee7ced6016b573d826eba2e9c2a6425c0367bc87f65aced5a3";
        const string PictureSet = "a47db9cda45aa31b7d599ca6c20a33533f91a421853da54b556570d44b8c0a43";
        const string SplitSet = "03adba21aa49925dba8b115a8c7ec16573ff81e582e319c7020fe5cc474cbe76";
        const string CaseSet = "d1c8ea68d716fd66eb5a13efbd0b527beb4780a080b169a489ad94a9006e4325";      // the same two parts in a folder, one -OF- and one -oF-
        const string LowerSet = "a3b9a2230315d0c0f61e5a2bf51ebe3a55558493bd92c44a38b66693dc53bad2";     // and with -of- in both
        const string Identity = "00000000000000a1000000000000000b000000000000000c";
        const long Written = 638712345678901234, Created = 638712340000000000;
        static readonly string Commit = new string('c', 40), LongCommit = new string('d', 64);
        static readonly string Place = new string('a', 64), Id = new string('b', 32);

        static ModelFile Named(string rel, long size = 40, string sha = Zeros40) {
            return new ModelFile(rel.Substring(rel.LastIndexOf('/') + 1), rel, size, sha);
        }

        static ModelFile Picture() { return Named("pictures/mmproj-small.gguf"); }

        static ModelSet Plain(string revision = null, ModelFile picture = null) {
            return new ModelSet(Repo, revision ?? Commit, Group, new[] { Named(Rel) }, picture);
        }

        static ModelFile[] Parts() {
            return new[] { Named("big-00001-of-00002.gguf"), Named("big-00002-of-00002.gguf", 35, Zeros35) };
        }

        static ModelFile[] PartsInAnotherCase() {
            return new[] { Named("Q4/big-00001-OF-00002.gguf"), Named("Q4/big-00002-oF-00002.gguf", 35, Zeros35) };
        }

        static ModelMark Make(ModelSet set, string phase, long offset, string prefix) {
            bool saved = phase != "writing";
            return ModelMark.Create(set, Place, Rel, Id, phase, offset, saved ? Written : 0L, saved ? Created : 0L, saved ? Identity : "", prefix);
        }

        static string Line(string phase, string offset, string prefix, string revision) {
            bool saved = phase != "writing";
            return "{\"Format\":\"ForgeModel2\",\"Place\":\"" + Place + "\",\"Repo\":\"example/Small-GGUF\",\"Rel\":\"one/small.gguf\"" +
                ",\"Group\":\"small\",\"Size\":40,\"Sha\":\"" + Zeros40 + "\",\"Id\":\"" + Id + "\",\"Phase\":\"" + phase + "\",\"Offset\":" + offset +
                (saved ? ",\"Written\":638712345678901234,\"Created\":638712340000000000" : ",\"Written\":0,\"Created\":0") +
                ",\"Revision\":\"" + revision + "\",\"Set\":\"" + PlainSet + "\",\"File\":\"" + (saved ? Identity : "") + "\",\"Prefix\":\"" + prefix + "\"}";
        }

        static byte[] Bytes(string text) { return new UTF8Encoding(false).GetBytes(text); }

        static string Sealed(string line) { return line + "\n" + Convert.ToHexString(SHA256.HashData(Bytes(line))).ToLowerInvariant(); }

        // Exactly this error, so that a missing check cannot pass with a later one.
        static void Refuses<T>(string what, Action action) where T : Exception {
            var error = Record.Exception(action);
            Assert.True(error != null && error.GetType() == typeof(T), what + ": " + (error == null ? "accepted" : error.GetType().Name));
        }

        static void Unreadable(string what, string text) { Refuses<FormatException>(what, () => ModelMark.Read(Bytes(text))); }

        static void InCulture(string name, Action action) {
            var before = CultureInfo.CurrentCulture;
            try {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                action();
            } finally { CultureInfo.CurrentCulture = before; }
        }

        // ---- the files of a model ----

        [Fact]
        public void File_KeepsTheExactValues() {
            var file = new ModelFile("Small-1.GGUF", "a/b.c/Small-1.GGUF", 5368709121L, Zeros40);
            Assert.Equal("Small-1.GGUF", file.Name);
            Assert.Equal("a/b.c/Small-1.GGUF", file.Rel);
            Assert.Equal(5368709121L, file.Size);
            Assert.Equal(Zeros40, file.Sha);
        }

        [Fact]
        public void File_RefusesAnotherFormOfPath() {
            var paths = new[] {
                "", "/small.gguf", "one//small.gguf", "one/", "../small.gguf", "one/a..b/small.gguf", "one/.small.gguf", @"one\small.gguf",
                "C:small.gguf", "one/small.txt", "one/gguf", "one/small.gguf ", " one/small.gguf", "one/small.gguf\n",
                "one/sm" + (char)0xE4 + "ll.gguf", "one/small.gguf" + (char)0xAD, new string('a', 508) + ".gguf"
            };
            for (int i = 0; i < paths.Length; i++) Refuses<ArgumentException>("path " + i, () => Named(paths[i]));
            Assert.Equal(512, Named(new string('a', 507) + ".gguf").Rel.Length);
        }

        [Fact]
        public void File_RefusesConvertedOrOtherValues() {
            var cases = new[] {
                new object[] { "Small.gguf", Rel, 40L, Zeros40 }, new object[] { Rel, Rel, 40L, Zeros40 }, new object[] { null, Rel, 40L, Zeros40 },
                new object[] { new[] { Leaf }, Rel, 40L, Zeros40 }, new object[] { Leaf, null, 40L, Zeros40 }, new object[] { Leaf, new[] { Rel }, 40L, Zeros40 },
                new object[] { Leaf, Rel, null, Zeros40 }, new object[] { Leaf, Rel, 0L, Zeros40 }, new object[] { Leaf, Rel, -1L, Zeros40 },
                new object[] { Leaf, Rel, 40, Zeros40 }, new object[] { Leaf, Rel, 40.0, Zeros40 }, new object[] { Leaf, Rel, "40", Zeros40 },
                new object[] { Leaf, Rel, new[] { 40L }, Zeros40 }, new object[] { Leaf, Rel, 40L, null }, new object[] { Leaf, Rel, 40L, "" },
                new object[] { Leaf, Rel, 40L, Zeros40.Substring(1) }, new object[] { Leaf, Rel, 40L, Zeros40 + "0" },
                new object[] { Leaf, Rel, 40L, Zeros40.ToUpperInvariant() }, new object[] { Leaf, Rel, 40L, Zeros40 + "\n" },
                new object[] { Leaf, Rel, 40L, new[] { Zeros40 } }
            };
            for (int i = 0; i < cases.Length; i++) {
                var c = cases[i];
                Refuses<ArgumentException>("case " + i, () => new ModelFile(c[0], c[1], c[2], c[3]));
            }
        }

        // ---- the set ----

        [Theory]
        [InlineData("en-US")]
        [InlineData("tr-TR")]
        [InlineData("ar-SA")]
        public void Set_HasTheExactDigestInEachCulture(string culture) {
            InCulture(culture, () => {
                Assert.Equal(PlainSet, Plain().Digest);
                Assert.Equal(PictureSet, Plain(null, Picture()).Digest);
                Assert.Equal(SplitSet, new ModelSet(Repo, LongCommit, "big", Parts(), null).Digest);
            });
        }

        [Fact]
        public void Set_DigestChangesWithEachPartOfTheSource() {
            var one = new[] { Named(Rel) };
            var sets = new[] {
                Plain(), Plain(null, Picture()), Plain(null, Named("mmproj-small.gguf")), Plain(null, Named("pictures/mmproj-other.gguf")),
                Plain(null, Named("pictures/mmproj-small.gguf", 41)), Plain(null, Named("pictures/mmproj-small.gguf", 40, Zeros35)),
                new ModelSet("example/Other", Commit, Group, one, null), new ModelSet("Example/Small-GGUF", Commit, Group, one, null),
                new ModelSet(Repo, Commit, "Small", one, null), new ModelSet(Repo, Commit, Group, new[] { Named("two/small.gguf") }, null),
                new ModelSet(Repo, Commit, Group, new[] { Named("one/Small.gguf") }, null), new ModelSet(Repo, Commit, Group, new[] { Named(Rel, 41) }, null),
                new ModelSet(Repo, Commit, Group, new[] { Named(Rel, 40, Zeros35) }, null)
            };
            Assert.Equal(sets.Length, sets.Select(s => s.Digest).Distinct(StringComparer.Ordinal).Count());
        }

        [Fact]
        public void Set_TakesOnlyOneWholeModelInOrder() {
            var one = Named("big-00001-of-00003.gguf");
            var two = Named("big-00002-of-00003.gguf");
            var three = Named("big-00003-of-00003.gguf");
            var cases = new ModelFile[][] {
                null, new ModelFile[0], new ModelFile[] { null }, new[] { one, two, null }, new[] { Named(Rel), Named("one/other.gguf") },
                new[] { one }, new[] { one, two }, new[] { two, three }, new[] { one, three, two }, new[] { two, one, three }, new[] { one, two, two },
                new[] { one, two, three, three }, new[] { one, two, Named("big-00004-of-00003.gguf") }, new[] { Named("big-00000-of-00003.gguf"), one, two },
                new[] { one, two, Named("bag-00003-of-00003.gguf") }, new[] { one, two, Named("big-00003-of-00004.gguf") }, new[] { one, two, Named("big.gguf") },
                new[] { Named("big.gguf"), two, three }, new[] { Named("big-00001-of-00000.gguf") }
            };
            for (int i = 0; i < cases.Length; i++) Refuses<ArgumentException>("files " + i, () => new ModelSet(Repo, Commit, "big", cases[i], null));

            var mixed = new[] { Named("a/Big-00001-of-00002.gguf"), Named("b/big-00002-of-00002.GGUF") };
            foreach (var files in new[] { new[] { one, two, three }, mixed, new[] { Named("one-00001-of-00001.gguf") } })
                Assert.Equal(64, new ModelSet(Repo, Commit, "big", files, null).Digest.Length);
        }

        [Fact]
        public void Set_RefusesNamesThatDifferOnlyInCase() {
            Refuses<ArgumentException>("the same name", () => Plain(null, Named("pictures/small.gguf")));
            Refuses<ArgumentException>("another case", () => Plain(null, Named("pictures/SMALL.gguf")));
            Refuses<ArgumentException>("a later part", () => new ModelSet(Repo, Commit, "big", Parts(), Named("Big-00002-of-00002.gguf")));
            // The Turkish i is another letter only for people.
            InCulture("tr-TR", () => Refuses<ArgumentException>("a Turkish computer",
                () => new ModelSet(Repo, Commit, "mini", new[] { Named("mini.gguf") }, Named("pictures/MINI.gguf"))));
        }

        // The list takes such parts as one model, so the set takes them too, with each name and path exactly as it came.
        [Fact]
        public void Set_KeepsTheNamesOfPartsInAnotherCase() {
            var files = PartsInAnotherCase();
            var set = new ModelSet(Repo, Commit, "big", files, null);
            Assert.Equal(CaseSet, set.Digest);
            Assert.Equal(Commit, set.Revision);
            Assert.Same(files[0], set.Find("Q4/big-00001-OF-00002.gguf"));
            Assert.Same(files[1], set.Find("Q4/big-00002-oF-00002.gguf"));
            foreach (var rel in new[] { "Q4/big-00001-of-00002.gguf", "Q4/big-00002-OF-00002.gguf", "q4/big-00001-OF-00002.gguf" }) Assert.Null(set.Find(rel));

            var lower = new[] { Named("Q4/big-00001-of-00002.gguf"), Named("Q4/big-00002-of-00002.gguf", 35, Zeros35) };
            Assert.Equal(LowerSet, new ModelSet(Repo, Commit, "big", lower, null).Digest);
        }

        [Fact]
        public void Set_RefusesAnIncompleteModelInAnotherCase() {
            var files = PartsInAnotherCase();
            ModelFile one = files[0], two = files[1];
            var cases = new[] {
                new[] { one }, new[] { two }, new[] { two, one }, new[] { one, one }, new[] { one, two, two },
                new[] { one, Named("Q4/big-00003-OF-00002.gguf") }, new[] { Named("big-00001-OF-00003.gguf"), Named("big-00003-OF-00003.gguf") }
            };
            for (int i = 0; i < cases.Length; i++) Refuses<ArgumentException>("files " + i, () => new ModelSet(Repo, Commit, "big", cases[i], null));
        }

        [Fact]
        public void Set_RefusesAnInexactSource() {
            var files = new[] { Named(Rel) };
            var repos = new object[] {
                null, "", "example", "/x", "example/", "a/b/c", "example/Small GGUF", "example/a..b", "-example/x", "example/.x", "example/x\n",
                "example/" + new string('a', 97), new string('a', 97) + "/x", "ex" + (char)0xE4 + "mple/x", "example/x" + (char)0xAD, new[] { Repo }
            };
            var revisions = new object[] {
                null, "", "main", "refs/pr/1", new string('c', 39), new string('c', 41), new string('c', 63), new string('c', 65), new string('C', 40),
                new string('g', 40), " " + Commit, Commit + "\n", Commit + (char)0x200B, new[] { Commit }, 40L
            };
            var groups = new object[] { null, "", ".small", "a/b", "small ", "small\n", new string('a', 256), "sm" + (char)0xE4 + "ll", new[] { Group } };
            for (int i = 0; i < repos.Length; i++) Refuses<ArgumentException>("repository " + i, () => new ModelSet(repos[i], Commit, Group, files, null));
            for (int i = 0; i < revisions.Length; i++) Refuses<ArgumentException>("commit " + i, () => new ModelSet(Repo, revisions[i], Group, files, null));
            for (int i = 0; i < groups.Length; i++) Refuses<ArgumentException>("group " + i, () => new ModelSet(Repo, Commit, groups[i], files, null));
        }

        [Fact]
        public void Set_KeepsItsFilesAndFindsThemByExactPath() {
            var parts = Parts();
            var first = parts[0];
            var set = new ModelSet(Repo, Commit, "big", parts, Picture());
            parts[0] = parts[1];
            Assert.Same(first, set.Find("big-00001-of-00002.gguf"));
            Assert.Equal(35, set.Find("big-00002-of-00002.gguf").Size);
            Assert.Equal("mmproj-small.gguf", set.Find("pictures/mmproj-small.gguf").Name);
            // PowerShell would make the right path of the last three for a method that takes a text.
            var others = new object[] {
                "BIG-00001-of-00002.gguf", "mmproj-small.gguf", "big-00001-of-00002.gguf" + (char)0xAD, "", null, 40L,
                new[] { "big-00001-of-00002.gguf" }, new object[] { "big-00001-of-00002.gguf" }, new StringBuilder("big-00001-of-00002.gguf")
            };
            foreach (var rel in others) Assert.Null(set.Find(rel));
            Assert.Equal(Repo, set.Repo);
            Assert.Equal(Commit, set.Revision);
            Assert.Equal("big", set.Group);
        }

        // ---- the record ----

        [Theory]
        [InlineData("writing", 0L, "", 40, "260b2505a98ce2e6850f1faa3da06c3286eabb232a834a2d523f91413de94a0b")]
        [InlineData("stable", 35L, Zeros35, 40, "45ac51a1b6c5306dfdd8f6660fb9a8afc34bf6ff7107e82c5c401f1b53d02db6")]
        [InlineData("stable", 35L, Zeros35, 64, "d81ab3bce94172425093a700dd20a905080dd724bc360c821e9509a5b1c28720")]
        [InlineData("stable", 0L, Nothing, 40, "f7680873b64fc1387f1ca068ca268a8e4c62970529686a283e84549769ca102b")]
        [InlineData("stable", 40L, "", 40, "a37ae1ba922dac84563eb4fbb2e555c6ae72d547a2ce8309366c429cc39fc359")]
        [InlineData("rejected", 40L, "", 40, "d21167447b617ac1492384c3a7471054781edb04d796b729fbb653a800b64834")]
        public void Record_IsExactWhenMadeAndWhenRead(string phase, long offset, string prefix, int digits, string seal) {
            bool saved = phase != "writing";
            string revision = digits == 40 ? Commit : LongCommit;
            string line = Line(phase, offset.ToString(CultureInfo.InvariantCulture), prefix, revision);
            foreach (var culture in new[] { "en-US", "tr-TR", "ar-SA" }) InCulture(culture, () => {
                var made = Make(Plain(revision), phase, offset, prefix);
                foreach (var mark in new[] { made, ModelMark.Read(Bytes(line + "\n" + seal)) }) {
                    Assert.Equal(line, mark.Json);
                    Assert.Equal(seal, mark.Seal);
                    Assert.Equal(line + "\n" + seal, mark.Text);
                    Assert.Equal(new object[] { "ForgeModel2", Place, Repo, Rel, Group, 40L, Zeros40, Id },
                        new object[] { mark.Format, mark.Place, mark.Repo, mark.Rel, mark.Group, mark.Size, mark.Sha, mark.Id });
                    Assert.Equal(new object[] { phase, offset, saved ? Written : 0L, saved ? Created : 0L },
                        new object[] { mark.Phase, mark.Offset, mark.Written, mark.Created });
                    Assert.Equal(new object[] { revision, PlainSet, saved ? Identity : "", prefix },
                        new object[] { mark.Revision, mark.Set, mark.File, mark.Prefix });
                }
            });
        }

        [Fact]
        public void Create_NeedsNoFactsForAWriterThatHasNoFile() {
            var mark = ModelMark.Create(Plain(), Place, Rel, Id, "writing", null, null, null, null, null);
            Assert.Equal(Make(Plain(), "writing", 0, "").Text, mark.Text);
        }

        static ModelMark From(object[] v) { return ModelMark.Create(Plain(), v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8]); }

        // The values fit as a whole. Then each single change is refused.
        static void Change(object[] values, params (int Index, object Value)[] changes) {
            Assert.Equal(values[3], From(values).Phase);
            for (int i = 0; i < changes.Length; i++) {
                var changed = (object[])values.Clone();
                changed[changes[i].Index] = changes[i].Value;
                Refuses<ArgumentException>(values[3] + " at " + values[4] + ", change " + i, () => From(changed));
            }
        }

        [Fact]
        public void Create_RefusesValuesThatDoNotFitThePhase() {
            Change(new object[] { Place, Rel, Id, "writing", 0L, 0L, 0L, "", "" }, (4, 1L), (5, Written), (6, Created), (7, Identity), (8, Nothing));
            Change(new object[] { Place, Rel, Id, "stable", 0L, Written, Created, Identity, Nothing },
                (4, null), (5, 0L), (6, 0L), (7, ""), (8, ""), (8, Zeros35));
            Change(new object[] { Place, Rel, Id, "stable", 40L, Written, Created, Identity, "" },
                (4, 39L), (4, 41L), (5, 0L), (6, 0L), (7, ""), (8, Zeros40));
            Change(new object[] { Place, Rel, Id, "rejected", 40L, Written, Created, Identity, "" },
                (4, 0L), (4, 35L), (5, 0L), (6, 0L), (7, ""), (8, Zeros40));
            Change(new object[] { Place, Rel, Id, "stable", 35L, Written, Created, Identity, Zeros35 },
                (0, null), (0, ""), (0, Place.Substring(1)), (0, Place.ToUpperInvariant()), (0, Place + "\n"), (0, new[] { Place }),
                (1, null), (1, ""), (1, Leaf), (1, "one/Small.gguf"), (1, new[] { Rel }),
                (2, null), (2, ""), (2, Id.Substring(1)), (2, Id.ToUpperInvariant()), (2, Id + "\n"), (2, new[] { Id }),
                (3, null), (3, ""), (3, "Stable"), (3, "waiting"), (3, "stable "), (3, "writing"), (3, "rejected"), (3, new[] { "stable" }),
                (4, null), (4, -1L), (4, 0L), (4, 40L), (4, 41L), (4, 35), (4, 35.0), (4, "35"), (4, new[] { 35L }),
                (5, null), (5, -1L), (5, 1), (5, long.MaxValue), (5, DateTime.MaxValue.Ticks + 1),
                (6, null), (6, -1L), (6, "1"), (6, DateTime.MaxValue.Ticks + 1),
                (7, null), (7, Identity.Substring(1)), (7, Identity + "0"), (7, Identity.ToUpperInvariant()), (7, new string('0', 48)),
                (7, new string('1', 16) + new string('0', 32)), (7, new[] { Identity }),
                (8, null), (8, ""), (8, Nothing), (8, Zeros35.Substring(1)), (8, Zeros35.ToUpperInvariant()), (8, new[] { Zeros35 }));
            Refuses<ArgumentException>("no set", () => ModelMark.Create(null, Place, Rel, Id, "writing", null, null, null, null, null));
        }

        [Fact]
        public void Record_OfTheLongestValuesFitsTheLimit() {
            string rel = new string('r', 507) + ".gguf";
            var files = new[] { Named(rel, long.MaxValue) };
            var set = new ModelSet(new string('o', 96) + "/" + new string('n', 96), LongCommit, new string('g', 255), files, null);
            var mark = ModelMark.Create(set, Place, rel, Id, "stable", long.MaxValue - 1, DateTime.MaxValue.Ticks, 1L, Identity, Zeros35);
            Assert.InRange(Bytes(mark.Text).Length, 66, 4096);
            Assert.Equal(mark.Text, ModelMark.Read(Bytes(mark.Text)).Text);
        }

        [Fact]
        public void Read_RefusesEachFieldThatIsMissingDoubledOrMoved() {
            string line = Line("stable", "35", Zeros35, Commit);
            var fields = line.Substring(1, line.Length - 2).Split(',');
            Assert.Equal(16, fields.Length);
            for (int i = 0; i < fields.Length; i++) {
                string name = fields[i].Split(':')[0], value = fields[i].Substring(name.Length + 1);
                Action<string, IEnumerable<string>> refuse = (what, changed) =>
                    Unreadable(what + " " + name, Sealed("{" + string.Join(",", changed) + "}"));
                Func<string, IEnumerable<string>> with = field => fields.Take(i).Append(field).Concat(fields.Skip(i + 1));
                refuse("without", fields.Take(i).Concat(fields.Skip(i + 1)));
                refuse("twice", fields.Take(i + 1).Concat(fields.Skip(i)));
                refuse("lower case", with(name.ToLowerInvariant() + ":" + value));
                refuse("other name", with("\"Note\":" + value));
                refuse("list", with(name + ":[" + value + "]"));
                refuse("object", with(name + ":{\"Value\":" + value + "}"));
                refuse("null", with(name + ":null"));
                if (i > 0) refuse("moved", fields.Skip(i).Take(1).Concat(fields.Take(i)).Concat(fields.Skip(i + 1)));
            }
        }

        [Fact]
        public void Read_RefusesAnotherFormOfAValue() {
            string line = Line("stable", "35", Zeros35, Commit);
            var edits = new[] {
                ("\"ForgeModel2\"", "\"Forge1\""), ("\"ForgeModel2\"", "\"ForgeModel3\""), ("\"ForgeModel2\"", "\"forgemodel2\""),
                ("\"Size\":40", "\"Size\":40.0"), ("\"Size\":40", "\"Size\":4e1"), ("\"Size\":40", "\"Size\":\"40\""), ("\"Size\":40", "\"Size\": 40"),
                ("\"Size\":40", "\"Size\":040"), ("\"Size\":40", "\"Size\":0"), ("\"Size\":40", "\"Size\":-40"), ("\"Size\":40", "\"Size\":true"),
                ("\"Size\":40", "\"Size\":9223372036854775808"), ("\"Offset\":35", "\"Offset\":35.5"), ("\"Offset\":35", "\"Offset\":41"),
                ("\"Offset\":35", "\"Offset\":-1"), ("638712345678901234", "638712345678901234.5"), ("638712345678901234", "0"),
                ("638712340000000000", "3155378976000000000"), ("\"stable\"", "\"Stable\""), ("\"stable\"", "\"waiting\""), ("\"stable\"", "\"writing\""),
                ("\"stable\"", "\"rejected\""), ("one/small.gguf", "one\\/small.gguf"), ("one/small.gguf", "one/../small.gguf"), ("one/small.gguf", "one/small.txt"),
                (Repo, "example"), ("\"small\"", "\"\""), (Place, Place.ToUpperInvariant()), (Id, Id.Substring(1)), (Zeros40, Zeros40.ToUpperInvariant()),
                (Commit, "main"), (Commit, ""), (Commit, Commit.Substring(1)), (Commit, Commit.ToUpperInvariant()), (PlainSet, ""),
                (PlainSet, PlainSet.Substring(1)), (PlainSet, PlainSet.ToUpperInvariant()), (Identity, ""), (Identity, new string('0', 48)),
                (Identity, Identity.ToUpperInvariant()), (Identity, Identity + "0"), (Zeros35, ""), (Zeros35, Nothing), (Zeros35, Zeros35.ToUpperInvariant()),
                ("{\"Format\"", "{\"Note\":1,\"Format\""), ("{\"Format\"", " {\"Format\""), ("{\"Format\"", "{ \"Format\""), ("\"}", "\",\"Note\":\"\"}"),
                ("\"}", "\"}{}"), ("\"}", "\"} "), ("\"}", "\",}"), ("\"}", "\""), ("\"}", "\"}//")
            };
            for (int i = 0; i < edits.Length; i++) {
                string changed = line.Replace(edits[i].Item1, edits[i].Item2);
                Assert.NotEqual(line, changed);
                Unreadable("edit " + i, Sealed(changed));
            }
            foreach (var other in new[] { "[" + line + "]", "[]", "{}", "35", "\"text\"", "null", "", "{" }) Unreadable("another value", Sealed(other));
        }

        [Fact]
        public void Read_RefusesAnotherSealOrHiddenBytes() {
            string line = Line("stable", "35", Zeros35, Commit), text = Sealed(line), seal = text.Substring(line.Length + 1);
            Assert.Equal(text, ModelMark.Read(Bytes(text)).Text);
            var texts = new List<string> {
                "", "\n", line, line + "\n", "\n" + seal, text + "\n", text + "\r", text + " ", text + "\n" + seal, "\n" + text, line + "\r\n" + seal,
                line + "\n\n" + seal, line + "\n " + seal, line + "\n" + seal.ToUpperInvariant(), line + "\n" + seal.Substring(1), line + "\n" + Zeros40,
                text.PadRight(4096), text.PadRight(4097)
            };
            // A comparison of words does not see some of these characters. A comparison of bytes does.
            foreach (int hidden in new[] { 0, 0xAD, 0x200B, 0x200D, 0xFEFF }) {
                texts.Add(text + (char)hidden);
                texts.Add((char)hidden + text);
                texts.Add(line + "\n" + (char)hidden + seal);
                texts.Add(Sealed(line + (char)hidden));
                texts.Add(Sealed(line.Replace("\"small\"", "\"small" + (char)hidden + "\"")));
            }
            for (int i = 0; i < texts.Count; i++) Unreadable("text " + i, texts[i]);
            Refuses<FormatException>("no bytes", () => ModelMark.Read(null));
            Refuses<FormatException>("a byte that is no text", () => ModelMark.Read(Bytes(text).Append((byte)0xFF).ToArray()));
            Refuses<FormatException>("two bytes for each character", () => ModelMark.Read(Encoding.Unicode.GetBytes(text)));
        }

        [Fact]
        public void Fits_OnlyTheSameFilesCommitAndPlace() {
            var mark = ModelMark.Read(Bytes(Make(Plain(), "stable", 35, Zeros35).Text));
            Assert.True(mark.Fits(Plain(), Place, Rel));
            var one = new[] { Named(Rel) };
            var others = new[] {
                null, Plain(LongCommit), Plain(new string('e', 40)), Plain(null, Picture()), new ModelSet("Example/Small-GGUF", Commit, Group, one, null),
                new ModelSet(Repo, Commit, "Small", one, null), new ModelSet(Repo, Commit, Group, new[] { Named(Rel, 41) }, null),
                new ModelSet(Repo, Commit, Group, new[] { Named(Rel, 40, Zeros35) }, null), new ModelSet(Repo, Commit, "big", Parts(), null)
            };
            for (int i = 0; i < others.Length; i++) Assert.False(mark.Fits(others[i], Place, Rel), "set " + i);
            var places = new object[] {
                null, "", new string('b', 64), Place + (char)0xAD, Place.ToUpperInvariant(), 40L, new[] { Place }, new object[] { Place }, new StringBuilder(Place)
            };
            var rels = new object[] { null, "", Leaf, "one/Small.gguf", Rel + (char)0, 40L, new[] { Rel }, new object[] { Rel }, new StringBuilder(Rel) };
            for (int i = 0; i < places.Length; i++) Assert.False(mark.Fits(Plain(), places[i], Rel), "place " + i);
            for (int i = 0; i < rels.Length; i++) Assert.False(mark.Fits(Plain(), Place, rels[i]), "path " + i);
        }

        [Fact]
        public void Fits_ComparesTheFileAndNotOnlyTheSet() {
            // Both parts have the same set. A record of the first part says nothing about the second one.
            var set = new ModelSet(Repo, Commit, "big", Parts(), null);
            var first = ModelMark.Create(set, Place, "big-00001-of-00002.gguf", Id, "writing", null, null, null, null, null);
            Assert.True(first.Fits(set, Place, "big-00001-of-00002.gguf"));
            Assert.False(first.Fits(set, Place, "big-00002-of-00002.gguf"));

            // These records have the digest of the right set, but the size or the digest of another file.
            string line = Line("writing", "0", "", Commit);
            foreach (var changed in new[] { line.Replace("\"Size\":40", "\"Size\":41"), line.Replace(Zeros40, Zeros35) }) {
                Assert.NotEqual(line, changed);
                Assert.False(ModelMark.Read(Bytes(Sealed(changed))).Fits(Plain(), Place, Rel));
            }
        }

        [Fact]
        public void Errors_DoNotRepeatAValue() {
            var errors = new[] {
                Record.Exception(() => new ModelFile("private.gguf", "private name/private.gguf", 40L, Zeros40)),
                Record.Exception(() => new ModelSet("private name/x", Commit, Group, new[] { Named(Rel) }, null)),
                Record.Exception(() => ModelMark.Create(Plain(), "private", Rel, Id, "writing", null, null, null, null, null)),
                Record.Exception(() => ModelMark.Read(Bytes(Sealed("{\"private\":1}")))),
                Record.Exception(() => ModelMark.Read(Bytes(Sealed("private"))))
            };
            foreach (var error in errors) {
                Assert.NotNull(error);
                Assert.DoesNotContain("private", error.ToString());
            }
        }

        // HashPrefixAsync(Stream source, long offset, CancellationToken cancel) returns Task<string>.
        // The caller has already verified the handle. The worker owns it even if the window closes.
        [Theory]
        [InlineData(0, Nothing)]
        [InlineData(35, Zeros35)]
        public async Task Prefix_HashesEveryStoppedByteAndClosesBeforeReturning(int size, string digest) {
            using var source = new MemoryStream(new byte[size], false);
            Assert.Equal(digest, await ModelMark.HashPrefixAsync(source, size, CancellationToken.None));
            Assert.False(source.CanRead);
        }

        [Fact]
        public async Task Prefix_AnEditAtTheLastByteChangesTheDigestAtTheSameOffset() {
            var bytes = new byte[35];
            bytes[34] = 1;
            using var source = new MemoryStream(bytes, false);
            string digest = await ModelMark.HashPrefixAsync(source, bytes.Length, CancellationToken.None);
            Assert.NotEqual(Zeros35, digest);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), digest);
            Assert.False(source.CanRead);
        }

        [Theory]
        [InlineData(34)]
        [InlineData(36)]
        public async Task Prefix_RefusesAChangedLengthAndClosesTheStream(int actual) {
            using var source = new MemoryStream(new byte[actual], false);
            await Assert.ThrowsAsync<InvalidDataException>(() => ModelMark.HashPrefixAsync(source, 35, CancellationToken.None));
            Assert.False(source.CanRead);
        }

        [Fact]
        public async Task Prefix_CancelledBeforeStartStillReleasesTheStream() {
            using var source = new MemoryStream(new byte[35], false);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ModelMark.HashPrefixAsync(source, 35, new CancellationToken(true)));
            Assert.False(source.CanRead);
        }

        static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);      // no test waits so long, except when it fails

        // A part of only zeros. The test decides what each read gives, so it can hold the worker, break the stream or change its length.
        sealed class PartStream : Stream {
            readonly Func<int, int> answer;
            readonly TaskCompletionSource closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            public long Size;
            public int Reads, Most;

            public PartStream(long size, Func<int, int> answer) { Size = size; this.answer = answer; }

            public Task Closed { get { return closed.Task; } }
            public override bool CanRead { get { return !closed.Task.IsCompleted; } }
            public override bool CanSeek { get { return true; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return Size; } }
            public override long Position { get; set; }

            public override int Read(byte[] buffer, int offset, int count) {
                Reads++;
                Most = Math.Max(Most, count);
                int size = answer(count);
                Array.Clear(buffer, offset, size);
                Position += size;
                return size;
            }

            protected override void Dispose(bool disposing) { closed.TrySetResult(); base.Dispose(disposing); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        // The first read says that it began, and it ends only when the test permits it.
        static Func<int, int> Held(TaskCompletionSource began, ManualResetEventSlim release, params int[] sizes) {
            int next = 0;
            return most => {
                began.TrySetResult();
                if (!release.Wait(Soon)) throw new TimeoutException();
                return next < sizes.Length ? sizes[next++] : 0;
            };
        }

        [Fact]
        public async Task Prefix_ReadsALongPartInBoundedPieces() {
            const int size = 5 * 1024 * 1024 + 3;
            int left = size;
            using var source = new PartStream(size, most => { int now = Math.Min(left, Math.Min(most, 700001)); left -= now; return now; });
            Assert.Equal(Convert.ToHexString(SHA256.HashData(new byte[size])).ToLowerInvariant(),
                await ModelMark.HashPrefixAsync(source, size, CancellationToken.None));
            Assert.InRange(source.Most, 1, 1024 * 1024);
            Assert.False(source.CanRead);
        }

        [Fact]
        public async Task Prefix_CancelledDuringTheWorkReadsNoMoreAndReleasesTheStream() {
            var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            using var cancel = new CancellationTokenSource();
            using var source = new PartStream(35, Held(began, release, 20, 15));
            var work = ModelMark.HashPrefixAsync(source, 35, cancel.Token);
            await began.Task.WaitAsync(Soon);
            // The call came back while the read still waits, so the caller has a free thread.
            Assert.False(work.IsCompleted);
            Assert.True(source.CanRead);
            cancel.Cancel();
            release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
            Assert.Equal(1, source.Reads);
            Assert.False(source.CanRead);
        }

        [Fact]
        public async Task Prefix_AFailedReadReachesTheCallerAndReleasesTheStream() {
            int reads = 0;
            using var source = new PartStream(35, most => reads++ == 0 ? 20 : throw new IOException("cut"));
            var error = await Assert.ThrowsAsync<IOException>(() => ModelMark.HashPrefixAsync(source, 35, CancellationToken.None));
            Assert.Equal("cut", error.Message);
            Assert.False(source.CanRead);
        }

        // The right length at the start proves nothing about the end: a file can lose or get bytes while the worker reads it.
        [Theory]
        [InlineData(34, 35)]        // it ends early and still says the old length
        [InlineData(36, 35)]        // it gives one byte more than it says
        [InlineData(35, 36)]        // it gives every byte and then says another length
        public async Task Prefix_RefusesALengthThatChangesDuringTheWork(int given, int end) {
            int left = given;
            PartStream source = null;
            source = new PartStream(35, most => { int now = Math.Min(left, 20); left -= now; source.Size = end; return now; });
            using (source) {
                await Assert.ThrowsAsync<InvalidDataException>(() => ModelMark.HashPrefixAsync(source, 35, CancellationToken.None));
                Assert.False(source.CanRead);
            }
        }

        [Fact]
        public async Task Prefix_RefusesAnOffsetBelowZeroAndClosesTheStream() {
            using var source = new MemoryStream(new byte[0], false);
            await Assert.ThrowsAsync<InvalidDataException>(() => ModelMark.HashPrefixAsync(source, -1, CancellationToken.None));
            Assert.False(source.CanRead);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Prefix_ClosesTheStreamWhenNobodyWaitsForTheAnswer(bool cancelled) {
            var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            using var cancel = new CancellationTokenSource();
            using var source = new PartStream(35, Held(began, release, 20, 15));
            _ = ModelMark.HashPrefixAsync(source, 35, cancel.Token);
            await began.Task.WaitAsync(Soon);
            Assert.False(source.Closed.IsCompleted);
            if (cancelled) cancel.Cancel();
            release.Set();
            await source.Closed.WaitAsync(Soon);
        }

        // ---- the ID of a real file ----

        static string IdOf(string path) {
            using (var file = File.OpenRead(path)) {
                var info = new FileInfo(path);
                return LlamaGui.MoveProof.Capture(file.SafeFileHandle, info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks).FileId;
            }
        }

        [Fact]
        public void Record_KeepsTheIdOfAFileThatMoves() {
            string dir = Directory.CreateTempSubdirectory("forge-unit-").FullName;
            try {
                string part = Path.Combine(dir, "part"), work = Path.Combine(dir, "work");
                File.WriteAllBytes(part, new byte[35]);
                var info = new FileInfo(part);
                var made = ModelMark.Create(Plain(), Place, Rel, Id, "stable", info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks,
                    IdOf(part), Zeros35);
                string saved = ModelMark.Read(Bytes(made.Text)).File;
                File.Move(part, work);
                File.Copy(work, part);
                Assert.Equal(saved, IdOf(work));
                Assert.NotEqual(saved, IdOf(part));
            } finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public async Task Prefix_LeavesTheRealFileFreeForItsMove() {
            string dir = Directory.CreateTempSubdirectory("forge-unit-").FullName;
            try {
                string work = Path.Combine(dir, "work"), part = Path.Combine(dir, "part");
                File.WriteAllBytes(work, new byte[35]);
                var source = new FileStream(work, FileMode.Open, FileAccess.Read, FileShare.Read);
                Assert.Equal(Zeros35, await ModelMark.HashPrefixAsync(source, 35, CancellationToken.None));
                File.Move(work, part);              // an open handle without FileShare.Delete would stop this move
                using (File.Open(part, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            } finally { Directory.Delete(dir, true); }
        }
    }
}
