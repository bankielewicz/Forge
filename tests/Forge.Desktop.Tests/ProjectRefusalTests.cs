using System.Net;
using System.Windows.Controls;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// What the person learns when the server says no, and what stays.
public class ProjectRefusalTests {
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "The server requires an API key", "This version cannot supply an API key.")]
    [InlineData(HttpStatusCode.Forbidden, "The server refused the request", "The check sent no question and no text of the file.")]
    public void Check_ThatIsRefusedKeepsTheWork(HttpStatusCode code, string title, string reason) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        d.ChooseFile();
        pc.Llama.Instead["GET /props"] = () => PretendLlama.Json("{}", code);
        d.CheckServer();
        Assert.Equal((title, "Rules.md, no server, no answer"), (d.Read("WorkTitle"), pc.Holds));
        Assert.Contains(reason, d.Read("WorkDetail"));
        Assert.Contains("The check sent no question and no text of the file.", d.Read("WorkDetail"));
        Assert.Equal((1, 0), (pc.Llama.Connections, pc.Llama.Sends));
        d.Click("NextButton");
        Assert.Equal(("PortBox", "8080", 1), (d.Focus, d.Part<TextBox>("PortBox").Text, pc.Llama.Connections));
        pc.Llama.Instead.Clear();
        d.CheckServer();
        Assert.Equal(("Rules.md, lamp-7b, no answer", "(hidden)", 2), (pc.Holds, d.Read("WorkTitle"), pc.Llama.Connections));
    });

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "The server requires an API key")]
    [InlineData(HttpStatusCode.Forbidden, "The server refused the request")]
    public void Send_ThatIsRefusedIsNotRepeated(HttpStatusCode code, string title) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        pc.Llama.Instead["POST /v1/chat/completions"] = () => PretendLlama.Json("{}", code);
        d.AskForReview();
        d.Decide();
        string detail = d.Read("WorkDetail");
        Assert.Equal((title, "none", 1), (d.Read("WorkTitle"), d.Decision, pc.Llama.Sends));
        Assert.Contains("The question and the text of the file may have reached the server.", detail);
        Assert.Contains("Sending again needs a new review.", detail);
        Assert.DoesNotContain("Nothing was sent", detail);
        Assert.Equal((StandInComputer.Question, "Rules.md, no server, no answer", "NextButton"), (pc.State.Question, pc.Holds, d.Focus));

        pc.Llama.Instead.Clear();
        d.Click("NextButton");
        d.CheckServer();
        Assert.Equal(("none", 1), (d.Decision, pc.Llama.Sends));
        d.AskForReview();
        Assert.StartsWith("Send to the local model?", d.Decision);
        Assert.Equal(1, pc.Llama.Sends);
        d.Decide();
        Assert.Equal(("No. Offer a repair.", 2), (d.Reply(), pc.Llama.Sends));
    });
}
