using System.Reflection;
using System.Runtime.InteropServices;

namespace OpenSix.Core.Media;

/// <summary>
/// A Bink 2 video, decoded by the user's own copy of RAD's Bink 2 library. GTA VI's movies are a Bink 2 revision
/// ("KB2n") newer than the PC libraries other Rockstar games ship, but the game folder holds the Xbox build of the
/// library, Bink2Scarlett.dll: an ordinary x64 DLL that imports standard Windows API sets, XAudio2 and the Xbox GDK's
/// xmem.dll, for which OpenSix supplies a stand-in (Media\Native\xmem.c). Nothing of RAD's is shipped.
/// </summary>
public sealed class Bink2Video : IDisposable
{
    public const string LibraryName = "Bink2Scarlett.dll";
    const uint SurfaceBgrx = 3;
    const uint CopyAll = 0x80000000;
    // BinkOpen flag: play the sound tracks named by BinkSetSoundTrack.
    const uint OpenSoundTracks = 0x4000;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nint OpenDelegate([MarshalAs(UnmanagedType.LPStr)] string name, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void HandleDelegate(nint bink);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DoFrameDelegate(nint bink);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void GotoDelegate(nint bink, uint frame, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CopyDelegate(nint bink, nint destination, int pitch, uint height, uint x, uint y, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SwitchDelegate(nint bink, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nint ErrorDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SoundSystemDelegate(nint open, nuint parameter);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void SoundTrackDelegate(uint count, uint[] tracks);

    sealed class Library
    {
        public required OpenDelegate Open;
        public required HandleDelegate Close;
        public required DoFrameDelegate DoFrame;
        public required HandleDelegate NextFrame;
        public required GotoDelegate Goto;
        public required CopyDelegate Copy;
        public required SwitchDelegate Pause;
        public required SwitchDelegate SoundOnOff;
        public required ErrorDelegate Error;
        public SoundSystemDelegate? SetSoundSystem;
        public SoundTrackDelegate? SetSoundTrack;
        public nint OpenXAudio2;
    }

    static readonly object Gate = new();
    static readonly Dictionary<string, Library> Libraries = new(StringComparer.OrdinalIgnoreCase);

    readonly Library library;
    nint bink;
    int current = -1;

    public int Width { get; }
    public int Height { get; }
    public int FrameCount { get; }
    public double FrameRate { get; }
    public double Duration => FrameRate > 0 ? FrameCount / FrameRate : 0;
    /// <summary>True when the soundtrack plays through XAudio2 as frames are decoded.</summary>
    public bool HasSound { get; }

    Bink2Video(Library library, nint bink, bool sound)
    {
        this.library = library;
        this.bink = bink;
        // The handle points at the library's BINK structure: width, height, frame count, current frame, last frame,
        // frame rate and its divisor come first.
        Width = Marshal.ReadInt32(bink, 0);
        Height = Marshal.ReadInt32(bink, 4);
        FrameCount = Marshal.ReadInt32(bink, 8);
        int rate = Marshal.ReadInt32(bink, 20), divisor = Marshal.ReadInt32(bink, 24);
        FrameRate = divisor > 0 ? (double)rate / divisor : 30;
        HasSound = sound;
    }

    /// <summary>The library in a GTA VI install, or null when the folder has none.</summary>
    public static string? FindLibrary(string gameFolder)
    {
        string path = Path.Combine(gameFolder, LibraryName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Opens a Bink 2 file with the library at <paramref name="libraryPath"/>, with its sound if it can.</summary>
    public static Bink2Video Open(string libraryPath, string file, bool sound = true)
    {
        var library = Load(libraryPath);
        lock (Gate)
        {
            bool withSound = sound && library.SetSoundSystem != null && library.OpenXAudio2 != 0 && XAudio2Output.Engine is { } engine
                && library.SetSoundSystem(library.OpenXAudio2, (nuint)engine) != 0;
            if (!withSound && library.SetSoundSystem != null)
                library.SetSoundSystem(0, 0);
            // The movies carry more than one sound track; the first is the soundtrack.
            uint flags = 0;
            if (withSound && library.SetSoundTrack != null)
            {
                library.SetSoundTrack(1, [0]);
                flags |= OpenSoundTracks;
            }
            nint handle = library.Open(file, flags);
            if (handle == 0)
                throw new InvalidDataException($"Bink could not open the video: {LastError(library)}");
            return new Bink2Video(library, handle, withSound);
        }
    }

    static string LastError(Library library) => Marshal.PtrToStringAnsi(library.Error()) ?? "unknown error";

    static Library Load(string libraryPath)
    {
        lock (Gate)
        {
            if (Libraries.TryGetValue(libraryPath, out var loaded))
                return loaded;
            // The library imports xmem.dll by name; a module of that name already in the process satisfies it.
            NativeLibrary.Load(WriteMemoryStandIn());
            // Both stay loaded: the library keeps threads and global state for the life of the process.
            var handle = NativeLibrary.Load(libraryPath);
            T Export<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));
            var library = new Library
            {
                Open = Export<OpenDelegate>("BinkOpen"),
                Close = Export<HandleDelegate>("BinkClose"),
                DoFrame = Export<DoFrameDelegate>("BinkDoFrame"),
                NextFrame = Export<HandleDelegate>("BinkNextFrame"),
                Goto = Export<GotoDelegate>("BinkGoto"),
                Copy = Export<CopyDelegate>("BinkCopyToBuffer"),
                Pause = Export<SwitchDelegate>("BinkPause"),
                SoundOnOff = Export<SwitchDelegate>("BinkSetSoundOnOff"),
                Error = Export<ErrorDelegate>("BinkGetError"),
                SetSoundSystem = NativeLibrary.TryGetExport(handle, "BinkSetSoundSystem", out var setSound)
                    ? Marshal.GetDelegateForFunctionPointer<SoundSystemDelegate>(setSound) : null,
                OpenXAudio2 = NativeLibrary.TryGetExport(handle, "BinkOpenXAudio2", out var openXAudio2) ? openXAudio2 : 0,
                SetSoundTrack = NativeLibrary.TryGetExport(handle, "BinkSetSoundTrack", out var setTrack)
                    ? Marshal.GetDelegateForFunctionPointer<SoundTrackDelegate>(setTrack) : null,
            };
            Libraries[libraryPath] = library;
            return library;
        }
    }

    static string WriteMemoryStandIn()
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("OpenSix.Native.xmem.dll")
            ?? throw new InvalidOperationException("The xmem stand-in is missing from OpenSix.Core.");
        var bytes = new byte[resource.Length];
        resource.ReadExactly(bytes);
        string folder = Path.Combine(AppDataFolder.Path, "Native");
        string path = Path.Combine(folder, "xmem.dll");
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, bytes);
        }
        return path;
    }

    // Forward jumps up to this many frames are decoded frame by frame rather than with the library's seek.
    const int SequentialLimit = 90;

    /// <summary>
    /// Decodes frame <paramref name="frame"/> (from 0) into 32-bit BGRX pixels, <paramref name="pitch"/> bytes a row.
    /// Each frame is decoded from the one before it, so a short step forward decodes every frame in between; going
    /// back or far ahead uses the library's seek, which decodes from the nearest key frame.
    /// </summary>
    public void DecodeFrame(int frame, byte[] pixels, int pitch)
    {
        ObjectDisposedException.ThrowIf(bink == 0, this);
        frame = Math.Clamp(frame, 0, Math.Max(0, FrameCount - 1));
        if (pitch < Width * 4 || pixels.Length < pitch * Height)
            throw new ArgumentException("The pixel buffer is too small for the video.", nameof(pixels));
        if (frame != current)
        {
            if (frame > current && frame - current <= SequentialLimit)
            {
                // The library stands on the frame after the last one decoded (or on the first, before any).
                if (current >= 0)
                    library.NextFrame(bink);
                for (int skipped = current + 1; skipped < frame; skipped++)
                {
                    library.DoFrame(bink);
                    library.NextFrame(bink);
                }
            }
            else
                library.Goto(bink, (uint)frame + 1, 0);
            library.DoFrame(bink);
            current = frame;
        }
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            library.Copy(bink, pin.AddrOfPinnedObject(), pitch, (uint)Height, 0, 0, SurfaceBgrx | CopyAll);
        }
        finally
        {
            pin.Free();
        }
    }

    /// <summary>Pauses or resumes the soundtrack, which otherwise plays on as frames are decoded.</summary>
    public void SetPaused(bool paused)
    {
        if (bink != 0)
            library.Pause(bink, paused ? 1 : 0);
    }

    /// <summary>Turns the soundtrack on or off (off for stepping, scrubbing or other speeds).</summary>
    public void SetSound(bool on)
    {
        if (bink != 0 && HasSound)
            library.SoundOnOff(bink, on ? 1 : 0);
    }

    public void Dispose()
    {
        if (bink == 0)
            return;
        lock (Gate)
            library.Close(bink);
        bink = 0;
    }

    /// <summary>The process's XAudio2 engine and mastering voice, created once for Bink's soundtracks.</summary>
    static class XAudio2Output
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateDelegate(out nint engine, uint flags, uint processor);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateMasteringVoiceDelegate(nint engine, out nint voice, uint channels,
            uint sampleRate, uint flags, nint device, nint effects, int category);

        static readonly Lazy<nint> engine = new(Create);

        public static nint? Engine => engine.Value == 0 ? null : engine.Value;

        static nint Create()
        {
            try
            {
                var library = NativeLibrary.Load("XAudio2_9.dll");
                var create = Marshal.GetDelegateForFunctionPointer<CreateDelegate>(NativeLibrary.GetExport(library, "XAudio2Create"));
                if (create(out nint xaudio, 0, 1) < 0 || xaudio == 0)
                    return 0;
                // IXAudio2::CreateMasteringVoice is the eighth method of the interface.
                nint vtable = Marshal.ReadIntPtr(xaudio);
                var createMastering = Marshal.GetDelegateForFunctionPointer<CreateMasteringVoiceDelegate>(Marshal.ReadIntPtr(vtable, 7 * IntPtr.Size));
                return createMastering(xaudio, out nint voice, 0, 0, 0, 0, 0, 6) >= 0 && voice != 0 ? xaudio : 0;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                return 0;
            }
        }
    }
}
