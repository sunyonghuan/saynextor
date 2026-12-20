using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Netor.Seenextor.App;

// SDL2 queue mode (no managed callbacks from the audio thread).
internal sealed partial class WakeInput : IDisposable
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
    private uint input;
    private bool initialized;

    public void Open()
    {
        if (SDL_InitSubSystem(0x10) != 0) throw new IOException();
        initialized = true;
        Spec desired = new() { Frequency = 16000, Format = 0x8120, Channels = 1, Samples = 512 };
        input = SDL_OpenAudioDevice(0, 1, ref desired, out _, 0);
        if (input == 0) throw new IOException();
        SDL_PauseAudioDevice(input, 0);
    }

    public unsafe bool Read(float[] data)
    {
        if (SDL_GetAudioDeviceStatus(input) != 1) throw new IOException();
        var size = SDL_GetQueuedAudioSize(input);
        if (size > 64000) throw new IOException();
        uint bytes = (uint)data.Length * sizeof(float);
        if (size < bytes) return false;
        fixed (float* samples = data)
            if (SDL_DequeueAudio(input, (byte*)samples, bytes) != bytes) throw new IOException();
        return true;
    }

    public void Dispose()
    {
        if (input != 0) SDL_CloseAudioDevice(input);
        if (initialized) SDL_QuitSubSystem(0x10);
    }
}