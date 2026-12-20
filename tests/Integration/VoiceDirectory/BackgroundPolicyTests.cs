using System;
using Netor.Seenextor.Core;

internal static class BackgroundPolicyTests
{
    public static void Run()
    {
        var policy = new BackgroundPolicy();
        if (policy.Close(true, true) != CloseDisposition.Hide || !policy.CanListen(true,"idle",true))
            throw new Exception("Hiding must keep the host active");
        foreach (var state in new[]{"starting", "speaking", "listening", "stopping", "recovering"})
            if (policy.CanListen(true,state,true)) throw new Exception("Device conflict");
        if (policy.CanListen(true,"idle",false) || policy.CanListen(false,"idle",true))
            throw new Exception("Missing device release or preference");
        if (policy.Close(false,true) != CloseDisposition.Shutdown || policy.CanListen(true,"idle",true)
            || policy.Close(true,true) != CloseDisposition.Ignore || new BackgroundPolicy().Close(true,false) != CloseDisposition.Shutdown)
            throw new Exception("Invalid shutdown transition");
    }
}
