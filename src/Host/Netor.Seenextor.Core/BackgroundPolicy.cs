namespace Netor.Seenextor.Core;

public enum CloseDisposition { Hide, Shutdown, Ignore }

public sealed class BackgroundPolicy
{
    public bool Exiting { get; private set; }
    public CloseDisposition Close(bool userClose, bool hasTray)
    {
        if (Exiting) return CloseDisposition.Ignore;
        if (userClose && hasTray) return CloseDisposition.Hide;
        Exiting = true;
        return CloseDisposition.Shutdown;
    }

    public bool CanListen(bool enabled, string state, bool deviceReleased) =>
        enabled && !Exiting && state == "idle" && deviceReleased;
}
