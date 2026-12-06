using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Services;

internal static class XmaDecoder
{
    internal static Func<ReadOnlyMemory<byte>, int, int, short[]>? Find()
    {
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string location = directory.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(location))
                continue;
            string candidate = Path.Combine(location, "ffmpeg.exe");
            if (File.Exists(candidate))
                return (data, rate, count) => DecodeAsync(candidate, data, rate, count).GetAwaiter().GetResult();
        }
        return null;
    }

    static async Task<short[]> DecodeAsync(string executable, ReadOnlyMemory<byte> data, int rate, int count)
    {
        if (count is <= 0 or > 64 * 1024 * 1024 || data.Length > AwcXma.MaxPayloadSize)
            throw new InvalidDataException("The XMA track exceeds the supported decoding size or has no samples.");
        byte[] header = AwcXma.CreateMonoRiffHeader(data.Length, rate);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
        };
        start.Environment.Remove("FFREPORT");
        string[] arguments = ["-nostdin", "-hide_banner", "-loglevel", "error", "-xerror",
            "-protocol_whitelist", "pipe", "-f", "wav", "-c:a", "xma2", "-i", "pipe:0",
            "-map", "0:a:0", "-af", $"atrim=end_sample={count.ToString(CultureInfo.InvariantCulture)}",
            "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1"];
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException("FFmpeg could not start.");
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException("FFmpeg could not start.", error);
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CancellationToken token = deadline.Token;
        var input = WriteInput(process.StandardInput.BaseStream, header, data, token);
        var diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            short[] pcm = await ReadPcm(process.StandardOutput.BaseStream, count, token).ConfigureAwait(false);
            await Task.WhenAll(input, diagnostics, process.WaitForExitAsync(token)).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidDataException("FFmpeg could not decode the XMA track.");
            return pcm;
        }
        catch (OperationCanceledException error) when (deadline.IsCancellationRequested)
        {
            throw new InvalidDataException("FFmpeg timed out while decoding the XMA track.", error);
        }
        catch (IOException error)
        {
            throw new InvalidDataException("FFmpeg did not return the advertised XMA samples.", error);
        }
        finally
        {
            deadline.Cancel();
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process may exit between the status check and Kill.
            }
            try
            {
                await Task.WhenAll(input, diagnostics).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                // Closing the pipes after a failed decode can interrupt their remaining I/O.
            }
        }
    }

    static async Task WriteInput(Stream stream, byte[] header, ReadOnlyMemory<byte> data, CancellationToken token)
    {
        using (stream)
        {
            await stream.WriteAsync(header, token).ConfigureAwait(false);
            await stream.WriteAsync(data, token).ConfigureAwait(false);
        }
    }

    static async Task<short[]> ReadPcm(Stream stream, int samples, CancellationToken token)
    {
        var pcm = new short[samples];
        var buffer = new byte[64 * 1024];
        for (int offset = 0; offset < pcm.Length;)
        {
            int count = Math.Min(buffer.Length / 2, pcm.Length - offset);
            await stream.ReadExactlyAsync(buffer.AsMemory(0, 2 * count), token).ConfigureAwait(false);
            for (int i = 0; i < count; i++)
                pcm[offset + i] = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(2 * i));
            offset += count;
        }
        if (await stream.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("FFmpeg returned extra samples for the XMA track.");
        return pcm;
    }
}
