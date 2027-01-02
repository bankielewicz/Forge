using System;
using System.Text;
using Forge.WslReader;
using Xunit;

namespace Forge.Core.Tests;

// The two messages between Forge and its small reader in WSL. One that is not whole and exact counts for nothing.
public class ReaderMessageTests {
    private const string Path = "/shop/Notes.md", Numbers = "E8030000" + "1B00000000000000" + "2008000000000000" + "6712000000000000";
    private const string NoNumbers = "00000000" + "0000000000000000" + "0000000000000000" + "0000000000000000";
    private static readonly FileIdentity Identity = new(1000, 27, 2080, 4711);

    [Fact]
    public void Messages_HaveOneForm() {
        Assert.Equal("46575131" + "01" + Numbers + "05000000" + "2F612E6D64", Hex(Messages.Write(new ReadRequest("/a.md", Identity))));
        Assert.Equal("46575131" + "00" + NoNumbers + "05000000" + "2F612E6D64", Hex(Messages.Write(new ReadRequest("/a.md", null))));
        Assert.Equal("46574131" + "01" + Numbers + "02000000" + "4F6B", Hex(Messages.Write(new ReadAnswer(ReadCode.Read, Identity, [0x4F, 0x6B]))));
        Assert.Equal("46574131" + "03" + NoNumbers + "00000000", Hex(Messages.Write(new ReadAnswer(ReadCode.Changed, default, []))));
    }

    [Theory]
    [InlineData("/a.md", false)]
    [InlineData("/home/me/My notes/Größe 1.TXT", true)]
    public void Request_ComesBackAsItWas(string path, bool isKnown) {
        FileIdentity? known = isKnown ? Identity : null;
        ReadRequest? back = Messages.ToRequest(Messages.Write(new ReadRequest(path, known)));
        Assert.NotNull(back);
        Assert.Equal(path, back.Path);
        Assert.Equal(known, back.Known);
    }

    [Theory]
    [InlineData(4096, true)]
    [InlineData(4097, false)]
    public void Request_TakesAPathUpToTheLimit(int length, bool isTaken) {
        byte[] message = Messages.Write(new ReadRequest("/" + new string('a', length - 1), null));
        Assert.Equal((37 + length, isTaken), (message.Length, Messages.ToRequest(message) is not null));
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("a part of the head")]
    [InlineData("one byte less")]
    [InlineData("one byte more")]
    [InlineData("another mark")]
    [InlineData("the mark of the answer")]
    [InlineData("another version")]
    [InlineData("a length below zero")]
    [InlineData("another code")]
    [InlineData("no path")]
    [InlineData("an identity for a new file")]
    [InlineData("no identity for a known file")]
    [InlineData("no UTF-8")]
    public void Request_ThatIsNotExactCountsForNothing(string fault) {
        byte[] whole = Messages.Write(new ReadRequest(Path, null));
        Assert.NotNull(Messages.ToRequest(whole));
        byte[] broken = fault switch {
            "another code" => With(whole, 4, 2),
            "no path" => With(whole[..37], 33, 0),
            "an identity for a new file" => With(whole, 5, 1),
            "no identity for a known file" => With(whole, 4, 1),
            "no UTF-8" => With(whole, 40, 0xFF),
            _ => Broken(whole, fault)
        };
        Assert.Null(Messages.ToRequest(broken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(32768)]
    public void Answer_ComesBackWithItsText(int length) {
        byte[] text = Encoding.ASCII.GetBytes(new string('a', length));
        ReadAnswer? back = Messages.ToAnswer(Messages.Write(new ReadAnswer(ReadCode.Read, Identity, text)));
        Assert.NotNull(back);
        Assert.Equal((ReadCode.Read, Identity, length), (back.Code, back.File, back.Bytes.Length));
        Assert.True(back.Bytes.AsSpan().SequenceEqual(text));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Answer_GivesAReasonWithoutAText(int code) {
        ReadAnswer? back = Messages.ToAnswer(Messages.Write(new ReadAnswer((ReadCode)code, default, [])));
        Assert.NotNull(back);
        Assert.Equal((code, 0), ((int)back.Code, back.Bytes.Length));
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("a part of the head")]
    [InlineData("one byte less")]
    [InlineData("one byte more")]
    [InlineData("another mark")]
    [InlineData("the mark of the request")]
    [InlineData("another version")]
    [InlineData("a length below zero")]
    [InlineData("code 0")]
    [InlineData("code 6")]
    [InlineData("code 255")]
    [InlineData("a text without an identity")]
    [InlineData("a reason with a text")]
    [InlineData("a reason with an identity")]
    [InlineData("one byte over the limit")]
    public void Answer_ThatIsNotExactCountsForNothing(string fault) {
        byte[] whole = Messages.Write(new ReadAnswer(ReadCode.Read, Identity, [0x4F, 0x6B]));
        Assert.NotNull(Messages.ToAnswer(whole));
        byte[] broken = fault switch {
            "code 0" => With(whole, 4, 0),
            "code 6" => With(whole, 4, 6),
            "code 255" => With(whole, 4, 255),
            "a text without an identity" => Messages.Write(new ReadAnswer(ReadCode.Read, default, [0x4F, 0x6B])),
            "a reason with a text" => Messages.Write(new ReadAnswer(ReadCode.Changed, default, [0x4F, 0x6B])),
            "a reason with an identity" => Messages.Write(new ReadAnswer(ReadCode.Changed, Identity, [])),
            "one byte over the limit" => Messages.Write(new ReadAnswer(ReadCode.Read, Identity, new byte[32769])),
            _ => Broken(whole, fault)
        };
        Assert.Null(Messages.ToAnswer(broken));
    }

    private static string Hex(byte[] message) => Convert.ToHexString(message);

    private static byte[] With(byte[] message, int at, byte value) {
        byte[] other = (byte[])message.Clone();
        other[at] = value;
        return other;
    }

    private static byte[] Broken(byte[] whole, string fault) => fault switch {
        "nothing" => [],
        "a part of the head" => whole[..20],
        "one byte less" => whole[..^1],
        "one byte more" => [.. whole, 0],
        "another mark" => With(whole, 0, (byte)'X'),
        "the mark of the answer" => With(whole, 2, (byte)'A'),
        "the mark of the request" => With(whole, 2, (byte)'Q'),
        "another version" => With(whole, 3, (byte)'2'),
        "a length below zero" => With(whole, 36, 0x80),
        _ => throw new ArgumentOutOfRangeException(nameof(fault))
    };
}
