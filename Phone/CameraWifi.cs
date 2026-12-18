using System.Runtime.Versioning;
using Android.Content;
using Android.Net;
using Android.Net.Wifi;

namespace Beamly.Phone;

/// <summary>
/// Joins the camera's own Wi-Fi (Easy connection) through Android's network request, so the phone stays on it
/// although it has no internet. Android shows its own approval prompt the first time.
/// </summary>
static class CameraWifi
{
    static ConnectivityManager.NetworkCallback? callback;
    static Context? app;
    static string ssid = "", password = "";
    static int retries;
    static TaskCompletionSource<Network>? waiting;

    /// <summary>The camera's network while Beamly holds it.</summary>
    public static Network? Network { get; private set; }
    public static string State { get; private set; } = "";
    public static bool Requested => callback != null;
    public static event Action? Changed;

    public static bool Supported => OperatingSystem.IsAndroidVersionAtLeast(29);

    [SupportedOSPlatform("android29.0")]
    public static void Connect(Context c, string name, string secret)
    {
        Disconnect(c);
        (app, ssid, password, retries) = (c.ApplicationContext, name, secret, 0);
        Request();
    }

    // A network joined this way is not rejoined by Android once it drops, so Beamly asks again.
    // The user approved this network already, so Android reconnects without a prompt.
    [SupportedOSPlatform("android29.0")]
    static void Request()
    {
        if (app == null) return;
        if (callback != null) { try { Manager(app).UnregisterNetworkCallback(callback); } catch (Java.Lang.IllegalArgumentException) { } }
        var spec = new WifiNetworkSpecifier.Builder().SetSsid(ssid);
        if (password.Length > 0) spec.SetWpa2Passphrase(password);
        var request = new NetworkRequest.Builder()
            .AddTransportType(TransportType.Wifi)!
            .RemoveCapability(NetCapability.Internet)!
            .SetNetworkSpecifier(spec.Build())!
            .Build()!;
        callback = new Callback();
        State = $"Joining {ssid}…";
        Changed?.Invoke();
        Manager(app).RequestNetwork(request, callback, 30000);
    }

    /// <summary>
    /// Before a camera operation: when Beamly holds the camera's Wi-Fi but it has dropped, rejoin and wait for it.
    /// Returns at once when no direct connection is in use.
    /// </summary>
    public static void EnsureJoined(TimeSpan timeout)
    {
        if (callback == null || Network != null || !OperatingSystem.IsAndroidVersionAtLeast(29)) return;
        var wait = waiting = new TaskCompletionSource<Network>(TaskCreationOptions.RunContinuationsAsynchronously);
        retries = 0;
        Request();
        if (!wait.Task.Wait(timeout))
            throw new IOException($"Could not rejoin the camera's Wi-Fi ({ssid}). Check the camera is still in Easy connection mode.");
    }

    public static void Disconnect(Context c)
    {
        if (callback == null) return;
        try { Manager(c).UnregisterNetworkCallback(callback); } catch (Java.Lang.IllegalArgumentException) { }
        callback = null;
        waiting?.TrySetCanceled();
        Network = null;
        State = "";
        Changed?.Invoke();
    }

    static ConnectivityManager Manager(Context c) =>
        (ConnectivityManager)c.ApplicationContext!.GetSystemService(Context.ConnectivityService)!;

    sealed class Callback : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(Network network)
        {
            if (callback != this) return;
            Network = network;
            retries = 0;
            State = $"Connected to {ssid}";
            waiting?.TrySetResult(network);
            Changed?.Invoke();
        }

        public override void OnLost(Network network)
        {
            if (callback != this || !network.Equals(Network)) return;
            Network = null;
            State = $"{ssid} dropped. Rejoining…";
            Changed?.Invoke();
            Retry();
        }

        // Not found within the request's 30 s: try a few times, then wait for the next camera operation.
        public override void OnUnavailable()
        {
            if (callback != this) return;
            Network = null;
            if (retries < 3) { State = $"Looking for {ssid}…"; Changed?.Invoke(); Retry(); return; }
            State = $"{ssid} not found. Check the camera's Wi-Fi is on; Beamly tries again when you press Scan Camera or Download.";
            Changed?.Invoke();
        }

        static void Retry()
        {
            retries++;
            if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return;
            Task.Delay(1500).ContinueWith(_ => { if (callback != null && Network == null && OperatingSystem.IsAndroidVersionAtLeast(29)) Request(); });
        }
    }
}
