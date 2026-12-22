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
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial string? SDL_GetError();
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
    private const int AllowedFrequencyChange = 0x2;

    private uint input, output;
    private bool initialized, inputPaused;
    public int OutputRate { get; private set; } = 24000;
    public uint Remaining => SDL_GetQueuedAudioSize(output);
    public void Clear() => SDL_ClearQueuedAudio(output);

    private static Fault Failure()
    {
        // SDL_GetError text may name devices or drivers; never forward it. Distinguish a
        // missing or unloadable audio backend from a device that could not be opened.
        var reason = SDL_GetError();
        var missing = string.IsNullOrEmpty(reason) || reason.Contains("SDL_Init", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("not initialized", StringComparison.OrdinalIgnoreCase);
        return new Fault(missing ? "audio_backend_unavailable" : "device_unavailable");
    }

    private static uint Open(int rate, int capture, out int actualRate)
    {
        Spec spec = new() { Frequency = rate, Format = 0x8010, Channels = 1, Samples = 512 };
        uint device = SDL_OpenAudioDevice(0, capture, ref spec, out var actual, capture == 0 ? AllowedFrequencyChange : 0);
        actualRate = actual.Frequency > 0 ? actual.Frequency : rate;
        return device != 0 ? device : throw Failure();
    }

    public void Start()
    {
        try
        {
            if (SDL_InitSubSystem(AudioSubSystem) != 0) throw Failure();
            initialized = true;
            output = Open(24000, 0, out var rate);
            OutputRate = rate;
            input = Open(16000, 1, out _);
            SDL_PauseAudioDevice(output, 0);
            SDL_PauseAudioDevice(input, 0);
            Check();
        }
        catch { throw Failure(); }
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
