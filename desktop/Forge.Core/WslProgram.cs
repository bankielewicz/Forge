using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Forge.Core.ReaderMessages;

namespace Forge.Core;

// A program that Forge started, with its three streams.
internal interface IStartedProgram : IDisposable {
    Stream Input { get; }
    Stream Output { get; }
    Stream Errors { get; }

    // Gives the exit code when the program has ended.
    Task<int> EndAsync();

    // Ends this program and no other one.
    void Kill();
}

// Runs the reader one time: it gets the message, and its answer counts only when it is whole and the program ended well.
internal static class WslProgram {
    public const int MostErrors = 64 * 1024;

    public static Task<byte[]> RunAsync(ProcessStartInfo start, byte[] request, CancellationToken cancel) =>
        RunAsync(() => new StartedProgram(start), request, cancel);

    // It gives its result only when the program has ended, also after a stop. So the limit of reads counts each program that still runs.
    internal static async Task<byte[]> RunAsync(Func<IStartedProgram> launch, byte[] request, CancellationToken cancel) {
        cancel.ThrowIfCancellationRequested();
        using IStartedProgram program = launch();
        using CancellationTokenRegistration stop = cancel.Register(() => End(program));
        Task<bool> given = GiveAsync(program, request);
        Task<byte[]?> answer = TakeAsync(program, program.Output, Messages.MostAnswer), errors = TakeAsync(program, program.Errors, MostErrors);
        await Task.WhenAll(given, answer, errors);
        int code = await program.EndAsync();
        cancel.ThrowIfCancellationRequested();
        // What the program says about an error can hold a path, so Forge reads it to its end and shows it nowhere.
        if (code == 0 && await given && await errors is not null && await answer is { } bytes) return bytes;
        throw new ProjectRefusal(ProjectProblem.WslReaderNotReady);
    }

    private static void End(IStartedProgram program) {
        try {
            program.Kill();
        } catch (Exception) {
            // It has ended already, or Windows does not allow it. The run waits for its end in both cases.
        }
    }

    private static async Task<bool> GiveAsync(IStartedProgram program, byte[] request) {
        try {
            await using Stream input = program.Input;
            await input.WriteAsync(request);
            await input.FlushAsync();
            return true;
        } catch (Exception) {
            return false;
        }
    }

    // Gives all that the program says, or nothing when that is too much. Then the program ends too.
    private static async Task<byte[]?> TakeAsync(IStartedProgram program, Stream from, int most) {
        try {
            byte[] bytes = new byte[most + 1];
            int count = await from.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count <= most) return bytes[..count];
        } catch (Exception) {
            // A broken stream counts as nothing.
        }
        End(program);
        return null;
    }

    private sealed class StartedProgram(ProcessStartInfo start) : IStartedProgram {
        private readonly Process _process = Process.Start(start) ?? throw new ProjectRefusal(ProjectProblem.WslReaderNotReady);

        public Stream Input => _process.StandardInput.BaseStream;

        public Stream Output => _process.StandardOutput.BaseStream;

        public Stream Errors => _process.StandardError.BaseStream;

        public async Task<int> EndAsync() {
            await _process.WaitForExitAsync();
            return _process.ExitCode;
        }

        public void Kill() => _process.Kill();

        public void Dispose() {
            using (_process)
            using (Input)
            using (Output)
            using (Errors) { }
        }
    }
}
