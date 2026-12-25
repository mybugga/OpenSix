using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>An open window's answer: what was asked for, or what went wrong.</summary>
public interface IGta6LiveReply
{
    string? Error { get; }
}

/// <summary>
/// The line between the command line and open builder windows, so that an AI and the user can work on one thing: each
/// window listens on a named pipe of its own, open only to the same Windows user, and answers a line of JSON with another.
/// </summary>
/// <param name="prefix">What the names of these windows' pipes start with.</param>
/// <param name="window">What the window is called in messages.</param>
/// <param name="failure">An answer that says what went wrong.</param>
public sealed class Gta6LivePipe<TRequest, TReply>(string prefix, string window, Func<string, TReply> failure) where TReply : class, IGta6LiveReply
{
    const string PipeFolder = @"\\.\pipe\";
    const int MostCharacters = 64 << 20;
    static readonly TimeSpan ConnectTime = TimeSpan.FromSeconds(1), RequestTime = TimeSpan.FromSeconds(10), ReplyTime = TimeSpan.FromSeconds(90);

    int windows;

    /// <summary>How long a window that answers somebody else is waited for.</summary>
    internal TimeSpan BusyTime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Answers requests until cancelled. An <paramref name="answer"/> that fails is told to the one who asked.</summary>
    public async Task Listen(Func<TRequest, Task<TReply>> answer, CancellationToken cancellation)
    {
        string name = $"{prefix}{Environment.ProcessId}.{Interlocked.Increment(ref windows)}";
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        while (true)
        {
            await pipe.WaitForConnectionAsync(cancellation);
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                limit.CancelAfter(RequestTime);
                string line = await ReadLine(pipe, limit.Token);
                await WriteLine(pipe, await Reply(line, answer), cancellation);
                pipe.WaitForPipeDrain();
            }
            catch (Exception error) when (error is IOException || error is OperationCanceledException && !cancellation.IsCancellationRequested)
            {
                // The one who asked is gone: wait for the next.
            }
            if (pipe.IsConnected)
                pipe.Disconnect();
            else
                TryDisconnect(pipe);
        }
    }

    static void TryDisconnect(NamedPipeServerStream pipe)
    {
        try
        {
            pipe.Disconnect();
        }
        catch (InvalidOperationException)
        {
            // It was never connected or is disconnected already.
        }
    }

    async Task<TReply> Reply(string line, Func<TRequest, Task<TReply>> answer)
    {
        try
        {
            var request = JsonSerializer.Deserialize<TRequest>(line, Gta6AnimationEdit.Json) ?? throw new InvalidDataException("The request is empty.");
            return await answer(request);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Whatever it is: one bad request must not end the window's listening.
            return failure(error.Message);
        }
    }

    /// <summary>The open windows' answers to one question, by the pipe each listens on. Says so when one is too busy to answer: it may have the very file open that is asked for.</summary>
    public IReadOnlyList<(string Pipe, TReply Reply)> AskAll(TRequest request)
    {
        var found = new List<(string, TReply)>();
        foreach (string path in Directory.GetFiles(PipeFolder, prefix + "*"))
        {
            string pipe = path[PipeFolder.Length..];
            try
            {
                found.Add((pipe, Ask(pipe, request)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A window that closed just now, or another user's.
            }
        }
        return found;
    }

    /// <summary>Asks a window; its answer, or an exception with what it says went wrong.</summary>
    public TReply Ask(string pipeName, TRequest request)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Connect(pipe, pipeName);
        using var limit = new CancellationTokenSource(ReplyTime);
        try
        {
            var reply = Task.Run(async () =>
            {
                await WriteLine(pipe, request, limit.Token);
                return JsonSerializer.Deserialize<TReply>(await ReadLine(pipe, limit.Token), Gta6AnimationEdit.Json);
            }).GetAwaiter().GetResult() ?? throw new IOException($"The {window} window gave no answer.");
            return reply.Error == null ? reply : throw new InvalidOperationException(reply.Error);
        }
        catch (OperationCanceledException)
        {
            throw Busy();
        }
    }

    // A window answers one command after the other: waits for its turn.
    void Connect(NamedPipeClientStream pipe, string name)
    {
        for (var end = DateTime.UtcNow + BusyTime; ;)
            try
            {
                pipe.Connect(ConnectTime);
                return;
            }
            catch (TimeoutException)
            {
                if (Directory.GetFiles(PipeFolder, name).Length == 0)
                    throw new IOException($"The {window} window has been closed.");
                if (DateTime.UtcNow >= end)
                    throw Busy();
            }
    }

    TimeoutException Busy() => new($"The {window} window is busy: try again when it is done.");

    static async Task WriteLine<T>(Stream stream, T value, CancellationToken cancellation)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Gta6AnimationEdit.Json) + "\n"), cancellation);
        await stream.FlushAsync(cancellation);
    }

    static async Task<string> ReadLine(Stream stream, CancellationToken cancellation)
    {
        using var line = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (line.Length < MostCharacters)
        {
            int read = await stream.ReadAsync(buffer, cancellation);
            if (read == 0)
                throw new IOException("The connection closed before the message ended.");
            line.Write(buffer, 0, read);
            // A message is one line, and nothing follows it.
            if (buffer[read - 1] == '\n')
                return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length - 1);
        }
        throw new IOException("The message is too long.");
    }
}
