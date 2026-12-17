// Adapted from Quiet Tizen cf518d7a9278dca7990e27756218258e44044a29.
// Original MIT license and third-party asset/font notices (Outfit OFL, Material Symbols Apache 2.0,
// Meteocons MIT) are retained with this build.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Path = System.IO.Path;

public sealed class QuietHome : NUIApplication
{
    static string Root => Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Resource, "quiet-home") + Path.DirectorySeparatorChar;
    static string StateFile => Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "quiet-home-state.txt");
    static string LocalData => Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "quiet-local.json");

    NativeData data;
    NativeAmbient ambient;
    NativeHomeWatcher watcher;
    SynchronizationContext uiContext;
    bool resumed, windowFocused;
    string pendingControlPage, pendingControlActivity;
    string ambientStatus = "";
    Tizen.NUI.Timer startupSetupTimer;
    bool startupSetupStarted;
    int startupSetupAttempts;
    Tizen.NUI.Timer qaTimer;
    BetterTizen.Diagnostics.OwnWindowCapture qaCapture;
    bool qaCaptureFinished;
    int qaPage;
    long qaWaitStarted;
    Tizen.NUI.Timer holdTimer;
    bool holdPending, holdHandled, suppressEnterRelease;
    bool optionsOpen, movingFavorite;
    int optionIndex;
    string optionAction = "", optionName = "";
    readonly List<View> optionViews = new List<View>();
    readonly List<string> optionCommands = new List<string>();

    // ---- Model ---------------------------------------------------------------
    sealed class RuntimeCard
    {
        public string Name, Action, Description;
        public LibraryApp App;
        public bool Source, Connected, AllApps;
        public int Port;
    }

    sealed class Slot
    {
        public View Card, FocusRing, Underglow, Bar, Thumb, StatusDot, FocusedLayer, RestLayer, FocusedLogo;
        public TextLabel Label, Value;
        public string Name, Action, Description;
        public RuntimeCard Entry;
        public MaterialPalette Palette;
        public bool Source, Connected, Circle, BigInput;
        public int Row, Col, X, Y, W, H, RestH, FocusedH, StackStartY, StackGap, Page, LabelY;
    }

    sealed class PageView
    {
        public int Key, Page, Version, Source;
        public View Root, AuraHost, AuraA, AuraB, RailContainer;
        public int AuraSlotIndex;
        public Scene3DPrism Prism3D;
        public LottieAnimationView WeatherLottie;
        public string WeatherLottieKey = "";
        public View WeatherPill;
        public Animation AuraBreathAnim, PulseAnim;
        public readonly List<View> StatusPulses = new List<View>();
        public readonly List<View> Views = new List<View>();
        public readonly List<Slot> Slots = new List<Slot>();
        public TextLabel[] Tabs;
        public TextLabel Clock, DateLine, WeatherTemp, Notice, Detail, FooterRight;
        public int RailScrollX;
        public bool TabsFocused;
    }

    sealed class CachedArtwork
    {
        public ImageView Image;
        public View Parent;
        public PageView Owner;
    }

    List<Slot> slots = new List<Slot>();
    readonly Dictionary<int, PageView> pages = new Dictionary<int, PageView>();
    PageView shown, building, ambientHost;
    Slot focused;
    int dataVersion;
    Tizen.NUI.Timer clockTimer, dataTimer, refreshTimer, stateTimer, ambientGateTimer;
    int ambientGateAttempts;
    string pendingState;
    bool refreshing;
    readonly Dictionary<string, CachedArtwork> artworkCache = new Dictionary<string, CachedArtwork>();
    readonly Dictionary<string, float> assetAspects = new Dictionary<string, float>();
    View artworkPreloadRoot;
    int artworkViewsCreated, pageArtworkCold;
    List<LibraryApp> library = new List<LibraryApp>();
    int libraryPage;
    string libraryError = "";
    TextLabel clock, dateLine, notice, detail, footerRight;
    TextLabel[] tabs;
    Animation focusAnimation, railAnimation, auraFadeAnimation, entranceAnimation, dialogAnimation;
    bool fontLoaded, outfitLoaded;
    int page, previousPage = -1, selected = -1, area = 1, lastSource, lastInputIndex = -1, lastRailIndex = -1;
    string editing = "";
    long buildMilliseconds;
    int currentVolume = -1, currentMute = -1;
    readonly Dictionary<string, string> settingValues = new Dictionary<string, string>();
    readonly Dictionary<string, string> settingNames = new Dictionary<string, string>();
    readonly Dictionary<string, bool> settingEnabled = new Dictionary<string, bool>();
    double brightnessMin, brightnessMax = 50, brightnessStep = 1;
    string lastKey = "";
    long lastKeyAt;
    static readonly int ProcessId = Environment.ProcessId;

    // ---- Design tokens (Quiet Home 3.3 — Material 3 Expressive Editorial) ----
    static readonly Color Bg = new Color(0.020f, 0.027f, 0.047f, 1f);
    static readonly Color BgTop = new Color(0.047f, 0.067f, 0.122f, 1f);
    static readonly Color SmokedGlass = new Color(0.047f, 0.067f, 0.118f, 0.48f);
    static readonly Color SmokedTab = new Color(1f, 1f, 1f, 0.07f);
    static readonly Color LiquidWhite = new Color(0.965f, 0.973f, 1.0f, 0.91f);
    static readonly Color GlassTile = new Color(0.047f, 0.067f, 0.118f, 0.52f);
    static readonly Color GlassTileFocus = new Color(0.082f, 0.114f, 0.196f, 0.72f);
    static readonly Color GlassTileEdit = new Color(0.110f, 0.165f, 0.298f, 0.82f);
    static readonly Color InkDark = new Color(0.031f, 0.051f, 0.106f, 1f);         // #080D1B
    static readonly Color InkMuted = new Color(0.031f, 0.051f, 0.106f, 0.56f);
    static readonly Color ActionCobalt = new Color(0.114f, 0.306f, 0.847f, 1f);    // #1D4ED8
    static readonly Color ActiveGreenLight = new Color(0.086f, 0.639f, 0.290f, 1f); // #16A34A on white
    static readonly Color ConnectedGreen = new Color(0.290f, 0.871f, 0.502f, 1f);   // #4ADE80 on dark
    static readonly Color EditAccent = new Color(0.376f, 0.647f, 0.980f, 1f);       // #60A5FA
    static readonly Color White = new Color(1f, 1f, 1f, 1f);
    static readonly Color Clear = new Color(0f, 0f, 0f, 0f);
    static readonly Color Alert = new Color(0.988f, 0.647f, 0.647f, 1f);
    static Color Fade(float alpha) => new Color(1f, 1f, 1f, alpha);

    // Home Material 3 Expressive Editorial geometry (1920x1080, 84px margin)
    const int Margin = 84;
    const int InputHeaderY = 168, InputBarW = 920;
    const int RailHeaderY = 724, RailY = 764, RailCardW = 244, RailCardH = 140, RailGap = 22, RailRadius = 28;
    const int CircleSize = 140;
    const int GridCardW = 320, GridCardH = 180, GridPitchX = 352, GridTop = 224, GridPitchY = 250, GridRadius = 26;
    const int TileW = 408, TileH = 296, TilePitchX = 440, TilePitchY = 328, TileTop = 230, TileRadius = 34, BarWidth = 352;
    static readonly int[] NavTabWidths = { 108, 114, 160 };

    const int FocusSpringMs = 360, RailScrollMs = 260, AuraFadeMs = 420, EntranceMs = 240, RepeatGuardMs = 50, StateCoalesceMs = 300;
    static readonly string[] ShortDays = { "Søn", "Man", "Tir", "Ons", "Tor", "Fre", "Lør" };
    static readonly string[] ShortMonths = { "jan", "feb", "mar", "apr", "mai", "jun", "jul", "aug", "sep", "okt", "nov", "des" };

    [DllImport("libsource-api.so")] static extern int connect_source(int sourceType);
    [DllImport("libvconf.so.0")] static extern int vconf_get_int(string key, out int value);
    [DllImport("libcapi-appfw-app-control.so.0")] static extern int app_control_create(out IntPtr app);
    [DllImport("libcapi-appfw-app-control.so.0")] static extern int app_control_set_app_id(IntPtr app, string id);
    [DllImport("libcapi-appfw-app-control.so.0")] static extern int app_control_set_operation(IntPtr app, string operation);
    [DllImport("libcapi-appfw-app-control.so.0")] static extern int app_control_add_extra_data(IntPtr app, string key, string value);
    [DllImport("libcapi-appfw-app-control.so.0")] static extern int app_control_send_launch_request(IntPtr app, IntPtr cb, IntPtr data);
    [DllImport("libcapi-appfw-app-control.so.0")] static extern int app_control_destroy(IntPtr app);
    [DllImport("libcapi-media-sound-manager-tv.so.0")] static extern int sound_manager_get_master_volume(out int value);
    [DllImport("libcapi-media-sound-manager-tv.so.0")] static extern int sound_manager_set_master_volume(int value);
    [DllImport("libcapi-media-sound-manager-tv.so.0")] static extern int sound_manager_get_master_mute(out int value);
    [DllImport("libcapi-media-sound-manager-tv.so.0")] static extern int sound_manager_set_master_mute(int value);
    [DllImport("libsettings-api.so")] static extern bool CSharpGetItemValue(string id, out string name, out string value);
    [DllImport("libsettings-api.so")] static extern bool CSharpSetItemValue(string id, string value);
    [DllImport("libsettings-api.so")] static extern bool CSharpGetItemEnable(string id, out bool enabled);
    [DllImport("libsettings-api.so")] static extern bool CSharpGetItemMinMaxStepValue(string id, out double min, out double max, out double step);

    // ---- Lifecycle -----------------------------------------------------------
    protected override void OnCreate()
    {
        base.OnCreate();
        uiContext = SynchronizationContext.Current;
        NativeDiagnostics.Initialize(Tizen.Applications.Application.Current.DirectoryInfo.Resource, Tizen.Applications.Application.Current.ApplicationInfo.ApplicationId);
        watcher = new NativeHomeWatcher(
            Tizen.Applications.Application.Current.ApplicationInfo.ApplicationId,
            Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "quiet-watcher-state.json"),
            OnWatcherSelfForegroundChanged);
        NativeDiagnostics.WatcherSnapshot = () => watcher.Snapshot();
        try
        {
            fontLoaded = FontClient.Instance.AddCustomFontDirectory(Root + "fonts");
            outfitLoaded = fontLoaded && File.Exists(Root + "fonts/Outfit-Bold.ttf");
        }
        catch { fontLoaded = false; outfitLoaded = false; }
        try
        {
            data = new NativeData(Root, LocalData);
            data.Refresh();
            data.RefreshWeather();
            library = data.Apps;
        }
        catch (Exception ex) { libraryError = ex.Message; throw; }
        RefreshSettings();
        // Full-screen 16:9 Snoopy living backdrop, strictly OS-foreground-gated via CanPlayAmbient.
        ambient = new NativeAmbient(Root + "ambient/", activity => { ambientStatus = activity; WriteState(activity, true); }, 1920, 1080, 0, CanPlayAmbient);
        Window.Default.BackgroundColor = Bg;
        Window.Default.Title = "Quiet Home";
        Window.Default.KeyEvent += OnKey;
        Window.Default.FocusChanged += OnWindowFocusChanged;
        PreloadArtwork();
        RefreshSource();
        selected = -1;
        BuildPage();
        clockTimer = new Tizen.NUI.Timer(5000);
        clockTimer.Tick += (s, e) => { UpdateHeader(); return true; };
        dataTimer = new Tizen.NUI.Timer(60000);
        dataTimer.Tick += (s, e) => { if (resumed) _ = RefreshDataAsync(); return true; };
        holdTimer = new Tizen.NUI.Timer(650);
        holdTimer.Tick += (s, e) => { if (holdPending) { holdHandled = true; OpenOptions(); } return false; };
        WriteState("created");
        NativeDiagnostics.Schedule(StateFile);
        StartPrivateQa();
        StartStartupSetup();
    }

    bool IsWindowVisibleSafe()
    {
        try { return Window.Default != null && Window.Default.IsVisible(); }
        catch { return false; }
    }

    // Snoopy video is allowed ONLY when Quiet Home is actively resumed, focused, visible,
    // on Home (page == 0) with UI mounted, and confirmed as OS current_fullscreen_appid.
    bool CanPlayAmbient() =>
        resumed &&
        windowFocused &&
        page == 0 &&
        shown != null &&
        shown.Page == 0 &&
        shown.Root.Visibility &&
        shown.Root.Opacity >= .99f &&
        IsWindowVisibleSafe() &&
        watcher != null &&
        watcher.IsSelfForegroundNow();

    void StopAmbientGateTimer()
    {
        ambientGateTimer?.Stop();
        ambientGateAttempts = 0;
    }

    void SyncVisualAnimations(bool allowRetry = false)
    {
        bool homeVisible = resumed && windowFocused && shown != null;
        foreach (var entry in pages.Values)
        {
            bool pageLive = homeVisible && entry == shown;
            entry.Prism3D?.SetActive(pageLive);
            SetLoopAnimationActive(entry.AuraBreathAnim, pageLive && entry.Page == 0);
            SetLoopAnimationActive(entry.PulseAnim, pageLive && entry.Page == 0);
            try
            {
                if (entry.WeatherLottie != null)
                {
                    if (pageLive)
                        entry.WeatherLottie.Play();
                    else
                        entry.WeatherLottie.Pause();
                }
            }
            catch { }
        }
        if (CanPlayAmbient())
        {
            StopAmbientGateTimer();
            ambient?.SetActive(true);
            return;
        }
        ambient?.SetActive(false);
        if (!allowRetry || !resumed || !windowFocused || page != 0)
        {
            StopAmbientGateTimer();
            return;
        }
        ambientGateAttempts = 0;
        if (ambientGateTimer == null)
        {
            ambientGateTimer = new Tizen.NUI.Timer(150);
            ambientGateTimer.Tick += (s, e) =>
            {
                if (CanPlayAmbient())
                {
                    ambientGateAttempts = 0;
                    ambient?.SetActive(true);
                    return false;
                }
                ambient?.SetActive(false);
                if (!resumed || !windowFocused || page != 0 || ++ambientGateAttempts >= 20)
                {
                    ambientGateAttempts = 0;
                    return false;
                }
                return true;
            };
        }
        if (!ambientGateTimer.IsRunning())
            ambientGateTimer.Start();
    }

    void OnWatcherSelfForegroundChanged(bool isSelf)
    {
        var context = uiContext;
        if (context == null)
            return;
        try { context.Post(_ => HandleSelfForegroundChanged(isSelf), null); }
        catch { }
    }

    void HandleSelfForegroundChanged(bool isSelf)
    {
        if (!isSelf)
        {
            StopAmbientGateTimer();
            ambient?.SetActive(false);
            return;
        }
        if (resumed && windowFocused && page == 0)
            SyncVisualAnimations(false);
    }

    void OnWindowFocusChanged(object sender, Window.FocusChangedEventArgs e)
    {
        windowFocused = e != null && e.FocusGained;
        if (!windowFocused)
        {
            StopAmbientGateTimer();
            ambient?.SetActive(false);
            foreach (var entry in pages.Values)
            {
                entry.Prism3D?.SetActive(false);
                SetLoopAnimationActive(entry.AuraBreathAnim, false);
                SetLoopAnimationActive(entry.PulseAnim, false);
                try { entry.WeatherLottie?.Pause(); } catch { }
            }
        }
        else if (resumed)
        {
            SyncVisualAnimations(true);
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        resumed = true;
        windowFocused = true;
        watcher?.Lifecycle(true);
        clockTimer?.Start();
        dataTimer?.Start();
        RefreshSource();
        RefreshSettings();
        string queuedPage = pendingControlPage, queuedActivity = pendingControlActivity;
        pendingControlPage = null;
        pendingControlActivity = null;
        if (queuedPage == "settings")
            OpenSettings(queuedActivity ?? "settings_request");
        else if (queuedPage == "apps")
            OpenApps(queuedActivity ?? "apps_request");
        else if (queuedPage == "home")
            Home(queuedActivity ?? "home_request");
        else if (shown != null)
        {
            if (IsStale(shown))
                BuildPage(SelectedAction(), SelectedRow());
            else
            {
                shown.Root.Opacity = 1f;
                shown.Root.Show();
                if (page == 2)
                    UpdateFocus(false);
            }
        }
        UpdateHeader();
        SyncVisualAnimations(true);
        WriteState("resumed");
        ScheduleRefresh(1200);
        _ = RefreshDataAsync();
    }

    protected override void OnAppControlReceived(AppControlReceivedEventArgs e)
    {
        base.OnAppControlReceived(e);
        string requested;
        if (e.ReceivedAppControl.ExtraData.TryGet("quiet_page", out requested) && requested == "settings")
        {
            if (resumed)
                OpenSettings("settings_request");
            else { pendingControlPage = "settings"; pendingControlActivity = "settings_request"; }
        }
        else if (requested == "apps")
        {
            if (resumed)
                OpenApps("apps_request");
            else { pendingControlPage = "apps"; pendingControlActivity = "apps_request"; }
        }
        else
        {
            string origin;
            string activity = e.ReceivedAppControl.ExtraData.TryGet("quiet_origin", out origin) && origin == "home_watcher" ? "watcher_home_request" : "home_request";
            if (resumed)
                Home(activity);
            else { pendingControlPage = "home"; pendingControlActivity = activity; }
            FlushState();
            _ = NativeDiagnostics.SendAsync("app_control", File.Exists(StateFile) ? File.ReadAllText(StateFile) : "");
        }
    }

    protected override void OnPause()
    {
        base.OnPause();
        resumed = false;
        windowFocused = false;
        watcher?.Lifecycle(false);
        editing = "";
        CancelHold();
        CloseOptions();
        StopAmbientGateTimer();
        clockTimer?.Stop();
        dataTimer?.Stop();
        refreshTimer?.Stop();
        ambient?.SetActive(false);
        foreach (var entry in pages.Values)
        {
            entry.Prism3D?.SetActive(false);
            SetLoopAnimationActive(entry.AuraBreathAnim, false);
            SetLoopAnimationActive(entry.PulseAnim, false);
            try { entry.WeatherLottie?.Pause(); } catch { }
        }
        StopTransientAnimations();
        WriteState("paused");
    }

    protected override void OnTerminate()
    {
        StopTransientAnimations();
        watcher?.Dispose();
        ambient?.Dispose();
        foreach (var entry in pages.Values)
        {
            entry.Prism3D?.Dispose();
            DisposeAnim(ref entry.AuraBreathAnim);
            DisposeAnim(ref entry.PulseAnim);
        }
        startupSetupTimer?.Stop();
        startupSetupTimer?.Dispose();
        qaTimer?.Stop();
        qaCapture?.Dispose();
        qaTimer?.Dispose();
        clockTimer?.Stop();
        clockTimer?.Dispose();
        dataTimer?.Stop();
        dataTimer?.Dispose();
        refreshTimer?.Stop();
        refreshTimer?.Dispose();
        ambientGateTimer?.Stop();
        ambientGateTimer?.Dispose();
        holdTimer?.Stop();
        holdTimer?.Dispose();
        FlushState();
        stateTimer?.Dispose();
        base.OnTerminate();
    }

    void Home(string activity)
    {
        if (resumed)
            clockTimer?.Start();
        CancelHold();
        movingFavorite = false;
        RefreshSource();
        RefreshSettings();
        if (shown != null)
        {
            page = 0;
            area = 1;
            editing = "";
            selected = -1;
            BuildPage();
            WriteState(activity);
        }
    }

    void OpenApps(string activity)
    {
        if (resumed)
            clockTimer?.Start();
        CancelHold();
        movingFavorite = false;
        editing = "";
        page = 1;
        area = 1;
        selected = 0;
        libraryPage = 0;
        BuildPage();
        WriteState(activity);
    }

    void OpenSettings(string activity, int initialSlot = 0, string startEditing = "")
    {
        if (resumed)
            clockTimer?.Start();
        CancelHold();
        movingFavorite = false;
        RefreshSettings();
        page = 2;
        area = 1;
        selected = initialSlot;
        editing = startEditing;
        if (editing == "brightness" && !CanEdit("brightness"))
            editing = "";
        BuildPage();
        WriteState(activity);
    }

    void RefreshSource()
    {
        try
        {
            int n = data.CurrentSourceId;
            if (data.Sources.Any(source => source.Id == n))
                lastSource = n;
        }
        catch { }
    }

    int DefaultSelection()
    {
        if (page != 0)
            return 0;
        int activeInput = slots.FindIndex(slot => slot.Row == -1 && slot.Action == "hdmi:" + lastSource);
        if (activeInput >= 0)
            return activeInput;
        int firstInput = slots.FindIndex(slot => slot.Row == -1);
        if (firstInput >= 0)
            return firstInput;
        int firstRail = slots.FindIndex(slot => slot.Row == 0);
        return firstRail >= 0 ? firstRail : 0;
    }

    static string ShortDateText(DateTime now) =>
        ShortDays[(int)now.DayOfWeek] + " " + now.Day + ". " + ShortMonths[now.Month - 1];

    void UpdateHeader()
    {
        var now = DateTime.Now;
        SetText(clock, now.ToString("HH:mm", CultureInfo.InvariantCulture));
        bool hasWeather = !string.IsNullOrWhiteSpace(data?.WeatherText);
        SetText(dateLine, hasWeather && !string.IsNullOrWhiteSpace(data?.WeatherCity)
            ? data.WeatherCity + " · " + ShortDateText(now)
            : ShortDateText(now));
        if (shown != null)
            UpdateWeatherPill(shown);
        if (page == 0)
            SetText(footerRight, "OK åpner · Hold OK for favoritter · Tilbake: " + SourceName("hdmi:" + lastSource));
    }

    void UpdateWeatherPill(PageView view)
    {
        if (view?.WeatherPill == null)
            return;
        bool hasWeather = !string.IsNullOrWhiteSpace(data?.WeatherText);
        view.WeatherPill.Opacity = hasWeather ? 1f : 0f;
        if (!hasWeather)
            return;
        string cleanWeather = data.WeatherText.Replace("° · ", "° ");
        SetText(view.WeatherTemp, cleanWeather);
        string key = string.IsNullOrWhiteSpace(data.WeatherIconKey) ? "cloudy" : data.WeatherIconKey;
        if (view.WeatherLottie != null && view.WeatherLottieKey != key)
        {
            string lottiePath = Root + "lottie/weather-" + key + ".json";
            if (!File.Exists(lottiePath))
                lottiePath = Root + "lottie/weather-cloudy.json";
            if (File.Exists(lottiePath))
            {
                try
                {
                    view.WeatherLottie.URL = lottiePath;
                    view.WeatherLottie.LoopCount = -1;
                    view.WeatherLottieKey = key;
                    if (resumed && windowFocused && view == shown)
                        view.WeatherLottie.Play();
                }
                catch { }
            }
        }
    }

    static void SetText(TextLabel label, string text)
    {
        if (label != null && label.Text != text)
            label.Text = text;
    }

    // ---- Data refresh and page cache -----------------------------------------
    async System.Threading.Tasks.Task RefreshDataAsync()
    {
        if (refreshing || data == null)
            return;
        refreshing = true;
        try
        {
            bool changed = await data.RefreshAsync();
            data.RefreshWeather();
            library = data.Apps;
            RefreshSource();
            UpdateHeader();
            if (changed)
                dataVersion++;
            if (resumed && (changed || shown != null && IsStale(shown)))
                ScheduleRefresh(1);
        }
        catch (Exception ex) { libraryError = ex.Message; }
        finally { refreshing = false; }
    }

    string SelectedAction() => selected >= 0 && selected < slots.Count ? slots[selected].Action : "";
    int SelectedRow() => selected >= 0 && selected < slots.Count ? slots[selected].Row : int.MinValue;
    int PageKey() => page == 1 ? 10 + libraryPage : page;
    bool IsStale(PageView view) => view.Version != dataVersion || view.Page == 0 && view.Source != lastSource;

    void ScheduleRefresh(int milliseconds)
    {
        uint interval = (uint)Math.Max(1, milliseconds);
        if (refreshTimer == null)
        {
            refreshTimer = new Tizen.NUI.Timer(interval);
            refreshTimer.Tick += (s, e) => { EnsurePagesFresh(); return false; };
        }
        else
        {
            refreshTimer.Stop();
            refreshTimer.Interval = interval;
        }
        refreshTimer.Start();
    }

    void EnsurePagesFresh()
    {
        if (!resumed || data == null || shown == null)
            return;
        if (optionsOpen || movingFavorite || editing != "" || holdPending)
        {
            ScheduleRefresh(500);
            return;
        }
        if (Environment.TickCount64 - lastKeyAt < 400)
        {
            ScheduleRefresh(400);
            return;
        }
        if (IsStale(shown))
        {
            BuildPage(SelectedAction(), SelectedRow());
            ScheduleRefresh(150);
            return;
        }
        var wanted = new HashSet<int> { 0, 2, page == 1 ? 10 + libraryPage : 10 };
        foreach (var entry in pages.Where(entry => entry.Value != shown && IsStale(entry.Value) && !wanted.Contains(entry.Key)).ToList())
        {
            DisposePage(entry.Value);
            pages.Remove(entry.Key);
        }
        foreach (int key in wanted)
        {
            if (key == shown.Key || pages.TryGetValue(key, out var existing) && !IsStale(existing))
                continue;
            if (key >= 10 && (library.Count == 0 || key - 10 >= AppLibrary.PageCount(library.Count)))
                continue;
            Prebuild(key);
            ScheduleRefresh(150);
            return;
        }
    }

    void Prebuild(int key)
    {
        int savedPage = page, savedLibrary = libraryPage;
        page = key >= 10 ? 1 : key;
        if (key >= 10)
            libraryPage = key - 10;
        try
        {
            var view = CreatePage(key);
            if (pages.TryGetValue(key, out var old))
                DisposePage(old);
            pages[key] = view;
        }
        finally
        {
            page = savedPage;
            libraryPage = savedLibrary;
        }
    }

    void BuildPage(string restoreAction = null, int restoreRow = int.MinValue)
    {
        CloseOptions();
        var stopwatch = Stopwatch.StartNew();
        StopTransientAnimations();
        int fromPage = shown != null ? shown.Page : previousPage;
        int key = PageKey();
        if (!pages.TryGetValue(key, out var view) || IsStale(view))
        {
            var fresh = CreatePage(key);
            ShowPage(fresh);
            if (view != null)
                DisposePage(view);
            pages[key] = fresh;
        }
        else
            ShowPage(view);
        notice.Text = "";
        if (restoreAction != null)
        {
            int found = slots.FindIndex(slot => slot.Action == restoreAction && (restoreRow == int.MinValue || slot.Row == restoreRow));
            if (found < 0)
                found = slots.FindIndex(slot => slot.Action == restoreAction);
            if (found >= 0)
                selected = found;
        }
        if (selected < 0)
            selected = DefaultSelection();
        selected = slots.Count == 0 ? -1 : Math.Max(0, Math.Min(selected, slots.Count - 1));
        if (page == 0 && selected >= 0)
        {
            if (slots[selected].Row == -1)
                lastInputIndex = selected;
            else if (slots[selected].Row == 0)
                lastRailIndex = selected;
        }
        UpdateFocus(false);
        UpdateHeader();
        if (resumed && fromPage >= 0 && fromPage != page)
            PlayEntranceCascade(shown);
        previousPage = page;
        buildMilliseconds = stopwatch.ElapsedMilliseconds;
        SyncVisualAnimations(true);
        WriteState("page_ready", true);
    }

    void ShowPage(PageView view)
    {
        if (shown != null && shown != view)
        {
            if (focused != null && shown.Slots.Contains(focused))
                ApplySlotStyle(focused, false, null);
            SetTabsFocused(shown, false);
            shown.Root.Hide();
        }
        if (focused != null && !view.Slots.Contains(focused))
            focused = null;
        view.Root.Opacity = 1f;
        view.Root.Show();
        view.Root.RaiseToTop();
        shown = view;
        slots = view.Slots;
        tabs = view.Tabs;
        clock = view.Clock;
        dateLine = view.DateLine;
        detail = view.Detail;
        notice = view.Notice;
        footerRight = view.FooterRight;
    }

    void DisposePage(PageView view)
    {
        if (view == shown)
            shown = null;
        if (ambientHost == view)
        {
            ambient?.Detach();
            ambientHost = null;
        }
        if (focused != null && view.Slots.Contains(focused))
            focused = null;
        if (view.Prism3D?.View != null)
            view.Root.Remove(view.Prism3D.View);
        view.Prism3D?.Dispose();
        DisposeAnim(ref view.AuraBreathAnim);
        DisposeAnim(ref view.PulseAnim);
        foreach (var cached in artworkCache.Values)
            if (cached.Owner == view)
            {
                cached.Parent.Remove(cached.Image);
                artworkPreloadRoot.Add(cached.Image);
                cached.Parent = artworkPreloadRoot;
                cached.Owner = null;
            }
        foreach (var v in view.Views)
        {
            view.Root.Remove(v);
            v.Dispose();
        }
        view.Views.Clear();
        view.Slots.Clear();
        Window.Default.Remove(view.Root);
        view.Root.Dispose();
    }

    // ---- Typography & UI Building Blocks (Google Outfit + Material Symbols) --
    View Add(View v)
    {
        building.Views.Add(v);
        building.Root.Add(v);
        return v;
    }

    View Panel(int x, int y, int w, int h, Color color, int radius = 24) =>
        Add(new View { Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), BackgroundColor = color, CornerRadius = new Vector4(radius, radius, radius, radius) });

    TextLabel Text(string text, int x, int y, int w, int h, float size, Color color, string weight = "Medium") =>
        (TextLabel)Add(Label(text, x, y, w, h, size, color, weight));

    TextLabel Label(string text, int x, int y, int w, int h, float size, Color color, string weight = "Medium")
    {
        var label = new TextLabel
        {
            Text = text,
            Position2D = new Position2D(x, y),
            Size2D = new Size2D(w, h),
            PixelSize = size,
            TextColor = color,
            VerticalAlignment = VerticalAlignment.Center
        };
        ApplyTypography(label, weight);
        return label;
    }

    void ApplyTypography(TextLabel label, string weight)
    {
        if (outfitLoaded)
        {
            label.FontFamily = "Outfit";
            var style = new PropertyMap();
            string w = weight == "Display" || weight == "Bold" ? "bold" : weight == "Semibold" ? "semiBold" : "medium";
            style.Add("weight", new PropertyValue(w));
            label.FontStyle = style;
        }
        else
        {
            label.FontFamily = "Quiet Inter " + (weight == "Bold" ? "Display" : weight);
        }
    }

    ImageView MaterialIcon(string name, int x, int y, int size, Color tint)
    {
        string path = Root + "icons/m3-" + name + ".svg";
        if (!File.Exists(path))
            path = Root + "symbol-settings.png";
        return new ImageView
        {
            ResourceUrl = path,
            Position2D = new Position2D(x, y),
            Size2D = new Size2D(size, size),
            DesiredWidth = size * 2,
            DesiredHeight = size * 2,
            Color = tint,
            FittingMode = FittingModeType.ShrinkToFit,
            SamplingMode = SamplingModeType.BoxThenLanczos
        };
    }

    View CardView(int x, int y, int w, int h, int radius, Color color, View parent = null, bool glass = false, float blurRadius = 42f)
    {
        var card = new View
        {
            Position = new Position(x + w / 2f, y + h / 2f, 0),
            Size2D = new Size2D(w, h),
            PivotPoint = new Position(.5f, .5f, .5f),
            PositionUsesPivotPoint = true,
            BackgroundColor = color,
            CornerRadius = new Vector4(radius, radius, radius, radius),
            BorderlineWidth = 1f,
            BorderlineColor = Fade(.12f),
            BorderlineOffset = -1,
            BoxShadow = new Shadow(34, new Color(0, 0, 0, .44f), new Vector2(0, 14), new Vector2(0, 0))
        };
        if (glass)
            MaterialExpressive.TryApplyGlassBlur(card, blurRadius);
        if (parent == null)
            Add(card);
        else
            parent.Add(card);
        return card;
    }

    View AddRing(View card, int w, int h, float radius, int offset = 8, float width = 3f)
    {
        float r = radius + offset;
        var ring = new View
        {
            Position2D = new Position2D(-offset, -offset),
            Size2D = new Size2D(w + offset * 2, h + offset * 2),
            BackgroundColor = Clear,
            CornerRadius = new Vector4(r, r, r, r),
            BorderlineWidth = width,
            BorderlineColor = White,
            BorderlineOffset = -1,
            Opacity = 0
        };
        card.Add(ring);
        return ring;
    }

    static PropertyMap LinearGradientMap(bool horizontal, float[] offsets, Color[] colors)
    {
        var map = new PropertyMap();
        map.Add(Visual.Property.Type, new PropertyValue((int)Visual.Type.Gradient));
        map.Add(GradientVisualProperty.StartPosition, new PropertyValue(horizontal ? new Vector2(-.5f, 0) : new Vector2(0, -.5f)));
        map.Add(GradientVisualProperty.EndPosition, new PropertyValue(horizontal ? new Vector2(.5f, 0) : new Vector2(0, .5f)));
        var stops = new PropertyArray();
        foreach (var offset in offsets)
            stops.Add(new PropertyValue(offset));
        map.Add(GradientVisualProperty.StopOffset, new PropertyValue(stops));
        var tints = new PropertyArray();
        foreach (var color in colors)
            tints.Add(new PropertyValue(new Vector4(color.R, color.G, color.B, color.A)));
        map.Add(GradientVisualProperty.StopColor, new PropertyValue(tints));
        return map;
    }

    View Scrim(int x, int y, int w, int h, bool horizontal, float[] offsets, float[] alphas)
    {
        var colors = alphas.Select(alpha => new Color(Bg.R, Bg.G, Bg.B, alpha)).ToArray();
        return Add(new View { Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), Background = LinearGradientMap(horizontal, offsets, colors) });
    }

    PageView CreatePage(int key)
    {
        pageArtworkCold = 0;
        var root = new View { Size2D = new Size2D(1920, 1080), Opacity = 1f };
        root.Hide();
        building = new PageView { Key = key, Page = page, Version = dataVersion, Source = lastSource, Root = root };
        Window.Default.Add(root);
        if (page == 0)
            BuildHome();
        else
        {
            Add(new View { Size2D = new Size2D(1920, 1080), Background = LinearGradientMap(false, new[] { 0f, 1f }, new[] { BgTop, Bg }) });
            Add(new View
            {
                Size2D = new Size2D(1920, 1080),
                Background = LinearGradientMap(true, new[] { 0f, .52f, 1f }, new[] { new Color(0.259f, 0.522f, 0.957f, 0.20f), new Color(0.659f, 0.780f, 0.980f, 0.05f), Clear })
            });
            if (page == 1)
                BuildLibrary();
            else
                BuildSettings();
        }
        BuildTopExpressiveChrome();
        foreach (var slot in building.Slots)
            ApplySlotStyle(slot, false, null);
        var result = building;
        building = null;
        return result;
    }

    // ---- Shared Google 2026 Editorial Header (Separated Pills + Large Weather & Clock) --
    void BuildTopExpressiveChrome()
    {
        var view = building;
        // Left: Separated floating Material 3 Expressive pills (no bulky outer capsule)
        string[] nav = { "Hjem", "Apper", "Innstillinger" };
        var pageTabs = new TextLabel[3];
        int cursor = Margin;
        for (int i = 0; i < 3; i++)
        {
            bool active = i == page;
            var tab = Text(nav[i], cursor, 48, NavTabWidths[i], 52, 20, active ? InkDark : Fade(.80f), active ? "Semibold" : "Medium");
            tab.HorizontalAlignment = HorizontalAlignment.Center;
            tab.CornerRadius = new Vector4(26, 26, 26, 26);
            tab.BackgroundColor = active ? White : SmokedTab;
            if (!active)
            {
                tab.BorderlineWidth = 1f;
                tab.BorderlineColor = Fade(.12f);
                tab.BorderlineOffset = -1;
                MaterialExpressive.TryApplyGlassBlur(tab, 32f);
            }
            pageTabs[i] = tab;
            cursor += NavTabWidths[i] + 10;
        }
        view.Tabs = pageTabs;

        // Right: Oversized Editorial Weather + Animated Meteocons Lottie + Giant 76px Clock
        var now = DateTime.Now;
        int clkW = 240, clkX = 1920 - Margin - clkW;
        view.Clock = Text(now.ToString("HH:mm", CultureInfo.InvariantCulture), clkX, 26, clkW, 92, 76, White, "Display");
        view.Clock.HorizontalAlignment = HorizontalAlignment.End;

        // Hairline vertical divider between Weather+Date and Giant Clock
        int divX = clkX - 24;
        Add(new View { Position2D = new Position2D(divX, 44), Size2D = new Size2D(1, 60), BackgroundColor = Fade(.18f) });

        // Weather block (big 64px animated Lottie + 32px weather text; hides cleanly when no weather)
        int weatherBlockW = 360, weatherBlockX = divX - 28 - weatherBlockW;
        var weatherHost = Add(new View { Position2D = new Position2D(weatherBlockX, 32), Size2D = new Size2D(weatherBlockW, 76) });
        view.WeatherPill = weatherHost;

        try
        {
            var lottie = new LottieAnimationView
            {
                Position2D = new Position2D(0, 6),
                Size2D = new Size2D(66, 66),
                LoopCount = -1
            };
            weatherHost.Add(lottie);
            view.WeatherLottie = lottie;
        }
        catch { }

        view.WeatherTemp = Label("", 78, 2, weatherBlockW - 78, 42, 32, White, "Semibold");
        weatherHost.Add(view.WeatherTemp);

        // City + Date line directly beneath big weather text (always visible)
        view.DateLine = Text(ShortDateText(now), weatherBlockX + 78, 78, weatherBlockW - 78, 30, 21, Fade(.68f), "Medium");

        // Footer notice / hints
        view.Notice = Text("", Margin, 982, 1752, 28, 19, Alert, "Semibold");
        view.Detail = Text("", Margin, 1020, 1080, 32, 17, Fade(.46f), "Medium");
        string hint = page == 0
            ? "OK åpner · Hold OK for favoritter · Tilbake: " + SourceName("hdmi:" + lastSource)
            : page == 2
                ? "OK justerer · Tilbake til Hjem"
                : AppLibrary.PageCount(library.Count) <= 1
                    ? "OK åpner · Hold OK for favoritter · Tilbake til Hjem"
                    : libraryPage + 1 < AppLibrary.PageCount(library.Count)
                        ? "Ned for flere apper · Tilbake til Hjem"
                        : "Opp for forrige side · Tilbake til Hjem";
        view.FooterRight = Text(hint, 1920 - Margin - 660, 1020, 660, 32, 17, Fade(.46f), "Medium");
        view.FooterRight.HorizontalAlignment = HorizontalAlignment.End;
    }

    // ---- Home (3.3 — Google Material 3 Expressive Editorial + Morphing Slabs) --
    // Upper morphing slabs hold ONLY HDMI inputs: focused slab expands into liquid-white
    // frosted glass while inactive slabs stay sleek dark smoked glass.
    // Bottom floating row holds ONLY user-pinned favorite apps + All Apps (no dock box).
    void BuildHome()
    {
        var view = building;
        // 1. Deep OLED midnight canvas + full-screen Snoopy living backdrop (OS-foreground-locked).
        Add(new View { Size2D = new Size2D(1920, 1080), Background = LinearGradientMap(false, new[] { 0f, 1f }, new[] { BgTop, Bg }) });
        var wallpaper = Add(new View { Size2D = new Size2D(1920, 1080) });
        ambient.Attach(wallpaper);
        ambientHost = view;

        // 2. Dual Cross-Fading Material You Dynamic Aurora + gentle breathing pulse.
        var auraHost = Add(new View { Size2D = new Size2D(1920, 1080), Opacity = 0.90f });
        view.AuraHost = auraHost;
        view.AuraA = new View { Size2D = new Size2D(1920, 1080), Opacity = 1f };
        view.AuraB = new View { Size2D = new Size2D(1920, 1080), Opacity = 0f };
        auraHost.Add(view.AuraA);
        auraHost.Add(view.AuraB);
        view.AuraBreathAnim = CreateAuraBreathAnimation(auraHost);

        // 3. Hardware 3D glTF 2.0 PBR Glass Prism (full-scale sculpture without Snoopy;
        //    refined floating 3D crystal accent below the clock when Snoopy is active).
        string glbPath = Root + "models/m3-prism.glb";
        if (!ambient.HasMedia)
        {
            view.Prism3D = new Scene3DPrism(glbPath, 1040, 140, 740, 560);
            if (view.Prism3D.View != null)
                building.Root.Add(view.Prism3D.View);
        }
        else
        {
            view.Prism3D = new Scene3DPrism(glbPath, 1920 - Margin - 136, 140, 136, 136);
            if (view.Prism3D.View != null)
                building.Root.Add(view.Prism3D.View);
        }

        // 4. Clean directional scrims: deep left contrast, crisp vivid Snoopy on right.
        Scrim(0, 0, 1920, 180, false, new[] { 0f, 1f }, new[] { .52f, 0f });
        Scrim(0, 0, 1080, 1080, true, new[] { 0f, .56f, 1f }, new[] { .68f, .24f, 0f });
        Scrim(0, 580, 1920, 500, false, new[] { 0f, .44f, 1f }, new[] { 0f, .70f, .96f });

        // 5. Upper-Left Stage: Dynamic Morphing Material 3 Editorial Input Slabs (Row = -1)
        Text("Innganger", Margin + 2, InputHeaderY, 420, 28, 18, Fade(.54f), "Semibold");
        var inputs = BuildHomeInputItems();
        if (inputs.Count == 0)
        {
            var emptyBar = CardView(Margin, 210, 620, 144, 36, SmokedGlass, glass: true, blurRadius: 42f);
            emptyBar.Add(MaterialIcon("settings_input_hdmi", 36, 52, 40, Fade(.78f)));
            emptyBar.Add(Label("Ingen HDMI-innganger funnet", 96, 36, 490, 38, 28, White, "Semibold"));
            emptyBar.Add(Label("Koble til en enhet eller åpne Innstillinger.", 96, 78, 490, 28, 18, Fade(.58f), "Medium"));
        }
        else
        {
            int count = Math.Min(inputs.Count, 4);
            int startY = count == 1 ? 232 : count == 2 ? 210 : count == 3 ? 196 : 186;
            int gap = count == 1 ? 0 : count == 2 ? 22 : count == 3 ? 18 : 14;
            int focusedH = count == 1 ? 196 : count == 2 ? 184 : count == 3 ? 172 : 156;
            int restH = count == 1 ? 152 : count == 2 ? 132 : count == 3 ? 114 : 96;
            int radius = count == 1 ? 42 : count == 2 ? 40 : count == 3 ? 36 : 32;
            int cursorY = startY;
            for (int i = 0; i < count; i++)
            {
                BuildMorphingInputSlab(inputs[i], i, Margin, cursorY, InputBarW, restH, focusedH, startY, gap, radius, count);
                cursorY += restH + gap;
            }
            if (view.StatusPulses.Count > 0)
                view.PulseAnim = CreateStatusPulseAnimation(view.StatusPulses);
        }

        // 6. Bottom Floating Favorites Row (Row = 0, ZERO dock box — pure open negative space!)
        Text("Favoritter", Margin + 2, RailHeaderY, 420, 28, 18, Fade(.54f), "Semibold");

        var railViewport = Add(new View { Position2D = new Position2D(0, RailY - 30), Size2D = new Size2D(1920, 260) });
        var railContainer = new View { Position2D = new Position2D(0, 0), Size2D = new Size2D(5200, 260) };
        railViewport.Add(railContainer);
        view.RailContainer = railContainer;

        var items = BuildHomeFavoriteItems();
        int pinnedCount = items.Count(item => !item.AllApps);
        int cursorX = Margin;
        int localY = 30;
        for (int i = 0; i < items.Count; i++)
        {
            var entry = items[i];
            bool isCircle = entry.AllApps;
            int w = isCircle ? CircleSize : RailCardW;
            int h = isCircle ? CircleSize : RailCardH;
            int r = isCircle ? CircleSize / 2 : RailRadius;
            var palette = MaterialExpressive.FromBrand(entry.Action, entry.App?.Id, entry.App?.Background);

            var underglow = new View
            {
                Position2D = new Position2D(cursorX + 18, localY + h - 18),
                Size2D = new Size2D(w - 36, 26),
                BackgroundColor = palette.FocusGlow,
                CornerRadius = new Vector4(13, 13, 13, 13),
                Opacity = 0
            };
            railContainer.Add(underglow);

            Color bg = isCircle ? SmokedGlass : entry.App != null ? HexColor(entry.App.Background) : GlassTile;
            var card = CardView(cursorX, localY, w, h, r, bg, railContainer, glass: isCircle, blurRadius: 40f);
            card.BorderlineColor = isCircle ? Fade(.14f) : Fade(.10f);

            if (isCircle)
            {
                card.Add(MaterialIcon("apps", w / 2 - 16, 36, 32, Fade(.92f)));
                var cntLbl = Label(entry.Name, 8, 80, w - 16, 24, 15, Fade(.82f), "Semibold");
                cntLbl.HorizontalAlignment = HorizontalAlignment.Center;
                card.Add(cntLbl);
            }
            else if (entry.App != null)
            {
                AddAppArtwork(card, entry.App, w, h, r);
            }
            else
            {
                var fallback = Label(entry.Name, 16, 0, w - 32, h, 24, White, "Semibold");
                fallback.HorizontalAlignment = HorizontalAlignment.Center;
                card.Add(fallback);
            }

            var ring = AddRing(card, w, h, r, 8, 3f);
            int labelY = localY + h + 16;
            var lbl = Label(isCircle ? "Alle apper" : entry.Name, cursorX - 8, labelY, w + 16, 26, 17, Fade(.62f), "Medium");
            lbl.HorizontalAlignment = HorizontalAlignment.Center;
            railContainer.Add(lbl);

            building.Slots.Add(new Slot
            {
                Card = card,
                FocusRing = ring,
                Underglow = underglow,
                Label = lbl,
                Entry = entry,
                Palette = palette,
                Name = entry.Name,
                Action = entry.Action,
                Description = entry.Description,
                Circle = isCircle,
                Row = 0,
                Col = i,
                X = cursorX,
                Y = localY,
                W = w,
                H = h,
                Page = 0,
                LabelY = labelY
            });
            cursorX += w + RailGap;
        }

        if (pinnedCount == 0)
        {
            int hintX = cursorX + 20;
            railContainer.Add(Label("Ingen favoritter valgt ennå", hintX, localY + 34, 640, 34, 22, White, "Semibold"));
            railContainer.Add(Label("Åpne Alle apper og hold OK på en app for å feste den her.", hintX, localY + 72, 680, 28, 17, Fade(.58f), "Medium"));
        }
    }

    void BuildMorphingInputSlab(RuntimeCard entry, int col, int x, int y, int w, int restH, int focusedH, int stackStartY, int stackGap, int radius, int count)
    {
        var palette = MaterialExpressive.FromBrand(entry.Action, entry.Name, entry.App?.Background);

        // Outer container card that smoothly morphs height, position, border & shadow on focus
        var card = CardView(x, y, w, restH, radius, SmokedGlass, glass: true, blurRadius: 44f);
        card.ClippingMode = ClippingModeType.ClipChildren;
        card.BorderlineWidth = 1f;
        card.BorderlineColor = Fade(.12f);
        card.BoxShadow = new Shadow(42, new Color(0, 0, 0, .42f), new Vector2(0, 18), new Vector2(0, 0));

        string lowerName = (entry.Name ?? "").ToLowerInvariant();
        string iconName = lowerName.Contains("playstation") || lowerName.Contains("ps5") || lowerName.Contains("switch") || lowerName.Contains("xbox")
            ? "sports_esports"
            : "settings_input_hdmi";
        string signalLabel = entry.Connected ? "HDMI " + entry.Port + " · Aktiv" : "HDMI " + entry.Port + " · Dvale";

        // ---- Layer 1: Rest (Unfocused) Dark Smoked Frosted Glass Layout ------
        var restLayer = new View
        {
            ParentOrigin = ParentOrigin.Center,
            PivotPoint = PivotPoint.Center,
            PositionUsesPivotPoint = true,
            Size2D = new Size2D(w, restH),
            Opacity = 1f
        };
        int scallopSz = count >= 4 ? 36 : 44;
        var scallop = new ImageView
        {
            ResourceUrl = Root + "icons/m3-scallop.svg",
            Position2D = new Position2D(44, (restH - scallopSz) / 2),
            Size2D = new Size2D(scallopSz, scallopSz),
            DesiredWidth = scallopSz * 2,
            DesiredHeight = scallopSz * 2,
            Color = palette.Primary,
            FittingMode = FittingModeType.ShrinkToFit
        };
        restLayer.Add(scallop);
        int innerIcon = count >= 4 ? 17 : 20;
        scallop.Add(MaterialIcon(iconName, (scallopSz - innerIcon) / 2, (scallopSz - innerIcon) / 2, innerIcon, InkDark));

        int restTextX = 44 + scallopSz + 24;
        int restTitleY = count >= 4 ? 18 : count == 3 ? 22 : 28;
        float restTitleSize = count >= 4 ? 26f : count == 3 ? 30f : 34f;
        restLayer.Add(Label(entry.Name, restTextX, restTitleY, 460, (int)restTitleSize + 8, restTitleSize, Fade(.90f), "Display"));

        int restSubY = restTitleY + (int)restTitleSize + 10;
        if (entry.Connected)
        {
            var pulse = new View
            {
                Position = new Position(restTextX + 4, restSubY + 11, 0),
                Size2D = new Size2D(16, 16),
                PivotPoint = PivotPoint.Center,
                PositionUsesPivotPoint = true,
                BackgroundColor = new Color(0.290f, 0.871f, 0.502f, 0.55f),
                CornerRadius = new Vector4(8, 8, 8, 8)
            };
            restLayer.Add(pulse);
            building.StatusPulses.Add(pulse);
        }
        restLayer.Add(new View
        {
            Position2D = new Position2D(restTextX, restSubY + 7),
            Size2D = new Size2D(8, 8),
            BackgroundColor = entry.Connected ? ConnectedGreen : Fade(.30f),
            CornerRadius = new Vector4(4, 4, 4, 4)
        });
        restLayer.Add(Label(signalLabel, restTextX + 18, restSubY, 320, 22, 16, Fade(.54f), "Medium"));
        AddEditorialBrandLogo(restLayer, entry, w - 44, restH, dark: false, compact: true);
        card.Add(restLayer);

        // ---- Layer 2: Focused High-Contrast Frosted Liquid-White Layout ------
        var focusedLayer = new View
        {
            ParentOrigin = ParentOrigin.Center,
            PivotPoint = PivotPoint.Center,
            PositionUsesPivotPoint = true,
            Size2D = new Size2D(w, focusedH),
            BackgroundColor = LiquidWhite,
            CornerRadius = new Vector4(radius, radius, radius, radius),
            Opacity = 0f
        };
        int fTopY = count >= 4 ? 20 : 28;
        if (entry.Connected)
        {
            var pulseLight = new View
            {
                Position = new Position(48.5f, fTopY + 11, 0),
                Size2D = new Size2D(18, 18),
                PivotPoint = PivotPoint.Center,
                PositionUsesPivotPoint = true,
                BackgroundColor = new Color(0.086f, 0.639f, 0.290f, 0.45f),
                CornerRadius = new Vector4(9, 9, 9, 9)
            };
            focusedLayer.Add(pulseLight);
            building.StatusPulses.Add(pulseLight);
        }
        focusedLayer.Add(new View
        {
            Position2D = new Position2D(44, fTopY + 6),
            Size2D = new Size2D(9, 9),
            BackgroundColor = entry.Connected ? ActiveGreenLight : new Color(0.031f, 0.051f, 0.106f, 0.28f),
            CornerRadius = new Vector4(5, 5, 5, 5)
        });
        focusedLayer.Add(Label(signalLabel, 63, fTopY, 380, 22, 17, InkMuted, "Semibold"));

        float fTitleSize = count >= 4 ? 42f : count == 3 ? 46f : 52f;
        int fTitleY = fTopY + 28;
        focusedLayer.Add(Label(entry.Name, 44, fTitleY, 540, (int)fTitleSize + 10, fTitleSize, InkDark, "Display"));

        int fHintY = focusedH - (count >= 4 ? 40 : 48);
        focusedLayer.Add(Label("Trykk OK for å velge", 44, fHintY, 420, 26, 17, ActionCobalt, "Semibold"));

        var focusedLogo = AddEditorialBrandLogo(focusedLayer, entry, w - 44, focusedH, dark: true, compact: false);
        card.Add(focusedLayer);

        building.Slots.Add(new Slot
        {
            Card = card,
            FocusedLayer = focusedLayer,
            RestLayer = restLayer,
            FocusedLogo = focusedLogo,
            Entry = entry,
            Palette = palette,
            Name = entry.Name,
            Action = entry.Action,
            Description = signalLabel,
            Source = true,
            Connected = entry.Connected,
            BigInput = true,
            Row = -1,
            Col = col,
            X = x,
            Y = y,
            W = w,
            H = restH,
            RestH = restH,
            FocusedH = focusedH,
            StackStartY = stackStartY,
            StackGap = stackGap,
            Page = 0
        });
    }

    View AddEditorialBrandLogo(View parent, RuntimeCard entry, int rightEdge, int containerH, bool dark, bool compact)
    {
        Color tint = dark ? InkDark : White;
        var app = entry.App;
        if (app != null && app.Asset == "brands/playstation5.svg")
        {
            int ps = compact ? 34 : 44;
            int wordW = compact ? 116 : 150;
            int wordH = compact ? 26 : 34;
            int gap = compact ? 14 : 16;
            int totalW = ps + gap + wordW;
            int boxH = Math.Max(ps, wordH);
            var host = new View
            {
                Position = new Position(rightEdge - totalW / 2f, containerH / 2f, 0),
                Size2D = new Size2D(totalW, boxH),
                PivotPoint = PivotPoint.Center,
                PositionUsesPivotPoint = true
            };
            host.Add(new ImageView { ResourceUrl = Root + "brands/playstation.svg", Position2D = new Position2D(0, (boxH - ps) / 2), Size2D = new Size2D(ps, ps), DesiredWidth = ps * 2, DesiredHeight = ps * 2, Color = tint, FittingMode = FittingModeType.ShrinkToFit, SamplingMode = SamplingModeType.BoxThenLanczos });
            host.Add(new ImageView { ResourceUrl = Root + "brands/playstation5.svg", Position2D = new Position2D(ps + gap, (boxH - wordH) / 2), Size2D = new Size2D(wordW, wordH), DesiredWidth = wordW * 2, DesiredHeight = wordH * 2, Color = tint, FittingMode = FittingModeType.ShrinkToFit, SamplingMode = SamplingModeType.BoxThenLanczos });
            parent.Add(host);
            return host;
        }
        if (app != null && app.Asset == "brands/appletv.svg")
        {
            int side = compact ? 92 : 118;
            var logo = new ImageView
            {
                ResourceUrl = Root + "brands/appletv.svg",
                Position = new Position(rightEdge - side / 2f, containerH / 2f, 0),
                Size2D = new Size2D(side, side),
                PivotPoint = PivotPoint.Center,
                PositionUsesPivotPoint = true,
                DesiredWidth = side * 2,
                DesiredHeight = side * 2,
                Color = tint,
                FittingMode = FittingModeType.ShrinkToFit,
                SamplingMode = SamplingModeType.BoxThenLanczos
            };
            parent.Add(logo);
            return logo;
        }
        int sz = compact ? 36 : 46;
        var generic = MaterialIcon("settings_input_hdmi", rightEdge - sz, (containerH - sz) / 2, sz, dark ? InkDark : Fade(.72f));
        parent.Add(generic);
        return generic;
    }

    List<RuntimeCard> BuildHomeInputItems()
    {
        var list = new List<RuntimeCard>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var src in data.Sources.OrderByDescending(s => s.Id == lastSource).ThenByDescending(s => s.Connected).ThenBy(s => s.Port))
        {
            var card = ResolveCard("hdmi:" + src.Id);
            if (card != null && seen.Add(card.Action))
                list.Add(card);
        }
        return list;
    }

    // Strictly user-pinned app favorites only (never HDMI inputs, never usage auto-fill).
    List<RuntimeCard> BuildHomeFavoriteItems()
    {
        var list = new List<RuntimeCard>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in data.PinnedAppKeys)
        {
            if (!key.StartsWith("app:", StringComparison.Ordinal))
                continue;
            var card = ResolveCard(key);
            if (card != null && seen.Add(card.Action))
                list.Add(card);
        }
        int total = library.Count(a => !a.Utility);
        list.Add(new RuntimeCard
        {
            Name = total + " apper",
            Action = "page:1",
            Description = "Utforsk alle " + total + " installerte apper på TV-en",
            AllApps = true
        });
        return list;
    }

    void UpdateDynamicAtmosphere(Slot activeSlot, bool animate)
    {
        if (shown == null || shown.Page != 0 || activeSlot == null)
            return;
        var pal = activeSlot.Palette ?? MaterialExpressive.FromBrand(activeSlot.Action, activeSlot.Source ? activeSlot.Name : activeSlot.Entry?.App?.Id, activeSlot.Entry?.App?.Background);
        var grad = LinearGradientMap(true, new[] { 0f, .50f, 1f }, new[] { pal.AuraStrong, pal.AuraSoft, Clear });
        if (shown.AuraA != null && shown.AuraB != null)
        {
            var incoming = shown.AuraSlotIndex == 0 ? shown.AuraB : shown.AuraA;
            var outgoing = shown.AuraSlotIndex == 0 ? shown.AuraA : shown.AuraB;
            shown.AuraSlotIndex = 1 - shown.AuraSlotIndex;
            incoming.Background = grad;
            DisposeAnim(ref auraFadeAnimation);
            if (animate)
            {
                incoming.Opacity = 0f;
                auraFadeAnimation = new Animation(AuraFadeMs)
                {
                    EndAction = Animation.EndActions.StopFinal,
                    DefaultAlphaFunction = MaterialExpressive.EmphasizedDecelerate()
                };
                auraFadeAnimation.AnimateTo(incoming, "Opacity", 1f);
                auraFadeAnimation.AnimateTo(outgoing, "Opacity", 0f);
                auraFadeAnimation.Play();
            }
            else
            {
                incoming.Opacity = 1f;
                outgoing.Opacity = 0f;
            }
        }
        shown.Prism3D?.SetTint(pal);
    }

    static Animation CreateAuraBreathAnimation(View auraHost)
    {
        try
        {
            var anim = new Animation(5600)
            {
                Looping = true,
                DefaultAlphaFunction = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseInOutSine)
            };
            var kf = new KeyFrames();
            kf.Add(0f, 0.78f);
            kf.Add(0.5f, 1.0f);
            kf.Add(1f, 0.78f);
            anim.AnimateBetween(auraHost, "Opacity", kf);
            return anim;
        }
        catch { return null; }
    }

    static Animation CreateStatusPulseAnimation(List<View> pulses)
    {
        try
        {
            var anim = new Animation(2800)
            {
                Looping = true,
                DefaultAlphaFunction = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseOutSine)
            };
            var scaleKf = new KeyFrames();
            scaleKf.Add(0f, new Vector3(0.65f, 0.65f, 1f));
            scaleKf.Add(0.70f, new Vector3(1.65f, 1.65f, 1f));
            scaleKf.Add(1f, new Vector3(1.65f, 1.65f, 1f));
            var opKf = new KeyFrames();
            opKf.Add(0f, 0.70f);
            opKf.Add(0.70f, 0f);
            opKf.Add(1f, 0f);
            foreach (var p in pulses)
            {
                anim.AnimateBetween(p, "Scale", scaleKf);
                anim.AnimateBetween(p, "Opacity", opKf);
            }
            return anim;
        }
        catch { return null; }
    }

    static void SetLoopAnimationActive(Animation anim, bool active)
    {
        if (anim == null)
            return;
        try
        {
            if (active)
                anim.Play();
            else
                anim.Pause();
        }
        catch { }
    }

    static void DisposeAnim(ref Animation anim)
    {
        if (anim == null)
            return;
        try { anim.Stop(); anim.Dispose(); } catch { }
        anim = null;
    }

    void StopTransientAnimations()
    {
        DisposeAnim(ref focusAnimation);
        DisposeAnim(ref railAnimation);
        DisposeAnim(ref auraFadeAnimation);
        DisposeAnim(ref entranceAnimation);
        DisposeAnim(ref dialogAnimation);
    }

    void PlayEntranceCascade(PageView view)
    {
        if (view == null || view.Slots.Count == 0)
            return;
        DisposeAnim(ref entranceAnimation);
        try
        {
            int totalSlots = Math.Min(view.Slots.Count, 12);
            entranceAnimation = new Animation(EntranceMs + totalSlots * 20)
            {
                EndAction = Animation.EndActions.StopFinal,
                DefaultAlphaFunction = MaterialExpressive.EmphasizedDecelerate()
            };
            for (int i = 0; i < totalSlots; i++)
            {
                var s = view.Slots[i];
                if (ReferenceEquals(s, focused) || s.BigInput)
                    continue;
                var restPos = new Position(s.X + s.W / 2f, s.Y + s.H / 2f, 0);
                var startPos = new Position(s.X + s.W / 2f, s.Y + s.H / 2f + 14, 0);
                s.Card.Position = startPos;
                entranceAnimation.AnimateTo(s.Card, "Position", restPos, i * 18, EntranceMs + i * 18);
            }
            entranceAnimation.Play();
        }
        catch { }
    }

    // ---- Apps (5x3 Grid with Material 3 Expressive Cards) --------------------
    void BuildLibrary()
    {
        int total = library.Count(app => !app.Utility);
        Text("Apper", Margin, 144, 220, 44, 36, White, "Display");
        Text(total == 1 ? "1 installert" : total + " installert", 204, 152, 360, 34, 22, Fade(.52f), "Medium");
        if (library.Count == 0)
        {
            Text("Fant ingen installerte apper.", Margin, 320, 1500, 70, 32, White, "Medium");
            return;
        }
        int pageCount = AppLibrary.PageCount(library.Count);
        libraryPage = Math.Clamp(libraryPage, 0, pageCount - 1);
        if (pageCount > 1)
        {
            int dotsWidth = (pageCount - 1) * 15 + 24;
            var pageLabel = Text("Side " + (libraryPage + 1) + " av " + pageCount, 1920 - Margin - dotsWidth - 14 - 240, 152, 240, 34, 21, Fade(.56f), "Medium");
            pageLabel.HorizontalAlignment = HorizontalAlignment.End;
            int dotX = 1920 - Margin - dotsWidth;
            for (int p = 0; p < pageCount; p++)
            {
                int w = p == libraryPage ? 24 : 8;
                Panel(dotX, 165, w, 8, p == libraryPage ? White : Fade(.22f), 4);
                dotX += w + 7;
            }
        }
        int start = libraryPage * AppLibrary.PageSize, count = AppLibrary.VisibleCount(library.Count, libraryPage);
        for (int i = 0; i < count; i++)
        {
            var app = library[start + i];
            int x = 96 + (i % AppLibrary.Columns) * GridPitchX;
            int y = GridTop + (i / AppLibrary.Columns) * GridPitchY;
            var card = CardView(x, y, GridCardW, GridCardH, GridRadius, HexColor(app.Background));
            card.BorderlineColor = Fade(.10f);
            AddAppArtwork(card, app, GridCardW, GridCardH, GridRadius);
            bool isPinned = data.PinnedAppKeys.Contains("app:" + app.Id);
            if (isPinned)
            {
                var badge = new View
                {
                    Position2D = new Position2D(GridCardW - 96, 14),
                    Size2D = new Size2D(82, 26),
                    BackgroundColor = White,
                    CornerRadius = new Vector4(13, 13, 13, 13)
                };
                var badgeLbl = Label("Favoritt", 0, 0, 82, 26, 13, InkDark, "Semibold");
                badgeLbl.HorizontalAlignment = HorizontalAlignment.Center;
                badge.Add(badgeLbl);
                card.Add(badge);
            }
            var ring = AddRing(card, GridCardW, GridCardH, GridRadius);
            int labelY = y + GridCardH + 18;
            var label = Text(app.Name, x, labelY, GridCardW, 34, 22, Fade(.68f), "Medium");
            building.Slots.Add(new Slot
            {
                Card = card,
                FocusRing = ring,
                Label = label,
                Name = app.Name,
                Action = "app:" + app.Id,
                Description = NormalizeDescription(app.Description),
                Row = i / AppLibrary.Columns,
                Col = i % AppLibrary.Columns,
                X = x,
                Y = y,
                W = GridCardW,
                H = GridCardH,
                Page = 1,
                LabelY = labelY
            });
        }
    }

    // ---- Quick Settings (4x2 Google Material 3 Expressive Frosted Glass Tiles) -
    void BuildSettings()
    {
        Text("Hurtiginnstillinger", Margin, 144, 420, 44, 36, White, "Display");
        Text("Daglige TV-kontroller", 446, 152, 500, 34, 22, Fade(.52f), "Medium");
        RefreshSettings();
        SettingsTile("Volum", "volume", "OK · venstre / høyre justerer", 0, 0, bar: true, dot: false, icon: "volume_up");
        SettingsTile("Lysstyrke", "brightness", "OK · venstre / høyre justerer", 1, 0, bar: true, dot: false, icon: "light_mode");
        SettingsTile("Spillmodus", "game-mode", "Trykk OK for å slå på eller av", 2, 0, bar: false, dot: true, icon: "sports_esports");
        SettingsTile("Innsovning", "sleeptimer", "Trykk OK for å endre tiden", 3, 0, bar: false, dot: true, icon: "bedtime");
        SettingsTile("Lyd", "mute", "Trykk OK for å dempe lyden", 0, 1, bar: false, dot: true, icon: "volume_off");
        SettingsTile("Kontrollere", "controllers", "DualSense · hold PS + Create", 1, 1, bar: false, dot: false, icon: "sports_esports");
        SettingsTile("Nettverk", "network", "Wi-Fi og nettverksoppsett", 2, 1, bar: false, dot: false, icon: "wifi");
        SettingsTile("Avansert", "app:org.tizen.menu", "Samsungs fullstendige meny", 3, 1, bar: false, dot: false, icon: "tune");
    }

    void SettingsTile(string name, string action, string description, int column, int row, bool bar, bool dot, string icon)
    {
        int x = 96 + column * TilePitchX, y = TileTop + row * TilePitchY;
        var card = CardView(x, y, TileW, TileH, TileRadius, GlassTile, glass: true, blurRadius: 42f);
        card.Add(Label(name, 28, 28, TileW - 96, 34, 23, Fade(.68f), "Semibold"));
        View statusDot = null;
        if (dot)
        {
            statusDot = new View { Position2D = new Position2D(TileW - 38, 36), Size2D = new Size2D(11, 11), BackgroundColor = Fade(.24f), CornerRadius = new Vector4(6, 6, 6, 6) };
            card.Add(statusDot);
        }
        else if (!string.IsNullOrEmpty(icon))
        {
            card.Add(MaterialIcon(icon, TileW - 56, 28, 28, Fade(.58f)));
        }
        var value = Label("", 28, 114, TileW - 56, 68, 54, White, "Display");
        card.Add(value);
        View fill = null, thumb = null;
        if (bar)
        {
            card.Add(new View { Position2D = new Position2D(28, TileH - 76), Size2D = new Size2D(BarWidth, 12), BackgroundColor = Fade(.14f), CornerRadius = new Vector4(6, 6, 6, 6) });
            fill = new View { Position2D = new Position2D(28, TileH - 76), Size2D = new Size2D(0, 12), BackgroundColor = White, CornerRadius = new Vector4(6, 6, 6, 6), Opacity = 0 };
            card.Add(fill);
            thumb = new View { Position2D = new Position2D(28, TileH - 82), Size2D = new Size2D(8, 24), BackgroundColor = White, CornerRadius = new Vector4(4, 4, 4, 4), Opacity = 0 };
            card.Add(thumb);
        }
        card.Add(Label(description, 28, TileH - 46, TileW - 56, 28, 18, Fade(.48f), "Medium"));
        var ring = AddRing(card, TileW, TileH, TileRadius);
        building.Slots.Add(new Slot
        {
            Card = card,
            FocusRing = ring,
            Value = value,
            Bar = fill,
            Thumb = thumb,
            StatusDot = statusDot,
            Name = name,
            Action = action,
            Description = description,
            Row = row,
            Col = column,
            X = x,
            Y = y,
            W = TileW,
            H = TileH,
            Page = 2
        });
    }

    void SetBar(View bar, View thumb, double fraction, bool activeEdit)
    {
        if (bar == null)
            return;
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        int w = (int)Math.Round(BarWidth * fraction);
        bar.Size2D = new Size2D(w, 12);
        bar.BackgroundColor = activeEdit ? EditAccent : White;
        bar.Opacity = fraction > 0 ? 1 : 0;
        if (thumb != null)
        {
            thumb.Position2D = new Position2D(28 + Math.Clamp(w - 4, 0, BarWidth - 8), TileH - 82);
            thumb.BackgroundColor = activeEdit ? EditAccent : White;
            thumb.Opacity = 1;
        }
    }

    void UpdateSettingsValues()
    {
        if (page != 2)
            return;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            bool isFocused = area != 0 && selected == i;
            bool isEditing = editing == slot.Action;
            slot.Card.BackgroundColor = isEditing ? GlassTileEdit : isFocused ? GlassTileFocus : GlassTile;
            switch (slot.Action)
            {
                case "volume":
                    SetText(slot.Value, currentVolume < 0 ? "Utilgjengelig" : currentVolume.ToString(CultureInfo.InvariantCulture));
                    SetBar(slot.Bar, slot.Thumb, currentVolume / 100.0, isEditing);
                    break;
                case "brightness":
                    bool numeric = double.TryParse(SettingValue("brightness"), NumberStyles.Float, CultureInfo.InvariantCulture, out var level);
                    SetText(slot.Value, numeric ? level.ToString("0", CultureInfo.InvariantCulture) : SettingName("brightness"));
                    SetBar(slot.Bar, slot.Thumb, numeric && brightnessMax > brightnessMin ? (level - brightnessMin) / (brightnessMax - brightnessMin) : 0, isEditing);
                    break;
                case "game-mode":
                    SetText(slot.Value, SettingName("game-mode"));
                    if (slot.StatusDot != null)
                        slot.StatusDot.BackgroundColor = SettingValue("game-mode") == "1" ? ConnectedGreen : Fade(.24f);
                    break;
                case "sleeptimer":
                    SetText(slot.Value, SettingName("sleeptimer"));
                    if (slot.StatusDot != null)
                        slot.StatusDot.BackgroundColor = !string.IsNullOrEmpty(SettingValue("sleeptimer")) && SettingValue("sleeptimer") != "0" ? EditAccent : Fade(.24f);
                    break;
                case "mute":
                    SetText(slot.Value, currentMute < 0 ? "Utilgjengelig" : currentMute == 1 ? "Lyd av" : "Lyd på");
                    if (slot.StatusDot != null)
                        slot.StatusDot.BackgroundColor = currentMute == 0 ? ConnectedGreen : currentMute == 1 ? Alert : Fade(.24f);
                    break;
                case "controllers":
                    SetText(slot.Value, "Koble til");
                    break;
                case "network":
                    SetText(slot.Value, "Tilkoblinger");
                    break;
                default:
                    SetText(slot.Value, "Alle valg");
                    break;
            }
        }
    }

    // ---- Card Resolution & Options (Hold OK) ---------------------------------
    RuntimeCard ResolveCard(string action)
    {
        if (string.IsNullOrEmpty(action))
            return null;
        if (action.StartsWith("hdmi:"))
        {
            int id;
            if (!int.TryParse(action.Substring(5), out id))
                return null;
            var source = data.Sources.FirstOrDefault(item => item.Id == id);
            if (source == null)
                return null;
            string name = source.Name ?? ("HDMI " + source.Port), lower = name.ToLowerInvariant();
            LibraryApp brand = null;
            if (lower.Contains("apple") && lower.Contains("tv"))
                brand = new LibraryApp { Id = action, Name = name, Asset = "brands/appletv.svg", Fit = "contain", Background = "#15171E", Width = 24, Height = 24 };
            else if (lower.Contains("playstation") || lower.Contains("ps5"))
                brand = new LibraryApp { Id = action, Name = name, Asset = "brands/playstation5.svg", Fit = "contain", Background = "#2940B8", Width = 24, Height = 6 };
            return new RuntimeCard
            {
                Name = name,
                Action = action,
                Source = true,
                Connected = source.Connected,
                Port = source.Port,
                App = brand,
                Description = "HDMI " + source.Port + " · " + (source.Connected ? "Aktiv" : "Dvale")
            };
        }
        if (action.StartsWith("app:"))
        {
            var app = library.FirstOrDefault(item => item.Id == action.Substring(4));
            if (app != null)
                return new RuntimeCard { Name = app.Name, Action = action, App = app, Description = NormalizeDescription(app.Description) };
        }
        return null;
    }

    static string NormalizeDescription(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return "Installert på TV-en";
        string trimmed = description.Trim();
        return trimmed.Equals("Streaming", StringComparison.OrdinalIgnoreCase) ? "Strømming" : trimmed;
    }

    string SourceName(string action)
    {
        int id;
        var source = action.StartsWith("hdmi:") && int.TryParse(action.Substring(5), out id) ? data.Sources.FirstOrDefault(item => item.Id == id) : null;
        return source == null ? "inngang" : string.IsNullOrWhiteSpace(source.Name) ? "HDMI " + source.Port : source.Name;
    }

    void CancelHold()
    {
        holdTimer?.Stop();
        holdPending = false;
        holdHandled = false;
    }

    void OpenOptions()
    {
        if (page > 1 || area == 0 || editing != "" || selected < 0 || selected >= slots.Count)
        {
            holdHandled = false;
            return;
        }
        var slot = slots[selected];
        if (!slot.Action.StartsWith("app:"))
        {
            holdHandled = false;
            return;
        }
        optionAction = slot.Action;
        optionName = slot.Name;
        optionsOpen = true;
        optionIndex = 0;
        DrawOptions();
    }

    void AddOptionView(View view)
    {
        optionViews.Add(view);
        Window.Default.Add(view);
    }

    void CloseOptions()
    {
        DisposeAnim(ref dialogAnimation);
        foreach (var view in optionViews)
        {
            Window.Default.Remove(view);
            view.Dispose();
        }
        optionViews.Clear();
        optionsOpen = false;
    }

    void DrawOptions(bool animate = true)
    {
        DisposeAnim(ref dialogAnimation);
        foreach (var view in optionViews)
        {
            Window.Default.Remove(view);
            view.Dispose();
        }
        optionViews.Clear();
        optionCommands.Clear();
        bool pinned = data.PinnedAppKeys.Contains(optionAction);
        var labels = new List<string> { pinned ? "Fjern fra favoritter" : "Fest til favoritter" };
        optionCommands.Add("pin");
        if (pinned && data.PinnedAppKeys.Count > 1)
        {
            labels.Add("Flytt i favoritter");
            optionCommands.Add("move");
        }
        labels.Add("Avbryt");
        optionCommands.Add("cancel");
        optionIndex = Math.Max(0, Math.Min(optionIndex, labels.Count - 1));
        int h = 156 + labels.Count * 76;
        int x = 660, y = (1080 - h) / 2;
        AddOptionView(new View { Size2D = new Size2D(1920, 1080), BackgroundColor = new Color(0, 0, 0, .58f) });
        var dialog = new View
        {
            Position = new Position(x + 300f, y + h / 2f, 0),
            Size2D = new Size2D(600, h),
            PivotPoint = new Position(.5f, .5f, .5f),
            PositionUsesPivotPoint = true,
            BackgroundColor = new Color(0.055f, 0.075f, 0.130f, 0.88f),
            CornerRadius = new Vector4(38, 38, 38, 38),
            BorderlineWidth = 1f,
            BorderlineColor = Fade(.16f),
            BorderlineOffset = -1,
            BoxShadow = new Shadow(56, new Color(0, 0, 0, .74f), new Vector2(0, 24), new Vector2(0, 0))
        };
        MaterialExpressive.TryApplyGlassBlur(dialog, 42f);
        AddOptionView(dialog);
        dialog.Add(Label(optionName, 36, 32, 528, 44, 32, White, "Display"));
        dialog.Add(Label("Velg handling med fjernkontrollen", 36, 78, 528, 30, 19, Fade(.56f), "Medium"));
        for (int i = 0; i < labels.Count; i++)
        {
            bool active = i == optionIndex;
            var item = new View
            {
                Position2D = new Position2D(36, 128 + i * 76),
                Size2D = new Size2D(528, 62),
                BackgroundColor = active ? White : Fade(.09f),
                CornerRadius = new Vector4(31, 31, 31, 31)
            };
            var lbl = Label(labels[i], 28, 0, 472, 62, 23, active ? InkDark : White, "Semibold");
            item.Add(lbl);
            dialog.Add(item);
        }
        if (animate)
        {
            try
            {
                dialog.Scale = new Vector3(0.92f, 0.92f, 1f);
                dialogAnimation = new Animation(240)
                {
                    EndAction = Animation.EndActions.StopFinal,
                    DefaultAlphaFunction = MaterialExpressive.ExpressiveSpring()
                };
                dialogAnimation.AnimateTo(dialog, "Scale", new Vector3(1f, 1f, 1f));
                dialogAnimation.Play();
            }
            catch { dialog.Scale = new Vector3(1f, 1f, 1f); }
        }
    }

    void HandleOptionsKey(string key)
    {
        if (key == "Up" || key == "Down")
        {
            optionIndex = (optionIndex + (key == "Up" ? -1 : 1) + optionCommands.Count) % optionCommands.Count;
            DrawOptions(false);
            return;
        }
        if (IsBack(key))
        {
            CloseOptions();
            CancelHold();
            return;
        }
        if (key != "Return" && key != "KP_Enter")
            return;
        string command = optionCommands[optionIndex], action = optionAction;
        suppressEnterRelease = true;
        CloseOptions();
        CancelHold();
        if (command == "pin")
        {
            bool wasPinned = data.PinnedAppKeys.Contains(action);
            int prevCol = selected >= 0 && selected < slots.Count ? slots[selected].Col : 0;
            data.ToggleAppFavorite(action);
            dataVersion++;
            if (page == 0 && wasPinned)
            {
                BuildPage();
                var railSlots = slots.Where(s => s.Row == 0).OrderBy(s => s.Col).ToList();
                if (railSlots.Count > 0)
                {
                    selected = slots.IndexOf(railSlots[Math.Clamp(prevCol, 0, railSlots.Count - 1)]);
                    lastRailIndex = selected;
                    UpdateFocus(false);
                }
            }
            else
            {
                BuildPage(action);
            }
        }
        if (command == "move")
        {
            movingFavorite = true;
            page = 0;
            area = 1;
            BuildPage(action);
            notice.Text = "Venstre / høyre flytter · OK eller Tilbake for å fullføre";
        }
    }

    void HandleMoveKey(string key)
    {
        if (key == "Left" || key == "Right")
        {
            data.MoveAppFavorite(optionAction, key == "Left" ? -1 : 1);
            dataVersion++;
            page = 0;
            area = 1;
            BuildPage(optionAction);
            notice.Text = "Venstre / høyre flytter · OK eller Tilbake for å fullføre";
        }
        else if (key == "Return" || key == "KP_Enter" || IsBack(key))
        {
            movingFavorite = false;
            if (key == "Return" || key == "KP_Enter")
                suppressEnterRelease = true;
            BuildPage(optionAction);
        }
    }

    // ---- Artwork Cache -------------------------------------------------------
    void AddAppArtwork(View card, LibraryApp app, int w, int h, int radius)
    {
        if (string.IsNullOrWhiteSpace(app.Asset))
        {
            var label = Label(app.Name, 16, 0, w - 32, h, w < 260 ? 22 : 28, app.Background.StartsWith("#F", StringComparison.OrdinalIgnoreCase) ? InkDark : White, "Semibold");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            card.Add(label);
            return;
        }
        if (app.Id == "IkWsFHtOY9.Stremio")
        {
            int side = w < 260 ? 40 : 54, fontSize = w < 260 ? 23 : 30, textWidth = w < 260 ? 96 : 126, gap = 12;
            int left = (w - (side + gap + textWidth)) / 2;
            AddBrandImage(card, app.Asset, left, (h - side) / 2, side, side);
            card.Add(Label("stremio", left + side + gap, 0, textWidth, h, fontSize, White, "Semibold"));
            return;
        }
        if (!app.Utility)
        {
            var cached = GetArtwork(app, w, h, radius);
            if (cached.Owner == null || cached.Owner != building && cached.Owner.Key == building.Key)
            {
                if (cached.Image.LoadingStatus != ImageView.LoadingStatusType.Ready)
                    pageArtworkCold++;
                cached.Parent.Remove(cached.Image);
                card.Add(cached.Image);
                cached.Parent = card;
                cached.Owner = building;
            }
            else
                card.Add(CreateArtworkImage(app, w, h, radius));
        }
    }

    void AddBrandImage(View parent, string asset, int x, int y, int w, int h) =>
        parent.Add(new ImageView { ResourceUrl = Root + asset, Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), DesiredWidth = w * 2, DesiredHeight = h * 2, FittingMode = FittingModeType.ShrinkToFit, SamplingMode = SamplingModeType.BoxThenLanczos });

    void PreloadArtwork()
    {
        artworkPreloadRoot = new View { Position2D = new Position2D(-4000, -4000), Size2D = new Size2D(400, 400), Opacity = 0 };
        Window.Default.Add(artworkPreloadRoot);
        foreach (var app in library)
            if (!app.Utility && !string.IsNullOrWhiteSpace(app.Asset) && app.Id != "IkWsFHtOY9.Stremio")
                GetArtwork(app, GridCardW, GridCardH, GridRadius);
    }

    float AssetAspect(LibraryApp app)
    {
        if (assetAspects.TryGetValue(app.Asset, out var cached))
            return cached;
        float aspect = app.Width > 0 && app.Height > 0 ? app.Width / (float)app.Height : 16f / 9f;
        try
        {
            string full = Root + app.Asset;
            if (full.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            {
                var svg = XDocument.Load(full).Root;
                var vb = (svg?.Attribute("viewBox")?.Value ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                if (vb.Length == 4 && float.TryParse(vb[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var vw) && float.TryParse(vb[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var vh) && vw > 0 && vh > 0)
                    aspect = vw / vh;
            }
        }
        catch { }
        assetAspects[app.Asset] = aspect;
        return aspect;
    }

    CachedArtwork GetArtwork(LibraryApp app, int w, int h, int radius)
    {
        string key = app.Id + "@" + w + "x" + h;
        if (artworkCache.TryGetValue(key, out var cached))
            return cached;
        var image = CreateArtworkImage(app, w, h, radius, false);
        cached = new CachedArtwork { Image = image, Parent = artworkPreloadRoot };
        artworkCache.Add(key, cached);
        artworkViewsCreated++;
        image.ResourceReady += (s, e) => WriteState("artwork_ready", true);
        artworkPreloadRoot.Add(image);
        image.ResourceUrl = Root + app.Asset;
        return cached;
    }

    ImageView CreateArtworkImage(LibraryApp app, int w, int h, int radius, bool load = true)
    {
        bool cover = app.Fit == "cover", full = cover || app.Fit == "contain-full";
        int iw = full ? w : Math.Min(w - 52, w < 260 ? 176 : 230);
        int ih = full ? h : Math.Min(h - 42, w < 260 ? 72 : 86);
        var crop = app.Crop;
        if (!full)
        {
            float aspect = AssetAspect(app);
            if (iw / (float)ih > aspect)
                iw = Math.Max(1, (int)Math.Round(ih * aspect));
            else
                ih = Math.Max(1, (int)Math.Round(iw / aspect));
        }
        if (app.Asset == "brands/appletv.svg")
        {
            iw = Math.Min(w - 56, w < 260 ? 116 : 162);
            ih = iw;
        }
        float cropWidth = crop == null ? 1 : crop[2], cropHeight = crop == null ? 1 : crop[3];
        var image = new ImageView
        {
            Position2D = new Position2D((w - iw) / 2, (h - ih) / 2),
            Size2D = new Size2D(iw, ih),
            FittingMode = cover ? FittingModeType.ScaleToFill : FittingModeType.ShrinkToFit,
            SamplingMode = SamplingModeType.BoxThenLanczos,
            DesiredWidth = (int)Math.Ceiling(iw * 2 / cropWidth),
            DesiredHeight = (int)Math.Ceiling(ih * 2 / cropHeight),
            ReleasePolicy = ReleasePolicyType.Destroyed,
            CornerRadius = new Vector4(radius, radius, radius, radius)
        };
        if (crop != null)
            image.PixelArea = new RelativeVector4(crop[0], crop[1], crop[2], crop[3]);
        if (load)
            image.ResourceUrl = Root + app.Asset;
        return image;
    }

    int ArtworkReadyCount() => artworkCache.Values.Count(c => c.Image.LoadingStatus == ImageView.LoadingStatusType.Ready);
    string ArtworkPending() => string.Join(";", artworkCache.Where(e => e.Value.Image.LoadingStatus != ImageView.LoadingStatusType.Ready).Select(e => e.Key + ":" + e.Value.Image.LoadingStatus));

    // ---- Focus, Material 3 Expressive Spring Physics & Rail Scrolling --------
    void StopFocusAnimation()
    {
        if (focusAnimation != null) { focusAnimation.Stop(); focusAnimation.Dispose(); focusAnimation = null; }
    }

    void StopRailAnimation()
    {
        if (railAnimation != null) { railAnimation.Stop(); railAnimation.Dispose(); railAnimation = null; }
    }

    void UpdateFocus(bool animate = true)
    {
        StopFocusAnimation();
        Slot next = area != 0 && selected >= 0 && selected < slots.Count ? slots[selected] : null;
        SetTabsFocused(shown, area == 0);
        bool slotChanged = !ReferenceEquals(next, focused);
        bool needsSlabLayout = page == 0 && (slotChanged || !animate);
        if (slotChanged || needsSlabLayout)
        {
            if (animate)
            {
                focusAnimation = new Animation(FocusSpringMs)
                {
                    EndAction = Animation.EndActions.StopFinal,
                    DefaultAlphaFunction = MaterialExpressive.ExpressiveSpring()
                };
            }
            if (focused != null && !focused.BigInput)
                ApplySlotStyle(focused, false, focusAnimation);
            if (next != null && !next.BigInput)
            {
                ApplySlotStyle(next, true, focusAnimation);
                next.Card.RaiseToTop();
            }
            if (page == 0)
                LayoutInputSlabs(next != null && next.BigInput ? next : null, focusAnimation);
            focused = next;
            focusAnimation?.Play();
        }
        if (page == 0)
        {
            if (next != null)
            {
                if (next.Row == -1)
                    lastInputIndex = selected;
                else if (next.Row == 0)
                {
                    lastRailIndex = selected;
                    ScrollRailTo(next, animate);
                }
                UpdateDynamicAtmosphere(next, animate);
            }
            else if (slots.Count > 0)
            {
                int fallbackIdx = lastInputIndex >= 0 && lastInputIndex < slots.Count ? lastInputIndex : DefaultSelection();
                if (fallbackIdx >= 0 && fallbackIdx < slots.Count)
                    UpdateDynamicAtmosphere(slots[fallbackIdx], false);
            }
        }
        if (page == 2)
            UpdateSettingsValues();
        string detailText = "";
        if (editing != "")
            detailText = "Venstre / høyre justerer " + (editing == "volume" ? "volum" : "lysstyrke") + " · OK eller Tilbake for å fullføre";
        else if (next != null)
            detailText = page == 1 && data != null && data.PinnedAppKeys.Contains(next.Action)
                ? next.Name + " · Favoritt · " + next.Description
                : next.Name + " · " + next.Description;
        else if (area == 0)
            detailText = "Venstre / høyre bytter side · Ned går til innholdet";
        SetText(detail, detailText);
        WriteState("focus", true);
    }

    void ScrollRailTo(Slot target, bool animate)
    {
        if (shown?.RailContainer == null || target == null)
            return;
        int rightEdge = target.X + target.W + Margin;
        int desired = shown.RailScrollX;
        int minScroll = target.Col == 0 ? 0 : target.X - Margin;
        int maxScroll = rightEdge - 1920;
        if (desired < maxScroll)
            desired = maxScroll;
        if (desired > minScroll)
            desired = minScroll;
        desired = Math.Max(0, desired);
        if (desired == shown.RailScrollX)
            return;
        shown.RailScrollX = desired;
        StopRailAnimation();
        var pos = new Position(-desired, 0, 0);
        if (animate)
        {
            railAnimation = new Animation(RailScrollMs)
            {
                EndAction = Animation.EndActions.StopFinal,
                DefaultAlphaFunction = MaterialExpressive.EmphasizedDecelerate()
            };
            railAnimation.AnimateTo(shown.RailContainer, "Position", pos);
            railAnimation.Play();
        }
        else
            shown.RailContainer.Position = pos;
    }

    void SetTabsFocused(PageView view, bool value)
    {
        if (view?.Tabs == null || view.TabsFocused == value)
            return;
        view.TabsFocused = value;
        var tab = view.Tabs[view.Page];
        tab.BorderlineWidth = value ? 3f : 0f;
        tab.BorderlineColor = EditAccent;
    }

    // Morphs stacked Input Slabs: focused slab smoothly expands into high-contrast frosted
    // liquid-white glass while inactive slabs compress smoothly into dark smoked glass.
    void LayoutInputSlabs(Slot focusedInput, Animation animation)
    {
        var inputSlots = slots.Where(s => s.BigInput).OrderBy(s => s.Col).ToList();
        if (inputSlots.Count == 0)
            return;
        int cursorY = inputSlots[0].StackStartY;
        int gap = inputSlots[0].StackGap;
        foreach (var s in inputSlots)
        {
            bool f = ReferenceEquals(s, focusedInput);
            int targetH = f ? s.FocusedH : s.RestH;
            var targetSize = new Vector3(s.W, targetH, 0);
            var targetPos = new Position(s.X + s.W / 2f, cursorY + targetH / 2f, 0);
            float focusOpacity = f ? 1f : 0f;
            float restOpacity = f ? 0f : 1f;
            var logoScale = f ? new Vector3(1f, 1f, 1f) : new Vector3(0.92f, 0.92f, 1f);

            s.Card.BorderlineColor = f ? White : Fade(.12f);
            s.Card.BoxShadow = f
                ? new Shadow(60, new Color(0, 0, 0, .58f), new Vector2(0, 26), new Vector2(0, 0))
                : new Shadow(40, new Color(0, 0, 0, .38f), new Vector2(0, 16), new Vector2(0, 0));
            if (f)
                s.Card.RaiseToTop();

            if (animation != null)
            {
                animation.AnimateTo(s.Card, "Size", targetSize);
                animation.AnimateTo(s.Card, "Position", targetPos);
                if (s.FocusedLayer != null)
                    animation.AnimateTo(s.FocusedLayer, "Opacity", focusOpacity);
                if (s.RestLayer != null)
                    animation.AnimateTo(s.RestLayer, "Opacity", restOpacity);
                if (s.FocusedLogo != null)
                    animation.AnimateTo(s.FocusedLogo, "Scale", logoScale);
            }
            else
            {
                s.Card.Size = new Size(s.W, targetH, 0);
                s.Card.Position = targetPos;
                if (s.FocusedLayer != null)
                    s.FocusedLayer.Opacity = focusOpacity;
                if (s.RestLayer != null)
                    s.RestLayer.Opacity = restOpacity;
                if (s.FocusedLogo != null)
                    s.FocusedLogo.Scale = logoScale;
            }
            cursorY += targetH + gap;
        }
    }

    void ApplySlotStyle(Slot s, bool f, Animation animation)
    {
        if (s.BigInput)
            return;
        float scale = f ? (s.Circle ? 1.08f : s.Page == 2 ? 1.04f : s.Page == 1 ? 1.06f : 1.085f) : 1f;
        int lift = f ? (s.Page == 0 ? 10 : 4) : 0;
        var size = new Vector3(scale, scale, 1);
        var position = new Position(s.X + s.W / 2f, s.Y + s.H / 2f - lift, 0);
        float ring = f ? 1f : 0f;
        float glowOpacity = f ? 0.62f : 0f;

        s.Card.BoxShadow = f
            ? new Shadow(50, new Color(0, 0, 0, .72f), new Vector2(0, 20), new Vector2(0, 0))
            : new Shadow(30, new Color(0, 0, 0, .44f), new Vector2(0, 12), new Vector2(0, 0));

        Rotation tilt = f && s.Page == 0 && s.Row == 0 && !s.Circle
            ? new Rotation(new Radian(-0.045f), Vector3.XAxis)
            : new Rotation(new Radian(0f), Vector3.XAxis);

        if (animation != null)
        {
            animation.AnimateTo(s.Card, "Scale", size);
            animation.AnimateTo(s.Card, "Position", position);
            try { animation.AnimateTo(s.Card, "Orientation", tilt); } catch { }
            if (s.FocusRing != null)
                animation.AnimateTo(s.FocusRing, "Opacity", ring);
            if (s.Underglow != null)
                animation.AnimateTo(s.Underglow, "Opacity", glowOpacity);
        }
        else
        {
            s.Card.Scale = size;
            s.Card.Position = position;
            try { s.Card.Orientation = tilt; } catch { }
            if (s.FocusRing != null)
                s.FocusRing.Opacity = ring;
            if (s.Underglow != null)
                s.Underglow.Opacity = glowOpacity;
        }

        if (s.Label != null && s.Page != 2)
        {
            ApplyTypography(s.Label, f ? "Semibold" : "Medium");
            s.Label.TextColor = f ? White : Fade(.62f);
            var labelPos = new Position(s.Label.PositionX, s.LabelY + (f ? 3 : 0), 0);
            if (animation != null)
                animation.AnimateTo(s.Label, "Position", labelPos);
            else
                s.Label.Position = labelPos;
        }
    }

    // ---- Keys & Navigation ---------------------------------------------------
    static bool IsBack(string k) => k == "XF86Back" || k == "Back" || k == "Escape" || k == "XF86Exit";

    void OnKey(object sender, Window.KeyEventArgs e)
    {
        if (e.Key == null)
            return;
        string k = e.Key.KeyPressedName;
        if (e.Key.State == Key.StateType.Down)
        {
            if (k == "XF86Home") { Home("home_key"); return; }
            if (k == "XF86SysMenu" || k == "XF86More") { OpenSettings("settings_key"); return; }
        }
        if ((k == "Return" || k == "KP_Enter") && e.Key.State == Key.StateType.Up && suppressEnterRelease)
        {
            suppressEnterRelease = false;
            CancelHold();
            return;
        }
        if (optionsOpen)
        {
            if (e.Key.State == Key.StateType.Down)
                HandleOptionsKey(k);
            return;
        }
        if (movingFavorite)
        {
            if (e.Key.State == Key.StateType.Down)
                HandleMoveKey(k);
            return;
        }
        if (k == "Return" || k == "KP_Enter")
        {
            if (e.Key.State == Key.StateType.Down)
            {
                if (holdPending)
                    return;
                holdPending = true;
                holdHandled = false;
                holdTimer?.Start();
            }
            else if (e.Key.State == Key.StateType.Up)
            {
                bool handled = holdHandled;
                CancelHold();
                if (!handled)
                {
                    try
                    {
                        if (editing != "") { editing = ""; UpdateFocus(); }
                        else if (area == 0) EnterContent();
                        else Activate();
                    }
                    catch (Exception ex) { ShowError(ex.Message); SyncVisualAnimations(true); }
                }
            }
            return;
        }
        if (e.Key.State != Key.StateType.Down)
            return;
        CancelHold();
        long now = Environment.TickCount64;
        if (k == lastKey && now - lastKeyAt < RepeatGuardMs)
            return;
        lastKey = k;
        lastKeyAt = now;
        try
        {
            if (editing != "")
            {
                if (k == "Left" || k == "Right")
                {
                    int d = k == "Left" ? -1 : 1;
                    if (editing == "volume") ChangeVolume(d);
                    else ChangeBrightness(d);
                }
                else if (IsBack(k)) { editing = ""; UpdateFocus(); }
                return;
            }
            if (IsBack(k))
            {
                if (page != 0) Home("back_key");
                else SelectSource(lastSource);
                return;
            }
            if (area == 0)
            {
                if (k == "Left" || k == "Right")
                {
                    int next = page + (k == "Left" ? -1 : 1);
                    if (next >= 0 && next <= 2)
                    {
                        page = next;
                        area = 0;
                        selected = next == 1 ? 0 : -1;
                        if (next == 1)
                            libraryPage = 0;
                        BuildPage();
                    }
                }
                else if (k == "Down")
                    EnterContent();
                return;
            }
            if (page == 0) MoveHome(k);
            else if (page == 1) HandleLibraryKey(k);
            else MoveSettings(k);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    void EnterContent()
    {
        if (slots.Count == 0)
            return;
        area = 1;
        if (page == 0)
        {
            int topInput = slots.FindIndex(s => s.Row == -1 && s.Col == 0);
            selected = topInput >= 0 ? topInput : DefaultSelection();
        }
        else if (selected < 0 || selected >= slots.Count)
        {
            selected = 0;
        }
        UpdateFocus();
    }

    void MoveHome(string k)
    {
        if (slots.Count == 0)
            return;
        if (selected < 0 || selected >= slots.Count)
            selected = DefaultSelection();
        var current = slots[selected];
        if (k == "Left" || k == "Right")
        {
            if (current.Row != 0)
                return;
            int d = k == "Left" ? -1 : 1;
            var sameRow = slots.Where(s => s.Row == 0).OrderBy(s => s.Col).ToList();
            int pos = sameRow.IndexOf(current) + d;
            if (pos >= 0 && pos < sameRow.Count)
            {
                selected = slots.IndexOf(sameRow[pos]);
                UpdateFocus();
            }
            return;
        }
        var inputSlots = slots.Where(s => s.Row == -1).OrderBy(s => s.Col).ToList();
        if (k == "Up")
        {
            if (current.Row == 0)
            {
                if (inputSlots.Count > 0)
                {
                    // Enter the bottom-most stacked input bar right above Favoritter.
                    selected = slots.IndexOf(inputSlots[inputSlots.Count - 1]);
                }
                else
                    area = 0;
                UpdateFocus();
            }
            else if (current.Row == -1)
            {
                int pos = inputSlots.IndexOf(current);
                if (pos > 0)
                    selected = slots.IndexOf(inputSlots[pos - 1]);
                else
                    area = 0;
                UpdateFocus();
            }
        }
        else if (k == "Down")
        {
            if (current.Row == -1)
            {
                int pos = inputSlots.IndexOf(current);
                if (pos >= 0 && pos + 1 < inputSlots.Count)
                {
                    selected = slots.IndexOf(inputSlots[pos + 1]);
                    UpdateFocus();
                    return;
                }
                int targetRail = lastRailIndex >= 0 && lastRailIndex < slots.Count && slots[lastRailIndex].Row == 0
                    ? lastRailIndex
                    : slots.FindIndex(s => s.Row == 0);
                if (targetRail >= 0)
                {
                    selected = targetRail;
                    UpdateFocus();
                }
            }
        }
    }

    int FindNearestInRow(int targetRow, int desiredCol)
    {
        int best = selected, bestDist = int.MaxValue;
        for (int i = 0; i < slots.Count; i++)
        {
            if (slots[i].Row != targetRow)
                continue;
            int dist = Math.Abs(slots[i].Col - desiredCol);
            if (dist < bestDist) { bestDist = dist; best = i; }
        }
        return best;
    }

    void MoveSettings(string k)
    {
        if (slots.Count == 0)
            return;
        if (selected < 0 || selected >= slots.Count)
            selected = 0;
        var current = slots[selected];
        if (k == "Left" || k == "Right")
        {
            int target = slots.FindIndex(slot => slot.Row == current.Row && slot.Col == current.Col + (k == "Left" ? -1 : 1));
            if (target >= 0) { selected = target; UpdateFocus(); }
            return;
        }
        if (k == "Up")
        {
            if (current.Row == 0) { area = 0; UpdateFocus(); }
            else { selected = FindNearestInRow(current.Row - 1, current.Col); UpdateFocus(); }
        }
        else if (k == "Down")
        {
            int next = FindNearestInRow(current.Row + 1, current.Col);
            if (next != selected) { selected = next; UpdateFocus(); }
        }
    }

    void HandleLibraryKey(string key)
    {
        if (library.Count == 0)
        {
            if (key == "Up") { area = 0; UpdateFocus(); }
            return;
        }
        if (key != "Left" && key != "Right" && key != "Up" && key != "Down")
            return;
        int next = AppLibrary.Move(library.Count, libraryPage * AppLibrary.PageSize + selected, key);
        if (next < 0) { area = 0; UpdateFocus(); return; }
        int nextPage = next / AppLibrary.PageSize;
        selected = next % AppLibrary.PageSize;
        if (nextPage != libraryPage) { libraryPage = nextPage; BuildPage(); }
        else UpdateFocus();
    }

    void Activate()
    {
        if (selected < 0 || selected >= slots.Count)
            return;
        string a = slots[selected].Action;
        notice.Text = "";
        if (a.StartsWith("hdmi:")) { SelectSource(int.Parse(a.Substring(5), CultureInfo.InvariantCulture)); return; }
        if (a == "quick:volume") { OpenSettings("quick_volume", 0, "volume"); return; }
        if (a == "quick:brightness") { OpenSettings("quick_brightness", 1, "brightness"); return; }
        if (a.StartsWith("page:"))
        {
            int target = int.Parse(a.Substring(5), CultureInfo.InvariantCulture);
            if (target == 1) OpenApps("apps_tile");
            else if (target == 2) OpenSettings("settings_tile");
            else Home("home_tile");
            return;
        }
        if (a.StartsWith("app:")) { Launch(a.Substring(4)); return; }
        if (a == "controllers") { Launch("org.tizen.menu", "add-bluetooth-keyboard"); return; }
        if (a == "network") { Launch("org.tizen.menu", "networksettings"); return; }
        if (a == "volume" || a == "brightness")
        {
            RefreshSettings();
            if (a == "brightness" && !CanEdit(a)) { ShowError("Lysstyrke er ikke tilgjengelig for denne inngangen."); return; }
            editing = a;
            UpdateFocus();
            return;
        }
        if (a == "game-mode") { RefreshSettings(); SetSetting(a, SettingValue(a) == "1" ? "0" : "1"); return; }
        if (a == "sleeptimer")
        {
            RefreshSettings();
            int n;
            if (int.TryParse(SettingValue(a), out n))
                SetSetting(a, ((n + 1) % 5).ToString(CultureInfo.InvariantCulture));
            return;
        }
        if (a == "mute")
        {
            int n;
            int r = sound_manager_get_master_mute(out n);
            if (r == 0) r = sound_manager_set_master_mute(n == 1 ? 0 : 1);
            if (r != 0) ShowError("Bruk demp-knappen på fjernkontrollen.");
            RefreshSettings();
            UpdateFocus();
            WriteState("mute_changed");
        }
    }

    // ---- Native TV settings & launching --------------------------------------
    void RefreshSettings()
    {
        try { currentVolume = sound_manager_get_master_volume(out var v) == 0 ? v : -1; }
        catch { currentVolume = -1; }
        try { currentMute = sound_manager_get_master_mute(out var m) == 0 ? m : -1; }
        catch { currentMute = -1; }
        foreach (var id in new[] { "brightness", "game-mode", "sleeptimer" })
        {
            try
            {
                if (CSharpGetItemValue(id, out var name, out var value) && !string.IsNullOrEmpty(value))
                {
                    settingValues[id] = value;
                    settingNames[id] = name;
                }
                else
                {
                    settingValues.Remove(id);
                    settingNames.Remove(id);
                }
                settingEnabled[id] = CSharpGetItemEnable(id, out var enabled) && enabled;
            }
            catch
            {
                settingValues.Remove(id);
                settingNames.Remove(id);
                settingEnabled[id] = false;
            }
        }
        try
        {
            if (!CSharpGetItemMinMaxStepValue("brightness", out brightnessMin, out brightnessMax, out brightnessStep) || brightnessStep <= 0)
            {
                brightnessMin = 0; brightnessMax = 50; brightnessStep = 1;
            }
        }
        catch { }
    }

    string SettingValue(string id) => settingValues.TryGetValue(id, out var v) ? v : "";
    string SettingName(string id) => settingNames.TryGetValue(id, out var v) ? v : "Utilgjengelig";
    bool CanEdit(string id) => settingEnabled.TryGetValue(id, out var enabled) && enabled && settingValues.ContainsKey(id);

    void SetSetting(string id, string value)
    {
        if (!CanEdit(id)) { ShowError("Innstillingen er ikke tilgjengelig for denne inngangen."); return; }
        bool ok = false;
        try { ok = CSharpSetItemValue(id, value); } catch { }
        RefreshSettings();
        UpdateFocus();
        bool verified = ok && SettingValue(id) == value;
        if (!verified) ShowError("TV-en kunne ikke bruke innstillingen. Prøv Avansert.");
        WriteState("setting:" + id + ":" + value + ":" + verified);
    }

    void ChangeBrightness(int delta)
    {
        double n;
        if (double.TryParse(SettingValue("brightness"), NumberStyles.Float, CultureInfo.InvariantCulture, out n))
            SetSetting("brightness", Math.Max(brightnessMin, Math.Min(brightnessMax, n + delta * brightnessStep)).ToString(CultureInfo.InvariantCulture));
    }

    void ChangeVolume(int delta)
    {
        int n;
        int r = sound_manager_get_master_volume(out n);
        if (r == 0) r = sound_manager_set_master_volume(Math.Max(0, Math.Min(100, n + delta)));
        if (r != 0) ShowError("Bruk volumknappene på fjernkontrollen.");
        RefreshSettings();
        UpdateFocus();
        WriteState("volume_changed");
    }

    void SelectSource(int source)
    {
        if (!data.Sources.Any(item => item.Id == source))
        {
            ShowError("Ingen tilgjengelig HDMI-inngang. Velg en inngang på Hjem.");
            return;
        }
        StopAmbientGateTimer();
        ambient?.SetActive(false);
        int r = connect_source(source);
        if (r < 0)
        {
            ShowError("Kunne ikke bytte inngang. Sjekk tilkoblingen under Avansert.");
            WriteState("source_failed:" + r);
            SyncVisualAnimations(true);
            return;
        }
        lastSource = source;
        if (Launch("org.tizen.tv-viewer"))
        {
            data.RecordLaunch("hdmi:" + source);
            dataVersion++;
            ambient?.SetActive(false);
        }
    }

    bool Launch(string id, string menuItem = null)
    {
        StopAmbientGateTimer();
        ambient?.SetActive(false);
        IntPtr c;
        int r = app_control_create(out c);
        if (r != 0)
        {
            ShowError("Kunne ikke åpne appen.");
            SyncVisualAnimations(true);
            return false;
        }
        watcher?.BeforeExternalLaunch(id);
        try
        {
            r = app_control_set_app_id(c, id);
            if (r == 0) r = app_control_set_operation(c, "http://tizen.org/appcontrol/operation/default");
            if (r == 0 && id == "org.tizen.menu")
            {
                if (menuItem != null)
                {
                    r = app_control_add_extra_data(c, "menuitem", menuItem);
                    if (r == 0) r = app_control_add_extra_data(c, "launchoption", "pressed");
                }
                if (r == 0) r = app_control_add_extra_data(c, "__K_EX_FORCE_BOOST", "enable");
                if (r == 0) r = app_control_add_extra_data(c, "__K_SPLASH_SCREEN", "LA_UI_VR_TRANSPARENT");
            }
            if (r == 0) r = app_control_send_launch_request(c, IntPtr.Zero, IntPtr.Zero);
            WriteState("launch:" + id + (menuItem == null ? "" : ":" + menuItem) + ":" + r);
            if (r != 0)
            {
                ShowError("Kunne ikke åpne denne siden. Prøv Avansert.");
                SyncVisualAnimations(true);
            }
            else if (library.Any(app => app.Id == id))
            {
                data.RecordLaunch("app:" + id);
                dataVersion++;
            }
            watcher?.ExternalLaunchCompleted(id, r == 0);
            return r == 0;
        }
        finally { app_control_destroy(c); }
    }

    void ShowError(string text)
    {
        if (notice != null) notice.Text = text;
    }

    // ---- State, startup setup and optional private QA ------------------------
    void WriteState(string activity, bool defer = false)
    {
        if (defer)
        {
            pendingState = activity;
            if (stateTimer == null)
            {
                stateTimer = new Tizen.NUI.Timer(StateCoalesceMs);
                stateTimer.Tick += (s, e) => { FlushState(); return false; };
            }
            if (!stateTimer.IsRunning())
                stateTimer.Start();
            return;
        }
        pendingState = null;
        stateTimer?.Stop();
        WriteStateFile(activity);
    }

    void FlushState()
    {
        var activity = pendingState;
        pendingState = null;
        stateTimer?.Stop();
        if (activity != null)
            WriteStateFile(activity);
    }

    void WriteStateFile(string activity)
    {
        try
        {
            File.WriteAllText(StateFile,
                DateTime.UtcNow.ToString("o") +
                "\npage=" + page +
                "\nselected=" + selected +
                "\narea=" + area +
                "\nactivity=" + activity +
                "\nkey=" + lastKey +
                "\nfont_loaded=" + fontLoaded +
                "\noutfit_loaded=" + outfitLoaded +
                "\nstyle=m3-expressive-editorial-3.3" +
                "\nbuild_ms=" + buildMilliseconds +
                "\nlibrary_page=" + libraryPage +
                "\nlibrary_count=" + library.Count +
                "\nlibrary_error=" + libraryError +
                "\nselected_name=" + (selected >= 0 && selected < slots.Count ? slots[selected].Name : "") +
                "\nartwork_cached=" + artworkCache.Count +
                "\nartwork_ready=" + ArtworkReadyCount() +
                "\nartwork_pending=" + ArtworkPending() +
                "\nartwork_views_created=" + artworkViewsCreated +
                "\npage_artwork_cold=" + pageArtworkCold +
                "\nprocess_id=" + ProcessId +
                "\nediting=" + editing +
                "\nvolume=" + currentVolume +
                "\nmute=" + currentMute +
                "\nbrightness=" + SettingValue("brightness") +
                "\ngame-mode=" + SettingValue("game-mode") +
                "\nsleeptimer=" + SettingValue("sleeptimer") +
                "\ndata_error=" + StateValue(data?.LastError) +
                "\nsources=" + StateValue(data == null ? "" : string.Join("|", data.Sources.Select(source => source.Action + ":" + source.Name + ":" + (source.Connected ? "connected" : "idle")))) +
                "\nfavorites=" + StateValue(data == null ? "" : string.Join("|", data.PinnedAppKeys.Take(12))) +
                "\nweather=" + StateValue(data?.WeatherText) +
                "\nweather_icon=" + StateValue(data?.WeatherIconKey) +
                "\nambient=" + StateValue(ambientStatus) + "\n");
        }
        catch { }
    }

    void StartStartupSetup()
    {
        if (!NativeDiagnostics.StartupConfigurationRequested)
            return;
        startupSetupTimer = new Tizen.NUI.Timer(1000);
        startupSetupTimer.Tick += (sender, args) =>
        {
            if (startupSetupStarted) return false;
            startupSetupAttempts++;
            if (data == null || !fontLoaded || data.LastAppResult != 0 || data.Apps.Count == 0 || data.Sources.Count == 0 || slots.Count == 0)
            {
                if (startupSetupAttempts < 8) { _ = RefreshDataAsync(); return true; }
                startupSetupStarted = true;
                _ = NativeDiagnostics.SendStartupAsync(new { status = "refused_unhealthy_ui_data", font_loaded = fontLoaded, apps = data?.Apps.Count, sources = data?.Sources.Count, app_result = data?.LastAppResult });
                return false;
            }
            startupSetupStarted = true;
            string ownId = Tizen.Applications.Application.Current.ApplicationInfo.ApplicationId, ownData = Tizen.Applications.Application.Current.DirectoryInfo.Data;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var setup = await NativeStartup.ConfigureAsync(ownId, ownData);
                await NativeDiagnostics.SendStartupAsync(setup);
            });
            return false;
        };
        startupSetupTimer.Start();
    }

    void StartPrivateQa()
    {
        if (!NativeDiagnostics.CaptureRequested)
            return;
        qaPage = 0;
        qaWaitStarted = Environment.TickCount64;
        qaTimer = new Tizen.NUI.Timer(500);
        qaTimer.Tick += (sender, args) => PrivateQaTick();
        qaTimer.Start();
    }

    bool PrivateQaTick()
    {
        if (!resumed)
            return true;
        if (qaCapture != null)
        {
            if (qaCaptureFinished)
            {
                qaCapture.Dispose();
                qaCapture = null;
                return AdvancePrivateQa();
            }
            if (Environment.TickCount64 - qaWaitStarted > 12000)
            {
                qaCapture.Dispose();
                qaCapture = null;
                _ = NativeDiagnostics.SendCaptureAsync(QaName(), null, "Scene capture timed out.");
                return AdvancePrivateQa();
            }
            return true;
        }
        if (Environment.TickCount64 - qaWaitStarted < 2500)
            return true;
        if (ArtworkPending().Length > 0 && Environment.TickCount64 - qaWaitStarted < 12000)
            return true;
        qaCaptureFinished = false;
        qaWaitStarted = Environment.TickCount64;
        string name = QaName();
        try
        {
            qaCapture = BetterTizen.Diagnostics.OwnWindowCapture.Start(Window.Default, Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "diagnostics", name), (png, error) =>
            {
                qaCaptureFinished = true;
                _ = NativeDiagnostics.SendCaptureAsync(name, png, error);
            });
        }
        catch (Exception error)
        {
            _ = NativeDiagnostics.SendCaptureAsync(name, null, error.GetType().Name + ": " + error.Message);
            return AdvancePrivateQa();
        }
        return true;
    }

    string QaName() => qaPage == 0 ? "home.png" : qaPage == 1 ? "apps.png" : "settings.png";

    bool AdvancePrivateQa()
    {
        qaPage++;
        if (qaPage > (NativeDiagnostics.CaptureAllPages ? 2 : 0))
        {
            if (page != 0)
                Home("private_qa_complete");
            else
                WriteState("private_qa_complete");
            qaTimer.Stop();
            FlushState();
            _ = NativeDiagnostics.SendAsync("qa_complete", File.Exists(StateFile) ? File.ReadAllText(StateFile) : "");
            return false;
        }
        page = qaPage;
        area = 1;
        selected = -1;
        BuildPage();
        WriteState("private_qa_page:" + qaPage);
        qaWaitStarted = Environment.TickCount64;
        return true;
    }

    static Color HexColor(string hex) => MaterialExpressive.ParseHex(hex);
    string StateValue(string value)
    {
        value = (value ?? "").Replace("\r", " ").Replace("\n", " ").Replace(LocalData, "[preferences]").Replace(Root, "[resources]");
        return value.Length > 600 ? value.Substring(0, 600) : value;
    }

    public static void Main(string[] args)
    {
        try
        {
            using (var app = new QuietHome())
                app.Run(args);
        }
        catch (Exception error)
        {
            NativeDiagnostics.SendAsync("fatal", error.ToString()).GetAwaiter().GetResult();
            throw;
        }
    }
}
