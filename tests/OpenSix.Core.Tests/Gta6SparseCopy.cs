using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Tests;

/// <summary>
/// A game archive of many GB as a sparse file: as long as the game's, with its tables and only what a test reads of the
/// rest. Everything else in it is zeros and takes no room.
/// </summary>
static class Gta6SparseCopy
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle file, uint code, nint input, uint inputSize, nint output, uint outputSize, out uint returned, nint overlapped);

    /// <param name="whole">Entries (nested archives and files, by path) copied with all they hold.</param>
    /// <param name="tables">Nested archives of which only the tables are copied.</param>
    public static void Make(string source, string target, Rpf9Keys keys, IEnumerable<string> whole, IEnumerable<string>? tables = null)
    {
        const uint setSparse = 0x900C4;
        using var input = File.OpenRead(source);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite);
        if (!DeviceIoControl(output.SafeFileHandle, setSparse, 0, 0, 0, 0, out _, 0))
            throw new Win32Exception();
        output.SetLength(input.Length);
        void Copy(long at, long length)
        {
            var data = new byte[1 << 20];
            input.Position = output.Position = at;
            for (long left = length; left > 0;)
            {
                int part = (int)Math.Min(left, data.Length);
                input.ReadExactly(data, 0, part);
                output.Write(data, 0, part);
                left -= part;
            }
        }
        void Tables(long at, long size)
        {
            var head = new byte[Rpf9Header.Size];
            input.Position = at;
            input.ReadExactly(head);
            var header = Rpf9Header.Parse(head);
            Copy(at, header.PayloadStart);
            Copy(at + size - header.TrailerSize, header.TrailerSize);
        }
        Tables(0, input.Length);
        using var archive = Rpf9Archive.Open(source, keys);
        Rpf9Entry Entry(string path) => archive.Entries.First(e => e.NameHash == Rpf9Names.Hash(path));
        // (Every nested archive's header: an install finds where each starts by them.)
        foreach (var nested in archive.Entries.Where(e => e.IsArchive))
            Copy(nested.Offset, Rpf9Header.Size);
        foreach (var entry in whole.Select(Entry))
            Copy(entry.Offset, entry.StoredSize);
        foreach (var entry in (tables ?? []).Select(Entry))
            Tables(entry.Offset, entry.StoredSize);
    }
}
