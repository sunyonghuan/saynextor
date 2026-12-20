namespace Netor.Seenextor.Core;

public enum VoiceStage
{
    Wake, PreviewBusy, Released, ConfigMissing, Restore, RestoreCancelled, ConfigReady,
    OpenProvider, Configure, Start, Connect, Attach, Voice, Instructions, Tools, Device,
    Connected, Welcome, WelcomeSent, WelcomeDisabled, AwaitAudio, FirstAudioQueued, Stream, ProviderExit
}

public static class VoiceLog
{
    public static void Mark(VoiceStage stage, string? code = null)
    {
        try
        {
            var safe = code switch
            {
                null => "",
                "invalid_argument" or "auth_failed" or "device_unavailable" or "audio_backend_unavailable" or "network_error" or
                "timeout" or "cancelled" or "protocol_error" or "internal_error" => " " + code,
                "shape-InvalidOperationException" or "shape-InvalidCastException" or "shape-NullReferenceException" or "shape-KeyNotFoundException" or "shape-FormatException" => " " + code,
                _ => " internal_error"
            };
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (root.Length == 0) return;
            var dir = Directory.CreateDirectory(Path.Combine(root, "Seenextor", "Diagnostics"));
            var file = new FileInfo(Path.Combine(dir.FullName, "voice.log"));
            using var mutex = new Mutex(false, "Local\\SeenextorVoiceLog");
            try { if (!mutex.WaitOne(50)) return; } catch (AbandonedMutexException) { }
            try
            {
                if (file.Exists && file.Length >= 131072) File.Move(file.FullName, file.FullName + ".1", true);
                File.AppendAllText(file.FullName, $"{DateTime.UtcNow:O} {stage}{safe}\n");
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception) { /* Never block recovery on diagnostics. */ }
    }
}
