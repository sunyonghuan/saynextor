using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Netor.Saynextor.Providers.Local;

// SDL2 queue mode (no managed callbacks from the audio thread).
internal sealed partial class Audio : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Spec
    {
        public int Frequency;
        public ushort Format;
        public byte Channels, Silence;
        public ushort Samples, Padding;
        public uint Size;
        public nint Callback, Userdata;
    }

    private const string Lib = "SDL2";
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SDL_GetError();
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SDL_InitSubSystem(uint flags);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void SDL_QuitSubSystem(uint flags);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint SDL_OpenAudioDevice(nint name, int capture, ref Spec desired, out Spec actual, int changes);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void SDL_CloseAudioDevice(uint id);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void SDL_PauseAudioDevice(uint id, int pause);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SDL_GetAudioDeviceStatus(uint id);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint SDL_GetQueuedAudioSize(uint id);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void SDL_ClearQueuedAudio(uint id);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial uint SDL_DequeueAudio(uint id, byte* data, uint length);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int SDL_QueueAudio(uint id, byte* data, uint length);

    private const uint AudioSubSystem = 0x10;
    private const ushort S16LE = 0x8010;

    private uint input, output;
    private bool initialized, inputPaused;
    public int OutputRate => Mp3Decoder.Rate;
    public uint Remaining => SDL_GetQueuedAudioSize(output);
    public void Clear() => SDL_ClearQueuedAudio(output);

    private static Fault Failure()
    {
        // SDL_GetError text may name devices or drivers; never forward it. Distinguish a
        // missing or unloadable audio backend from a device that could not be opened.
        // SDL owns the returned buffer. Copy it without freeing it.
        var reason = Marshal.PtrToStringUTF8(SDL_GetError());
        var missing = string.IsNullOrEmpty(reason) || reason.Contains("SDL_Init", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("not initialized", StringComparison.OrdinalIgnoreCase);
        return new Fault(missing ? "audio_backend_unavailable" : "device_unavailable");
    }

    internal static bool MatchesPcm(int rate, int actualRate, ushort format, byte channels) =>
        actualRate == rate && format == S16LE && channels == 1;

    private static uint Open(int rate, int capture)
    {
        Spec spec = new() { Frequency = rate, Format = S16LE, Channels = 1, Samples = 512 };
        // Keep queue bytes in mono S16LE. SDL converts to the hardware format internally.
        uint device = SDL_OpenAudioDevice(0, capture, ref spec, out var actual, changes: 0);
        if (device == 0) throw Failure();
        if (MatchesPcm(rate, actual.Frequency, actual.Format, actual.Channels))
            return device;

        SDL_CloseAudioDevice(device);
        throw new Fault("device_unavailable");
    }

    public void Start()
    {
        try
        {
            if (SDL_InitSubSystem(AudioSubSystem) != 0) throw Failure();
            initialized = true;
            output = Open(OutputRate, 0);
            input = Open(16000, 1);
            SDL_PauseAudioDevice(output, 0);
            SDL_PauseAudioDevice(input, 0);
            Check();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new Fault("audio_backend_unavailable");
        }
    }

    private void Check()
    {
        if ((input != 0 && !inputPaused && SDL_GetAudioDeviceStatus(input) != 1) || SDL_GetAudioDeviceStatus(output) != 1)
            throw Failure();
    }

    public void PauseInput(bool pause)
    {
        if (input == 0) return;
        inputPaused = pause;
        SDL_PauseAudioDevice(input, pause ? 1 : 0);
        if (!pause) SDL_ClearQueuedAudio(input);
    }

    public unsafe bool Read(byte[] buffer)
    {
        if (input == 0) throw Failure();
        if (inputPaused) return false;
        Check();
        uint size = SDL_GetQueuedAudioSize(input);
        if (size > 32000) throw Failure();
        if (size < buffer.Length) return false;
        fixed (byte* ptr = buffer)
            if (SDL_DequeueAudio(input, ptr, (uint)buffer.Length) != buffer.Length) throw Failure();
        return true;
    }

    public unsafe void Play(byte[] pcm, int offset, int count)
    {
        if (count <= 0) return;
        fixed (byte* ptr = pcm)
            if (SDL_QueueAudio(output, ptr + offset, (uint)count) != 0) throw Failure();
    }

    public void Dispose()
    {
        if (!initialized) return;
        if (input != 0) SDL_CloseAudioDevice(input);
        if (output != 0) SDL_CloseAudioDevice(output);
        SDL_QuitSubSystem(AudioSubSystem);
        input = output = 0;
        initialized = false;
    }
}
