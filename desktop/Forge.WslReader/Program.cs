using System;
using System.IO;
using System.Threading.Tasks;

namespace Forge.WslReader;

// Reads one request from its input, writes one answer to its output and ends. A fault gives only the exit code 1 and no text.
internal static class Program {
    private static readonly TimeSpan Most = TimeSpan.FromSeconds(30);

    internal static int Main() => RunInTime(() => Run(Console.OpenStandardInput(), Console.OpenStandardOutput(), new LinuxKernel()), Most);

    internal static int Run(Stream input, Stream output, IKernel kernel) {
        try {
            byte[] message = new byte[Messages.MostRequest + 1];
            int count = input.ReadAtLeast(message, message.Length, throwOnEndOfStream: false);
            if (Messages.ToRequest(message.AsSpan(0, count)) is not { } request) return 1;
            output.Write(Messages.Write(ExactFile.Read(kernel, request)));
            output.Flush();
            return 0;
        } catch (Exception) {
            return 1;
        }
    }

    // A call of Linux that hangs does not keep the program alive.
    internal static int RunInTime(Func<int> work, TimeSpan most) {
        Task<int> run = Task.Run(work);
        return Task.WaitAny([run], most) == 0 && run.IsCompletedSuccessfully ? run.Result : 1;
    }
}
