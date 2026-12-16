using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

// Owner-local Home re-entry. It never changes the default Home assignment or boot
// selectors. Combines instant vconf key-change notifications with an adaptive
// background timer so returning from an active app to Quiet Home feels near-instant,
// while always confirming fresh loopback PowerState=on before requesting focus.
internal sealed class NativeHomeWatcher : IDisposable
{
    private const string ForegroundKey = "memory/appfw/current_fullscreen_appid";
    private static readonly HashSet<string> SamsungHomeIds = new HashSet<string>(StringComparer.Ordinal) { "com.samsung.tv.csfs" };
    private static readonly HttpClient PowerClient = new HttpClient(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromMilliseconds(450),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromMilliseconds(850),
        MaxResponseContentBufferSize = 65536
    };

    // Paused means another app or Samsung Home is in front, which is when fast
    // Home re-entry matters. While Quiet itself is visible a slow poll suffices.
    private const int PausedPollMs = 100, ResumedPollMs = 750;
    private const int FastStableMs = 220, StableHomeMs = 450, MinSampleSpacingMs = 70, RequiredHomeSamples = 3, LiveTransitionWindowMs = 5000;
    private const int RelaunchCooldownMs = 2500, PowerNegativeCacheMs = 400;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VconfNotifyCallback(IntPtr node, IntPtr userData);

    private readonly object gate = new object();
    private readonly string selfId, statePath;
    private readonly Action<bool> onSelfForegroundChanged;
    private readonly Timer timer;
    private readonly VconfNotifyCallback foregroundCallback;
    private bool disposed, notifyRegistered, resumed, hasResumed, awaitingExternal, selfForeground;
    private int disposedFlag, busy, generation, reads, launches, reports, homeSamples, notifyEvents;
    private long graceUntil, lastLaunch, powerReadAt, homeSeenAt, lastHomeSampleAt, lastActiveAt;
    private string foreground = "", lastActiveApp = "", lastAction = "starting", lastError = "", expectedExternal = "", powerState = "unknown";
    private int lastLaunchCode = int.MinValue;

    [DllImport("libvconf.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr vconf_get_str(string key);
    [DllImport("libvconf.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int vconf_notify_key_changed(string key, VconfNotifyCallback callback, IntPtr userData);
    [DllImport("libvconf.so.0", CallingConvention = CallingConvention.Cdecl)] private static extern int vconf_ignore_key_changed(string key, VconfNotifyCallback callback);
    [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)] private static extern void free(IntPtr pointer);
    [DllImport("libcapi-appfw-app-control.so.0")] private static extern int app_control_create(out IntPtr app);
    [DllImport("libcapi-appfw-app-control.so.0")] private static extern int app_control_set_app_id(IntPtr app, string id);
    [DllImport("libcapi-appfw-app-control.so.0")] private static extern int app_control_set_operation(IntPtr app, string operation);
    [DllImport("libcapi-appfw-app-control.so.0")] private static extern int app_control_add_extra_data(IntPtr app, string key, string value);
    [DllImport("libcapi-appfw-app-control.so.0")] private static extern int app_control_send_launch_request(IntPtr app, IntPtr callback, IntPtr data);
    [DllImport("libcapi-appfw-app-control.so.0")] private static extern int app_control_destroy(IntPtr app);

    public NativeHomeWatcher(string selfId, string privateStatePath, Action<bool> onSelfForegroundChanged = null)
    {
        this.selfId = selfId ?? throw new ArgumentNullException(nameof(selfId));
        statePath = privateStatePath;
        this.onSelfForegroundChanged = onSelfForegroundChanged;
        lastLaunch = Environment.TickCount64;
        foregroundCallback = OnForegroundKeyChanged;
        TryRegisterNotify();
        timer = new Timer(Poll, null, PausedPollMs, PausedPollMs);
    }

    // Live OS-level ground truth for whether Quiet Home owns the fullscreen window.
    // Fails closed (false) if vconf cannot be read so ambient video never plays blind.
    public bool IsSelfForegroundNow()
    {
        try
        {
            string current = ReadForeground();
            bool isSelf = string.Equals(current, selfId, StringComparison.Ordinal);
            bool notify = false;
            lock (gate)
            {
                if (!disposed)
                {
                    if (selfForeground != isSelf)
                    {
                        selfForeground = isSelf;
                        notify = true;
                    }
                    foreground = current;
                }
            }
            if (notify)
                NotifySelfForeground(isSelf);
            return isSelf;
        }
        catch
        {
            return false;
        }
    }

    private void NotifySelfForeground(bool isSelf)
    {
        try { onSelfForegroundChanged?.Invoke(isSelf); }
        catch { }
    }

    private void TryRegisterNotify()
    {
        try
        {
            notifyRegistered = vconf_notify_key_changed(ForegroundKey, foregroundCallback, IntPtr.Zero) == 0;
        }
        catch { notifyRegistered = false; }
    }

    private void OnForegroundKeyChanged(IntPtr node, IntPtr userData)
    {
        try
        {
            if (Volatile.Read(ref disposedFlag) != 0)
                return;
            Interlocked.Increment(ref notifyEvents);
            ThreadPool.QueueUserWorkItem(_ => Poll(null));
        }
        catch { /* Never let a managed exception cross a native callback. */ }
    }

    public object Snapshot()
    {
        lock (gate)
            return new
            {
                self_id = selfId,
                foreground,
                last_active_app = lastActiveApp,
                last_action = lastAction,
                last_error = lastError,
                generation,
                reads,
                launches,
                last_launch_code = lastLaunchCode,
                notify_registered = notifyRegistered,
                notify_events = Volatile.Read(ref notifyEvents),
                expected_external = expectedExternal,
                external_grace_remaining_ms = Math.Max(0, graceUntil - Environment.TickCount64),
                resumed,
                has_resumed = hasResumed,
                power_state = powerState,
                power_gate = "fresh loopback on immediately before launch; " + RequiredHomeSamples + " samples over " + FastStableMs + "ms live / " + StableHomeMs + "ms cold",
                home_samples = homeSamples,
                home_observed_ms = homeSeenAt == 0 ? 0 : Math.Max(0, Environment.TickCount64 - homeSeenAt),
                disposed
            };
    }

    public void BeforeExternalLaunch(string applicationId)
    {
        lock (gate)
        {
            if (disposed)
                return;
            generation++;
            awaitingExternal = true;
            expectedExternal = applicationId ?? "";
            graceUntil = Environment.TickCount64 + 8000;
            lastAction = "external_launch_requested";
        }
        Publish();
    }

    public void ExternalLaunchCompleted(string applicationId, bool success)
    {
        lock (gate)
        {
            if (disposed)
                return;
            if (!success && expectedExternal == applicationId)
            {
                generation++;
                awaitingExternal = false;
                expectedExternal = "";
                graceUntil = 0;
            }
            lastAction = success ? "external_launch_accepted" : "external_launch_failed";
        }
        Publish();
    }

    public void Lifecycle(bool isResumed)
    {
        lock (gate)
        {
            if (disposed)
                return;
            resumed = isResumed;
            if (isResumed)
            {
                hasResumed = true;
                awaitingExternal = false;
                expectedExternal = "";
                graceUntil = 0;
                lastActiveApp = selfId;
                lastActiveAt = Environment.TickCount64;
            }
            generation++;
            lastAction = isResumed ? "ui_resumed" : "ui_paused";
        }
        try
        {
            int interval = isResumed ? ResumedPollMs : PausedPollMs;
            timer.Change(isResumed ? interval : 0, interval);
        }
        catch (ObjectDisposedException) { }
        Publish();
    }

    private static string ReadForeground()
    {
        IntPtr pointer = vconf_get_str(ForegroundKey);
        if (pointer == IntPtr.Zero)
            throw new InvalidOperationException("Foreground vconf value unavailable.");
        try
        {
            return Marshal.PtrToStringUTF8(pointer) ?? "";
        }
        finally { free(pointer); }
    }

    private async Task<bool> PowerIsOn()
    {
        // Only negative results are cached. An earlier on result cannot authorize
        // a new launch after the television has entered standby.
        lock (gate)
        {
            if (powerState != "on" && Environment.TickCount64 - powerReadAt < PowerNegativeCacheMs)
                return false;
        }
        string value = "unknown";
        try
        {
            string json = await PowerClient.GetStringAsync("http://127.0.0.1:8001/api/v2/").ConfigureAwait(false);
            using (var document = JsonDocument.Parse(json))
            {
                JsonElement device, state;
                if (document.RootElement.TryGetProperty("device", out device) && device.TryGetProperty("PowerState", out state) && state.ValueKind == JsonValueKind.String)
                    value = (state.GetString() ?? "unknown").ToLowerInvariant();
            }
        }
        catch { }
        lock (gate)
        {
            powerReadAt = Environment.TickCount64;
            powerState = value;
        }
        return value == "on";
    }

    private async void Poll(object ignored)
    {
        if (Interlocked.Exchange(ref busy, 1) != 0)
            return;
        try
        {
            string current;
            try
            {
                current = ReadForeground();
            }
            catch (Exception error)
            {
                bool errorChanged;
                lock (gate)
                {
                    if (disposed)
                        return;
                    reads++;
                    string message = error.GetType().Name + ": " + error.Message;
                    errorChanged = lastError != message || lastAction != "foreground_read_failed";
                    lastError = message;
                    lastAction = "foreground_read_failed";
                    homeSamples = 0;
                    homeSeenAt = 0;
                }
                if (errorChanged)
                    Publish();
                return;
            }
            bool changed;
            bool selfFgChanged = false;
            bool isSelfNow = string.Equals(current, selfId, StringComparison.Ordinal);
            int observedGeneration = 0;
            bool publishAndStop = false;
            bool stopWithoutPublish = false;
            bool scheduleFastRecheck = false;
            long now = Environment.TickCount64;
            lock (gate)
            {
                if (disposed)
                    return;
                reads++;
                changed = foreground != current;
                foreground = current;
                if (selfForeground != isSelfNow)
                {
                    selfForeground = isSelfNow;
                    selfFgChanged = true;
                }
                lastError = "";
                if (changed)
                {
                    generation++;
                    lastAction = "foreground_changed";
                }
                if (!SamsungHomeIds.Contains(current))
                {
                    homeSamples = 0;
                    homeSeenAt = 0;
                    lastHomeSampleAt = 0;
                    if (current.Length > 0)
                    {
                        lastActiveApp = current;
                        lastActiveAt = now;
                    }
                    if (current.Length > 0 && current != selfId && awaitingExternal)
                    {
                        awaitingExternal = false;
                        expectedExternal = "";
                        graceUntil = 0;
                        generation++;
                        lastAction = "external_foreground_observed";
                        changed = true;
                    }
                    if (current == selfId && awaitingExternal && now >= graceUntil)
                    {
                        awaitingExternal = false;
                        expectedExternal = "";
                        graceUntil = 0;
                        generation++;
                        lastAction = "external_grace_expired";
                        changed = true;
                    }
                    publishAndStop = true;
                }
                else
                {
                    if (homeSamples == 0)
                    {
                        homeSeenAt = now;
                        lastHomeSampleAt = now;
                        homeSamples = 1;
                    }
                    else if (now - lastHomeSampleAt >= MinSampleSpacingMs)
                    {
                        lastHomeSampleAt = now;
                        homeSamples++;
                    }
                    bool liveTransition = hasResumed && !string.IsNullOrEmpty(lastActiveApp) && lastActiveApp != selfId && now - lastActiveAt < LiveTransitionWindowMs;
                    int requiredStableMs = liveTransition ? FastStableMs : StableHomeMs;
                    if (homeSamples < RequiredHomeSamples || now - homeSeenAt < requiredStableMs)
                    {
                        lastAction = liveTransition ? "home_fast_confirming" : "home_waiting_for_stable_foreground";
                        scheduleFastRecheck = liveTransition;
                        publishAndStop = true;
                    }
                    else if (!hasResumed || awaitingExternal && now < graceUntil)
                        stopWithoutPublish = true;
                    else if (now - lastLaunch < RelaunchCooldownMs)
                        stopWithoutPublish = true;
                    else
                        observedGeneration = generation;
                }
            }
            if (selfFgChanged)
                NotifySelfForeground(isSelfNow);
            if (stopWithoutPublish)
                return;
            if (scheduleFastRecheck)
            {
                try { timer.Change(MinSampleSpacingMs + 10, PausedPollMs); } catch (ObjectDisposedException) { }
            }
            if (publishAndStop)
            {
                if (changed)
                    Publish();
                return;
            }
            // A stale CSFS foreground value in standby must never wake the television.
            // The power read is always taken fresh right before requesting focus.
            if (!await PowerIsOn().ConfigureAwait(false))
            {
                lock (gate)
                {
                    lastAction = "home_waiting_for_power_on";
                }
                if (changed)
                    Publish();
                return;
            }
            string fresh = ReadForeground();
            lock (gate)
            {
                long afterPower = Environment.TickCount64;
                if (disposed || generation != observedGeneration || fresh != current || !SamsungHomeIds.Contains(fresh) || awaitingExternal && afterPower < graceUntil)
                    return;
                if (afterPower - lastLaunch < RelaunchCooldownMs)
                    return;
                lastLaunch = afterPower;
                awaitingExternal = false;
                expectedExternal = "";
                graceUntil = 0;
                lastLaunchCode = LaunchSelf();
                launches++;
                generation++;
                lastAction = lastLaunchCode == 0 ? "home_reentry_requested" : "home_reentry_failed";
                if (lastLaunchCode != 0)
                    lastError = "app_control_send_launch_request rc=" + lastLaunchCode;
            }
            Publish();
        }
        catch (Exception error)
        {
            lock (gate)
            {
                if (!disposed)
                {
                    lastError = error.GetType().Name + ": " + error.Message;
                    lastAction = "watcher_error";
                }
            }
            Publish();
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    private int LaunchSelf()
    {
        IntPtr handle;
        int result = app_control_create(out handle);
        if (result != 0)
            return result;
        try
        {
            result = app_control_set_app_id(handle, selfId);
            if (result == 0)
                result = app_control_set_operation(handle, "http://tizen.org/appcontrol/operation/main");
            if (result == 0)
                result = app_control_add_extra_data(handle, "quiet_origin", "home_watcher");
            if (result == 0)
                result = app_control_send_launch_request(handle, IntPtr.Zero, IntPtr.Zero);
            return result;
        }
        finally { app_control_destroy(handle); }
    }

    private void Publish()
    {
        object state = Snapshot();
        try
        {
            string text = JsonSerializer.Serialize(state);
            File.WriteAllText(statePath, text + "\n");
        }
        catch { }
        // Explicit private diagnostics are capped per process; normal builds have no config.
        if (Interlocked.Increment(ref reports) <= 24)
            _ = NativeDiagnostics.SendAsync("watcher", JsonSerializer.Serialize(state));
    }

    public void Dispose()
    {
        bool shouldIgnore = false;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            Volatile.Write(ref disposedFlag, 1);
            shouldIgnore = notifyRegistered;
            notifyRegistered = false;
            generation++;
            lastAction = "stopped";
        }
        if (shouldIgnore)
        {
            try { vconf_ignore_key_changed(ForegroundKey, foregroundCallback); } catch { }
        }
        timer.Dispose();
    }
}
