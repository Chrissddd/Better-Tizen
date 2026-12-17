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
        public View Card, FocusRing, Underglow, Bar, Thumb, StatusDot, Cta, Emblem, Shimmer;
        public ImageView CtaIcon;
        public TextLabel Label, Value, CtaLabel;
        public string Name, Action, Description;
        public RuntimeCard Entry;
        public MaterialPalette Palette;
        public bool Source, Connected, Circle, BigInput;
        public float BaseTiltY;
        public int Row, Col, X, Y, W, H, Page, LabelY;
    }

    sealed class PageView
    {
        public int Key, Page, Version, Source;
        public View Root, AuraHost, AuraA, AuraB, RailContainer, TabIndicator;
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
        public TextLabel Clock, DateLine, WeatherTemp, WeatherCity, Notice, Detail, FooterRight;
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
    Animation focusAnimation, railAnimation, auraFadeAnimation, shimmerAnimation, tabSlideAnimation, entranceAnimation, dialogAnimation;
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

    // ---- Design tokens (Quiet Home 3.2 — Google Material 3 Expressive Glass) --
    static readonly Color Bg = new Color(0.024f, 0.035f, 0.071f, 1f);
    static readonly Color BgTop = new Color(0.063f, 0.090f, 0.169f, 1f);
    static readonly Color GlassPill = new Color(0.078f, 0.110f, 0.188f, 0.44f);
    static readonly Color GlassDock = new Color(0.071f, 0.098f, 0.173f, 0.38f);
    static readonly Color GlassTile = new Color(0.078f, 0.110f, 0.188f, 0.48f);
    static readonly Color GlassTileFocus = new Color(0.118f, 0.173f, 0.306f, 0.68f);
    static readonly Color GlassTileEdit = new Color(0.145f, 0.216f, 0.384f, 0.78f);
    static readonly Color GoogleBlueContainer = new Color(0.827f, 0.890f, 0.992f, 1f); // #D3E3FD
    static readonly Color GoogleBlueTint = new Color(0.659f, 0.780f, 0.980f, 1f);      // #A8C7FA
    static readonly Color GoogleOnContainer = new Color(0.016f, 0.118f, 0.286f, 1f);   // #041E49
    static readonly Color GoogleSubTint = new Color(0.827f, 0.890f, 0.992f, 0.76f);
    static readonly Color GoogleMutedTint = new Color(0.827f, 0.890f, 0.992f, 0.58f);
    static readonly Color GoogleMintBg = new Color(0.769f, 0.933f, 0.816f, 0.18f);
    static readonly Color GoogleMintText = new Color(0.769f, 0.933f, 0.816f, 1f);
    static readonly Color GoogleMintDot = new Color(0.427f, 0.835f, 0.549f, 1f);
    static readonly Color InkDark = new Color(0.016f, 0.118f, 0.286f, 1f);
    static readonly Color White = new Color(1f, 1f, 1f, 1f);
    static readonly Color Clear = new Color(0f, 0f, 0f, 0f);
    static readonly Color ConnectedGreen = new Color(0.427f, 0.835f, 0.549f, 1f);
    static readonly Color EditAccent = new Color(0.659f, 0.780f, 0.980f, 1f);
    static readonly Color Alert = new Color(0.988f, 0.647f, 0.647f, 1f);
    static Color Fade(float alpha) => new Color(1f, 1f, 1f, alpha);

    // Home Prism Glass Stage geometry (1920x1080, 84px margin)
    const int Margin = 84;
    const int InputHeaderY = 144, InputBarW = 900;
    const int RailHeaderY = 636, DockTopY = 682, DockH = 216, DockRadius = 46, DockPadX = 28, DockPadTop = 24;
    const int RailCardW = 232, RailCardH = 136, RailGap = 22, RailRadius = 30;
    const int CircleSize = 136;
    const int GridCardW = 320, GridCardH = 180, GridPitchX = 352, GridTop = 224, GridPitchY = 250, GridRadius = 26;
    const int TileW = 408, TileH = 296, TilePitchX = 440, TilePitchY = 328, TileTop = 230, TileRadius = 36, BarWidth = 352;
    static readonly int[] NavTabWidths = { 134, 142, 200 };

    const int FocusSpringMs = 360, RailScrollMs = 260, AuraFadeMs = 420, ShimmerMs = 540, TabSlideMs = 280, EntranceMs = 260, RepeatGuardMs = 50, StateCoalesceMs = 300;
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
        SetText(dateLine, ShortDateText(now));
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
        SetText(view.WeatherCity, data.WeatherCity);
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
        {
            AnimateTabSlide(shown, fromPage, page);
            PlayEntranceCascade(shown);
        }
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

    View CardView(int x, int y, int w, int h, int radius, Color color, View parent = null, bool glass = false, float blurRadius = 34f)
    {
        var card = new View
        {
            Position = new Position(x + w / 2f, y + h / 2f, 0),
            Size2D = new Size2D(w, h),
            PivotPoint = new Position(.5f, .5f, .5f),
            PositionUsesPivotPoint = true,
            BackgroundColor = color,
            CornerRadius = new Vector4(radius, radius, radius, radius),
            BorderlineWidth = 1.5f,
            BorderlineColor = Fade(.22f),
            BorderlineOffset = -1,
            BoxShadow = new Shadow(34, new Color(0, 0, 0, .48f), new Vector2(0, 14), new Vector2(0, 0))
        };
        if (glass)
            MaterialExpressive.TryApplyGlassBlur(card, blurRadius);
        if (parent == null)
            Add(card);
        else
            parent.Add(card);
        return card;
    }

    // Layered optical glass specular reflection + clipped light-shimmer sweep view.
    View AddOpticalGlassSheen(View card, int w, int h, int radius, bool withShimmer = false)
    {
        var clip = new View
        {
            Size2D = new Size2D(w, h),
            CornerRadius = new Vector4(radius, radius, radius, radius),
            ClippingMode = ClippingModeType.ClipChildren
        };
        clip.Add(new View
        {
            Size2D = new Size2D(w, h),
            CornerRadius = new Vector4(radius, radius, radius, radius),
            Background = LinearGradientMap(
                false,
                new[] { 0f, .36f, .64f, 1f },
                new[] { new Color(1, 1, 1, .21f), new Color(1, 1, 1, .05f), Clear, new Color(1, 1, 1, .07f) })
        });
        View shimmer = null;
        if (withShimmer)
        {
            int sw = Math.Max(140, w / 4);
            shimmer = new View
            {
                Position2D = new Position2D(-sw - 40, 0),
                Size2D = new Size2D(sw, h),
                Opacity = 0,
                Background = LinearGradientMap(
                    true,
                    new[] { 0f, .48f, 1f },
                    new[] { Clear, new Color(0.88f, 0.94f, 1f, .24f), Clear })
            };
            clip.Add(shimmer);
        }
        card.Add(clip);
        return shimmer;
    }

    View AddRing(View card, int w, int h, float radius, int offset = 8, float width = 3.5f)
    {
        float r = radius + offset;
        var ring = new View
        {
            Position2D = new Position2D(-offset, -offset),
            Size2D = new Size2D(w + offset * 2, h + offset * 2),
            BackgroundColor = Clear,
            CornerRadius = new Vector4(r, r, r, r),
            BorderlineWidth = width,
            BorderlineColor = GoogleBlueContainer,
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

    static int NavTabX(int index)
    {
        int x = 7;
        for (int i = 0; i < index; i++)
            x += NavTabWidths[i] + 6;
        return x;
    }

    // ---- Shared Google Material 3 Expressive Floating Glass Top Bar ----------
    void BuildTopExpressiveChrome()
    {
        var view = building;
        // Left: Floating frosted-glass Material 3 navigation capsule with icons + sliding active pill
        int navTotalW = NavTabWidths.Sum() + 12 + 14;
        var navCapsule = Panel(Margin, 44, navTotalW, 68, GlassPill, 34);
        navCapsule.BorderlineWidth = 1.5f;
        navCapsule.BorderlineColor = Fade(.24f);
        navCapsule.BorderlineOffset = -1;
        navCapsule.BoxShadow = new Shadow(30, new Color(0, 0, 0, .42f), new Vector2(0, 12), new Vector2(0, 0));
        MaterialExpressive.TryApplyGlassBlur(navCapsule, 36f);
        AddOpticalGlassSheen(navCapsule, navTotalW, 68, 34);

        var indicator = new View
        {
            Position2D = new Position2D(NavTabX(page), 7),
            Size2D = new Size2D(NavTabWidths[page], 54),
            BackgroundColor = GoogleBlueContainer,
            CornerRadius = new Vector4(27, 27, 27, 27),
            BoxShadow = new Shadow(16, new Color(0.659f, 0.780f, 0.980f, 0.34f), new Vector2(0, 4), new Vector2(0, 0))
        };
        navCapsule.Add(indicator);
        view.TabIndicator = indicator;

        string[] nav = { "Hjem", "Apper", "Innstillinger" };
        string[] navIcons = { "home", "apps", "tune" };
        int[] iconOffsets = { 24, 24, 20 };
        var pageTabs = new TextLabel[3];
        for (int i = 0; i < 3; i++)
        {
            bool active = i == page;
            int tx = NavTabX(i);
            var ic = MaterialIcon(navIcons[i], tx + iconOffsets[i], 23, 22, active ? GoogleOnContainer : Fade(.80f));
            navCapsule.Add(ic);
            var tab = Label(nav[i], tx + iconOffsets[i] + 28, 7, NavTabWidths[i] - iconOffsets[i] - 32, 54, 20, active ? GoogleOnContainer : Fade(.80f), "Semibold");
            navCapsule.Add(tab);
            pageTabs[i] = tab;
        }
        view.Tabs = pageTabs;

        // Right-1: Ultra-Glassy Animated Meteocons Lottie Weather Pill
        int clkW = 272, clkX = 1920 - Margin - clkW;
        int wPillW = 256, wPillX = clkX - 16 - wPillW;
        var wPill = Panel(wPillX, 44, wPillW, 68, GlassPill, 34);
        wPill.BorderlineWidth = 1.5f;
        wPill.BorderlineColor = Fade(.24f);
        wPill.BorderlineOffset = -1;
        wPill.BoxShadow = new Shadow(30, new Color(0, 0, 0, .42f), new Vector2(0, 12), new Vector2(0, 0));
        MaterialExpressive.TryApplyGlassBlur(wPill, 36f);
        AddOpticalGlassSheen(wPill, wPillW, 68, 34);
        view.WeatherPill = wPill;

        try
        {
            var lottie = new LottieAnimationView
            {
                Position2D = new Position2D(14, 12),
                Size2D = new Size2D(44, 44),
                LoopCount = -1
            };
            wPill.Add(lottie);
            view.WeatherLottie = lottie;
        }
        catch { }

        view.WeatherTemp = Label("", 68, 11, wPillW - 84, 26, 20, White, "Semibold");
        view.WeatherCity = Label("Oslo", 68, 37, wPillW - 84, 20, 15, GoogleSubTint, "Medium");
        wPill.Add(view.WeatherTemp);
        wPill.Add(view.WeatherCity);

        // Right-2: Ultra-Glassy Pixel Expressive Clock & Date Pill
        var clkPill = Panel(clkX, 44, clkW, 68, GlassPill, 34);
        clkPill.BorderlineWidth = 1.5f;
        clkPill.BorderlineColor = Fade(.24f);
        clkPill.BorderlineOffset = -1;
        clkPill.BoxShadow = new Shadow(30, new Color(0, 0, 0, .42f), new Vector2(0, 12), new Vector2(0, 0));
        MaterialExpressive.TryApplyGlassBlur(clkPill, 36f);
        AddOpticalGlassSheen(clkPill, clkW, 68, 34);

        var now = DateTime.Now;
        view.DateLine = Label(ShortDateText(now), 24, 0, 124, 68, 18, GoogleSubTint, "Medium");
        view.Clock = Label(now.ToString("HH:mm", CultureInfo.InvariantCulture), 144, 0, 108, 68, 32, White, "Display");
        view.Clock.HorizontalAlignment = HorizontalAlignment.End;
        clkPill.Add(view.DateLine);
        clkPill.Add(view.Clock);

        // Footer notice / hints
        view.Notice = Text("", Margin, 982, 1752, 28, 19, Alert, "Semibold");
        view.Detail = Text("", Margin, 1020, 1080, 32, 18, GoogleMutedTint, "Medium");
        string hint = page == 0
            ? "OK åpner · Hold OK for favoritter · Tilbake: " + SourceName("hdmi:" + lastSource)
            : page == 2
                ? "OK justerer · Tilbake til Hjem"
                : AppLibrary.PageCount(library.Count) <= 1
                    ? "OK åpner · Hold OK for favoritter · Tilbake til Hjem"
                    : libraryPage + 1 < AppLibrary.PageCount(library.Count)
                        ? "Ned for flere apper · Tilbake til Hjem"
                        : "Opp for forrige side · Tilbake til Hjem";
        view.FooterRight = Text(hint, 1920 - Margin - 660, 1020, 660, 32, 18, GoogleMutedTint, "Medium");
        view.FooterRight.HorizontalAlignment = HorizontalAlignment.End;
    }

    // ---- Home (3.2 — Google Material 3 Expressive Glass Bars + Floating Dock) -
    // Stacked horizontal translucent glass bars hold ONLY HDMI inputs.
    // Bottom floating frosted-glass dock holds ONLY user-pinned favorite apps + All Apps.
    void BuildHome()
    {
        var view = building;
        // 1. Deep midnight canvas + full-screen Snoopy living backdrop (OS-foreground-locked).
        Add(new View { Size2D = new Size2D(1920, 1080), Background = LinearGradientMap(false, new[] { 0f, 1f }, new[] { BgTop, Bg }) });
        var wallpaper = Add(new View { Size2D = new Size2D(1920, 1080) });
        ambient.Attach(wallpaper);
        ambientHost = view;

        // 2. Dual Cross-Fading Material You Dynamic Aurora + gentle breathing pulse.
        var auraHost = Add(new View { Size2D = new Size2D(1920, 1080), Opacity = 0.92f });
        view.AuraHost = auraHost;
        view.AuraA = new View { Size2D = new Size2D(1920, 1080), Opacity = 1f };
        view.AuraB = new View { Size2D = new Size2D(1920, 1080), Opacity = 0f };
        auraHost.Add(view.AuraA);
        auraHost.Add(view.AuraB);
        view.AuraBreathAnim = CreateAuraBreathAnimation(auraHost);

        // 3. Hardware 3D glTF 2.0 PBR Glass Prism (full-scale sculpture without Snoopy;
        //    refined floating 3D crystal accent at top-right beneath the clock with Snoopy).
        string glbPath = Root + "models/m3-prism.glb";
        if (!ambient.HasMedia)
        {
            view.Prism3D = new Scene3DPrism(glbPath, 1040, 120, 740, 560);
            if (view.Prism3D.View != null)
                building.Root.Add(view.Prism3D.View);
        }
        else
        {
            view.Prism3D = new Scene3DPrism(glbPath, 1920 - Margin - 144, 134, 144, 144);
            if (view.Prism3D.View != null)
                building.Root.Add(view.Prism3D.View);
        }

        // 4. Lighter optical scrims so Snoopy glows richly through the frosted glass layers!
        Scrim(0, 0, 1920, 180, false, new[] { 0f, 1f }, new[] { .46f, 0f });
        Scrim(0, 0, 1080, 1080, true, new[] { 0f, .54f, 1f }, new[] { .52f, .18f, 0f });
        Scrim(0, 580, 1920, 500, false, new[] { 0f, .44f, 1f }, new[] { 0f, .58f, .92f });

        // 5. Upper-Left Stage: Stacked Wide Frosted-Glass HDMI Input Bars (Row = -1)
        Text("Innganger", Margin + 10, InputHeaderY, 420, 32, 21, new Color(0.827f, 0.890f, 0.992f, 0.88f), "Semibold");
        var inputs = BuildHomeInputItems();
        if (inputs.Count == 0)
        {
            var emptyBar = CardView(Margin, 196, 620, 152, 42, GlassPill, glass: true, blurRadius: 38f);
            AddOpticalGlassSheen(emptyBar, 620, 152, 42);
            emptyBar.Add(MaterialIcon("settings_input_hdmi", 32, 54, 42, GoogleBlueContainer));
            emptyBar.Add(Label("Ingen HDMI-innganger funnet", 96, 38, 490, 38, 28, White, "Semibold"));
            emptyBar.Add(Label("Koble til en enhet eller sjekk Innstillinger.", 96, 80, 490, 30, 18, GoogleSubTint, "Medium"));
        }
        else
        {
            int count = Math.Min(inputs.Count, 4);
            int barH = count == 1 ? 192 : count == 2 ? 160 : count == 3 ? 128 : 98;
            int startY = count == 1 ? 236 : count == 2 ? 196 : count == 3 ? 186 : 182;
            int gap = count == 1 ? 0 : count == 2 ? 30 : count == 3 ? 22 : 16;
            int radius = count == 1 ? 48 : count == 2 ? 44 : count == 3 ? 38 : 32;
            for (int i = 0; i < count; i++)
                BuildInputGlassBar(inputs[i], i, Margin, startY + i * (barH + gap), InputBarW, barH, radius, count);
            if (view.StatusPulses.Count > 0)
                view.PulseAnim = CreateStatusPulseAnimation(view.StatusPulses);
        }

        // 6. Bottom Floating Frosted-Glass Google Dock: Strictly Pinned Favorites + All Apps (Row = 0)
        Text("Favoritter", Margin + 10, RailHeaderY, 420, 32, 21, new Color(0.827f, 0.890f, 0.992f, 0.88f), "Semibold");

        int viewportTop = DockTopY - 26;
        var railViewport = Add(new View { Position2D = new Position2D(0, viewportTop), Size2D = new Size2D(1920, DockH + 74) });
        var railContainer = new View { Position2D = new Position2D(0, 0), Size2D = new Size2D(5200, DockH + 74) };
        railViewport.Add(railContainer);
        view.RailContainer = railContainer;

        var items = BuildHomeFavoriteItems();
        int pinnedCount = items.Count(item => !item.AllApps);
        int contentWidth = pinnedCount * (RailCardW + RailGap) + CircleSize;
        if (pinnedCount == 0)
            contentWidth = CircleSize + 680;
        int dockW = DockPadX * 2 + contentWidth;

        // Floating frosted-glass Google Material 3 Dock shelf cradling favorites + All Apps
        var dockShelf = new View
        {
            Position2D = new Position2D(Margin, 26),
            Size2D = new Size2D(dockW, DockH),
            BackgroundColor = GlassDock,
            CornerRadius = new Vector4(DockRadius, DockRadius, DockRadius, DockRadius),
            BorderlineWidth = 1.5f,
            BorderlineColor = Fade(.24f),
            BorderlineOffset = -1,
            BoxShadow = new Shadow(38, new Color(0, 0, 0, .46f), new Vector2(0, 16), new Vector2(0, 0))
        };
        MaterialExpressive.TryApplyGlassBlur(dockShelf, 36f);
        AddOpticalGlassSheen(dockShelf, dockW, DockH, DockRadius);
        railContainer.Add(dockShelf);

        int cursorX = Margin + DockPadX;
        int localY = 26 + DockPadTop;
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
                Position2D = new Position2D(cursorX + 16, localY + h - 18),
                Size2D = new Size2D(w - 32, 26),
                BackgroundColor = palette.FocusGlow,
                CornerRadius = new Vector4(13, 13, 13, 13),
                Opacity = 0
            };
            railContainer.Add(underglow);

            Color bg = isCircle ? new Color(0.827f, 0.890f, 0.992f, 0.14f) : entry.App != null ? HexColor(entry.App.Background) : GlassTile;
            var card = CardView(cursorX, localY, w, h, r, bg, railContainer, glass: isCircle, blurRadius: 28f);
            if (isCircle)
                card.BorderlineColor = new Color(0.827f, 0.890f, 0.992f, 0.34f);

            if (isCircle)
            {
                card.Add(MaterialIcon("apps", w / 2 - 17, 34, 34, GoogleBlueContainer));
                var cntLbl = Label(entry.Name, 8, 78, w - 16, 26, 16, GoogleBlueContainer, "Semibold");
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

            var shimmer = AddOpticalGlassSheen(card, w, h, r, withShimmer: true);
            var ring = AddRing(card, w, h, r, 8, 3.5f);
            int labelY = localY + h + 14;
            var lbl = Label(isCircle ? "Alle apper" : entry.Name, cursorX - 8, labelY, w + 16, 26, 18, isCircle ? GoogleSubTint : Fade(.78f), "Medium");
            lbl.HorizontalAlignment = HorizontalAlignment.Center;
            railContainer.Add(lbl);

            building.Slots.Add(new Slot
            {
                Card = card,
                FocusRing = ring,
                Underglow = underglow,
                Shimmer = shimmer,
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
            int hintX = cursorX + 18;
            railContainer.Add(Label("Ingen favoritter valgt ennå", hintX, localY + 34, 620, 34, 22, White, "Semibold"));
            railContainer.Add(Label("Åpne Alle apper og hold OK på en app for å feste den her.", hintX, localY + 72, 640, 28, 17, GoogleSubTint, "Medium"));
        }
    }

    void BuildInputGlassBar(RuntimeCard entry, int col, int x, int y, int w, int h, int radius, int count)
    {
        var palette = MaterialExpressive.FromBrand(entry.Action, entry.Name, entry.App?.Background);
        float baseTiltY = 0.042f;

        // Ambient colored underglow behind glass bar (smoothly fades in on focus)
        var underglow = Add(new View
        {
            Position2D = new Position2D(x + 36, y + h - 26),
            Size2D = new Size2D(w - 72, 34),
            BackgroundColor = palette.FocusGlow,
            CornerRadius = new Vector4(17, 17, 17, 17),
            Opacity = 0
        });

        var card = CardView(x, y, w, h, radius, palette.GlassSurface, glass: true, blurRadius: 38f);
        card.BorderlineWidth = 1.5f;
        card.BorderlineColor = Fade(.24f);
        card.BoxShadow = new Shadow(46, new Color(0, 0, 0, .52f), new Vector2(-6, 18), new Vector2(0, 0));
        try { card.Orientation = new Rotation(new Radian(baseTiltY), Vector3.YAxis); } catch { }

        // Horizontal brand glass refraction wash inside bar
        card.Add(new View
        {
            Size2D = new Size2D(w, h),
            CornerRadius = new Vector4(radius, radius, radius, radius),
            Background = LinearGradientMap(
                true,
                new[] { 0f, .50f, 1f },
                new[] { palette.GlassRefract, new Color(1, 1, 1, .04f), Clear })
        });
        var shimmer = AddOpticalGlassSheen(card, w, h, radius, withShimmer: true);

        // Left: Frosted brand emblem squircle tile (pops subtly with spring on focus!)
        int embH = Math.Min(112, h - 26);
        int embW = count >= 4 ? 94 : 128;
        int embR = count >= 4 ? 22 : 28;
        int embX = 22, embY = (h - embH) / 2;
        bool isPs5 = entry.App != null && entry.App.Asset == "brands/playstation5.svg";
        var emblem = new View
        {
            Position = new Position(embX + embW / 2f, embY + embH / 2f, 0),
            Size2D = new Size2D(embW, embH),
            PivotPoint = new Position(.5f, .5f, .5f),
            PositionUsesPivotPoint = true,
            BackgroundColor = isPs5 ? new Color(0.161f, 0.251f, 0.722f, 0.86f) : new Color(0.071f, 0.086f, 0.133f, 0.68f),
            CornerRadius = new Vector4(embR, embR, embR, embR),
            BorderlineWidth = 1.5f,
            BorderlineColor = Fade(.26f),
            BorderlineOffset = -1,
            BoxShadow = new Shadow(22, new Color(0, 0, 0, .36f), new Vector2(0, 8), new Vector2(0, 0))
        };
        AddOpticalGlassSheen(emblem, embW, embH, embR);
        AddBarBrandArtwork(emblem, entry, embW, embH);
        card.Add(emblem);

        // Middle: Google Material 3 Tonal Chips (HDMI X + Connected Pulse) + Bold Title + Subtitle
        int metaX = embX + embW + 24;
        string lowerName = (entry.Name ?? "").ToLowerInvariant();
        string iconName = lowerName.Contains("playstation") || lowerName.Contains("ps5") || lowerName.Contains("switch") || lowerName.Contains("xbox")
            ? "sports_esports"
            : "settings_input_hdmi";

        int chipY = count >= 4 ? 14 : count == 3 ? 16 : 24;
        int chipH = count >= 4 ? 26 : 30;
        var hdmiChip = new View
        {
            Position2D = new Position2D(metaX, chipY),
            Size2D = new Size2D(94, chipH),
            BackgroundColor = new Color(0.827f, 0.890f, 0.992f, 0.18f),
            CornerRadius = new Vector4(chipH / 2, chipH / 2, chipH / 2, chipH / 2),
            BorderlineWidth = 1,
            BorderlineColor = new Color(0.827f, 0.890f, 0.992f, 0.28f),
            BorderlineOffset = -1
        };
        hdmiChip.Add(MaterialIcon(iconName, 10, (chipH - 16) / 2, 16, GoogleBlueContainer));
        hdmiChip.Add(Label("HDMI " + entry.Port, 31, 0, 58, chipH, 15, GoogleBlueContainer, "Semibold"));
        card.Add(hdmiChip);

        int statusW = entry.Connected ? 104 : 118;
        var statusChip = new View
        {
            Position2D = new Position2D(metaX + 104, chipY),
            Size2D = new Size2D(statusW, chipH),
            BackgroundColor = entry.Connected ? GoogleMintBg : new Color(1, 1, 1, .10f),
            CornerRadius = new Vector4(chipH / 2, chipH / 2, chipH / 2, chipH / 2),
            BorderlineWidth = 1,
            BorderlineColor = Fade(.14f),
            BorderlineOffset = -1
        };
        if (entry.Connected)
        {
            var pulse = new View
            {
                Position = new Position(16, chipH / 2f, 0),
                Size2D = new Size2D(16, 16),
                PivotPoint = new Position(.5f, .5f, .5f),
                PositionUsesPivotPoint = true,
                BackgroundColor = new Color(0.427f, 0.835f, 0.549f, 0.55f),
                CornerRadius = new Vector4(8, 8, 8, 8)
            };
            statusChip.Add(pulse);
            building.StatusPulses.Add(pulse);
        }
        statusChip.Add(new View
        {
            Position2D = new Position2D(12, (chipH - 8) / 2),
            Size2D = new Size2D(8, 8),
            BackgroundColor = entry.Connected ? GoogleMintDot : Fade(.36f),
            CornerRadius = new Vector4(4, 4, 4, 4)
        });
        statusChip.Add(Label(entry.Connected ? "Tilkoblet" : "Hvilemodus", 26, 0, statusW - 32, chipH, 15, entry.Connected ? GoogleMintText : Fade(.62f), "Semibold"));
        card.Add(statusChip);

        float titleSize = count >= 4 ? 28f : count == 3 ? 34f : 40f;
        int titleY = count >= 4 ? 48 : count == 3 ? 52 : 62;
        card.Add(Label(entry.Name, metaX, titleY, 440, (int)titleSize + 10, titleSize, White, "Display"));
        if (count <= 3)
        {
            int subY = count == 3 ? 92 : 112;
            card.Add(Label(entry.Connected ? "Tilkoblet og klar" : "Hvilemodus · Slå på enheten", metaX, subY, 440, 26, 17, Fade(.74f), "Medium"));
        }

        // Right: Google Material 3 Expressive Stadium Action Pill (pops with spring on focus!)
        int ctaW = 192, ctaH = count >= 4 ? 46 : 56;
        int ctaX = w - 28 - ctaW, ctaY = (h - ctaH) / 2;
        var ctaPill = new View
        {
            Position = new Position(ctaX + ctaW / 2f, ctaY + ctaH / 2f, 0),
            Size2D = new Size2D(ctaW, ctaH),
            PivotPoint = new Position(.5f, .5f, .5f),
            PositionUsesPivotPoint = true,
            BackgroundColor = new Color(1, 1, 1, .12f),
            CornerRadius = new Vector4(ctaH / 2, ctaH / 2, ctaH / 2, ctaH / 2),
            BorderlineWidth = 1,
            BorderlineColor = Fade(.24f),
            BorderlineOffset = -1
        };
        var ctaIcon = MaterialIcon("play_arrow", 36, (ctaH - 22) / 2, 22, White);
        var ctaLabel = Label("Bytt hit", 64, 0, ctaW - 76, ctaH, 19, White, "Semibold");
        ctaPill.Add(ctaIcon);
        ctaPill.Add(ctaLabel);
        card.Add(ctaPill);

        var ring = AddRing(card, w, h, radius, 8, 3.5f);
        building.Slots.Add(new Slot
        {
            Card = card,
            FocusRing = ring,
            Underglow = underglow,
            Emblem = emblem,
            Shimmer = shimmer,
            Cta = ctaPill,
            CtaIcon = ctaIcon,
            CtaLabel = ctaLabel,
            Entry = entry,
            Palette = palette,
            Name = entry.Name,
            Action = entry.Action,
            Description = entry.Description,
            Source = true,
            Connected = entry.Connected,
            BigInput = true,
            BaseTiltY = baseTiltY,
            Row = -1,
            Col = col,
            X = x,
            Y = y,
            W = w,
            H = h,
            Page = 0
        });
    }

    void AddBarBrandArtwork(View emblem, RuntimeCard entry, int w, int h)
    {
        var app = entry.App;
        if (app != null && app.Asset == "brands/playstation5.svg")
        {
            int ps = h >= 96 ? 36 : 26;
            int wordW = h >= 96 ? 92 : 68;
            int wordH = h >= 96 ? 21 : 16;
            int gap = h >= 96 ? 6 : 4;
            int totalH = ps + gap + wordH;
            int top = Math.Max(4, (h - totalH) / 2);
            AddBrandImage(emblem, "brands/playstation.svg", (w - ps) / 2, top, ps, ps);
            AddBrandImage(emblem, "brands/playstation5.svg", (w - wordW) / 2, top + ps + gap, wordW, wordH);
        }
        else if (app != null && app.Asset == "brands/appletv.svg")
        {
            int side = Math.Min(h - 14, w - 18);
            AddBrandImage(emblem, "brands/appletv.svg", (w - side) / 2, (h - side) / 2, side, side);
        }
        else
        {
            int sz = Math.Min(42, h - 24);
            emblem.Add(MaterialIcon("settings_input_hdmi", (w - sz) / 2, (h - sz) / 2, sz, GoogleBlueContainer));
        }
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
        DisposeAnim(ref shimmerAnimation);
        DisposeAnim(ref tabSlideAnimation);
        DisposeAnim(ref entranceAnimation);
        DisposeAnim(ref dialogAnimation);
    }

    void TriggerShimmer(Slot target)
    {
        if (target?.Shimmer == null || !resumed)
            return;
        DisposeAnim(ref shimmerAnimation);
        try
        {
            int sw = target.Shimmer.Size2D.Width;
            target.Shimmer.Position2D = new Position2D(-sw - 30, 0);
            target.Shimmer.Opacity = 0.95f;
            shimmerAnimation = new Animation(ShimmerMs)
            {
                EndAction = Animation.EndActions.StopFinal,
                DefaultAlphaFunction = MaterialExpressive.EmphasizedDecelerate()
            };
            shimmerAnimation.AnimateTo(target.Shimmer, "Position", new Position(target.W + 40, 0, 0));
            shimmerAnimation.AnimateTo(target.Shimmer, "Opacity", 0f);
            shimmerAnimation.Play();
        }
        catch { }
    }

    void AnimateTabSlide(PageView view, int fromPage, int toPage)
    {
        if (view?.TabIndicator == null || fromPage < 0 || fromPage > 2 || toPage < 0 || toPage > 2)
            return;
        DisposeAnim(ref tabSlideAnimation);
        try
        {
            view.TabIndicator.Position2D = new Position2D(NavTabX(fromPage), 7);
            view.TabIndicator.Size2D = new Size2D(NavTabWidths[fromPage], 54);
            tabSlideAnimation = new Animation(TabSlideMs)
            {
                EndAction = Animation.EndActions.StopFinal,
                DefaultAlphaFunction = MaterialExpressive.ExpressiveSpring()
            };
            tabSlideAnimation.AnimateTo(view.TabIndicator, "Position", new Position(NavTabX(toPage), 7, 0));
            tabSlideAnimation.AnimateTo(view.TabIndicator, "Size", new Vector3(NavTabWidths[toPage], 54, 0));
            tabSlideAnimation.Play();
        }
        catch { }
    }

    void PlayEntranceCascade(PageView view)
    {
        if (view == null || view.Slots.Count == 0)
            return;
        DisposeAnim(ref entranceAnimation);
        try
        {
            int totalSlots = Math.Min(view.Slots.Count, 12);
            entranceAnimation = new Animation(EntranceMs + totalSlots * 22)
            {
                EndAction = Animation.EndActions.StopFinal,
                DefaultAlphaFunction = MaterialExpressive.EmphasizedDecelerate()
            };
            for (int i = 0; i < totalSlots; i++)
            {
                var s = view.Slots[i];
                if (ReferenceEquals(s, focused))
                    continue;
                var restPos = new Position(s.X + s.W / 2f, s.Y + s.H / 2f, 0);
                var startPos = new Position(s.X + s.W / 2f, s.Y + s.H / 2f + 16, 0);
                s.Card.Position = startPos;
                entranceAnimation.AnimateTo(s.Card, "Position", restPos, i * 20, EntranceMs + i * 20);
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
            AddAppArtwork(card, app, GridCardW, GridCardH, GridRadius);
            var shimmer = AddOpticalGlassSheen(card, GridCardW, GridCardH, GridRadius, withShimmer: true);
            bool isPinned = data.PinnedAppKeys.Contains("app:" + app.Id);
            if (isPinned)
            {
                var badge = new View
                {
                    Position2D = new Position2D(GridCardW - 96, 14),
                    Size2D = new Size2D(82, 26),
                    BackgroundColor = GoogleBlueContainer,
                    CornerRadius = new Vector4(13, 13, 13, 13)
                };
                var badgeLbl = Label("Favoritt", 0, 0, 82, 26, 13, GoogleOnContainer, "Semibold");
                badgeLbl.HorizontalAlignment = HorizontalAlignment.Center;
                badge.Add(badgeLbl);
                card.Add(badge);
            }
            var ring = AddRing(card, GridCardW, GridCardH, GridRadius);
            int labelY = y + GridCardH + 18;
            var label = Text(app.Name, x, labelY, GridCardW, 34, 22, Fade(.72f), "Medium");
            building.Slots.Add(new Slot
            {
                Card = card,
                FocusRing = ring,
                Shimmer = shimmer,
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
        var card = CardView(x, y, TileW, TileH, TileRadius, GlassTile, glass: true, blurRadius: 36f);
        var shimmer = AddOpticalGlassSheen(card, TileW, TileH, TileRadius, withShimmer: true);
        card.Add(Label(name, 28, 28, TileW - 96, 34, 23, new Color(0.827f, 0.890f, 0.992f, 0.84f), "Semibold"));
        View statusDot = null;
        if (dot)
        {
            statusDot = new View { Position2D = new Position2D(TileW - 38, 36), Size2D = new Size2D(11, 11), BackgroundColor = Fade(.24f), CornerRadius = new Vector4(6, 6, 6, 6) };
            card.Add(statusDot);
        }
        else if (!string.IsNullOrEmpty(icon))
        {
            card.Add(MaterialIcon(icon, TileW - 56, 28, 28, GoogleSubTint));
        }
        var value = Label("", 28, 114, TileW - 56, 68, 54, White, "Display");
        card.Add(value);
        View fill = null, thumb = null;
        if (bar)
        {
            // Material 3 Expressive thick rounded track + vertical pill thumb handle
            card.Add(new View { Position2D = new Position2D(28, TileH - 76), Size2D = new Size2D(BarWidth, 14), BackgroundColor = new Color(0.827f, 0.890f, 0.992f, 0.16f), CornerRadius = new Vector4(7, 7, 7, 7) });
            fill = new View { Position2D = new Position2D(28, TileH - 76), Size2D = new Size2D(0, 14), BackgroundColor = GoogleBlueContainer, CornerRadius = new Vector4(7, 7, 7, 7), Opacity = 0 };
            card.Add(fill);
            thumb = new View { Position2D = new Position2D(28, TileH - 82), Size2D = new Size2D(8, 26), BackgroundColor = White, CornerRadius = new Vector4(4, 4, 4, 4), Opacity = 0 };
            card.Add(thumb);
        }
        card.Add(Label(description, 28, TileH - 46, TileW - 56, 28, 18, GoogleMutedTint, "Medium"));
        var ring = AddRing(card, TileW, TileH, TileRadius);
        building.Slots.Add(new Slot
        {
            Card = card,
            FocusRing = ring,
            Shimmer = shimmer,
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
        bar.Size2D = new Size2D(w, 14);
        bar.BackgroundColor = activeEdit ? GoogleBlueTint : GoogleBlueContainer;
        bar.Opacity = fraction > 0 ? 1 : 0;
        if (thumb != null)
        {
            thumb.Position2D = new Position2D(28 + Math.Clamp(w - 4, 0, BarWidth - 8), TileH - 82);
            thumb.BackgroundColor = White;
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
                Description = "HDMI " + source.Port + " · " + (source.Connected ? "Tilkoblet" : "Hvilemodus")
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
            BackgroundColor = new Color(0.086f, 0.122f, 0.212f, 0.72f),
            CornerRadius = new Vector4(42, 42, 42, 42),
            BorderlineWidth = 1.5f,
            BorderlineColor = Fade(.28f),
            BorderlineOffset = -1,
            BoxShadow = new Shadow(56, new Color(0, 0, 0, .74f), new Vector2(0, 24), new Vector2(0, 0))
        };
        MaterialExpressive.TryApplyGlassBlur(dialog, 36f);
        AddOpticalGlassSheen(dialog, 600, h, 42);
        AddOptionView(dialog);
        dialog.Add(Label(optionName, 36, 32, 528, 44, 32, White, "Display"));
        dialog.Add(Label("Velg handling med fjernkontrollen", 36, 78, 528, 30, 19, GoogleSubTint, "Medium"));
        for (int i = 0; i < labels.Count; i++)
        {
            bool active = i == optionIndex;
            var item = new View
            {
                Position2D = new Position2D(36, 128 + i * 76),
                Size2D = new Size2D(528, 62),
                BackgroundColor = active ? GoogleBlueContainer : Fade(.10f),
                CornerRadius = new Vector4(31, 31, 31, 31)
            };
            var lbl = Label(labels[i], 28, 0, 472, 62, 23, active ? GoogleOnContainer : White, "Semibold");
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
        if (!ReferenceEquals(next, focused))
        {
            if (animate)
            {
                focusAnimation = new Animation(FocusSpringMs)
                {
                    EndAction = Animation.EndActions.StopFinal,
                    DefaultAlphaFunction = MaterialExpressive.ExpressiveSpring()
                };
            }
            if (focused != null)
                ApplySlotStyle(focused, false, focusAnimation);
            if (next != null)
            {
                ApplySlotStyle(next, true, focusAnimation);
                next.Card.RaiseToTop();
                if (animate)
                    TriggerShimmer(next);
            }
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
        int rightEdge = target.X + target.W + DockPadX + Margin;
        int desired = shown.RailScrollX;
        int minScroll = target.Col == 0 ? 0 : target.X - Margin - DockPadX;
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
        if (view.TabIndicator != null)
        {
            view.TabIndicator.BackgroundColor = value ? White : GoogleBlueContainer;
            view.TabIndicator.BorderlineWidth = value ? 2 : 0;
            view.TabIndicator.BorderlineColor = GoogleBlueTint;
        }
    }

    void ApplySlotStyle(Slot s, bool f, Animation animation)
    {
        float scale = f ? (s.BigInput ? 1.032f : s.Circle ? 1.08f : s.Page == 2 ? 1.04f : s.Page == 1 ? 1.06f : 1.095f) : 1f;
        int lift = f ? (s.BigInput ? 4 : s.Page == 0 ? 12 : 4) : 0;
        var size = new Vector3(scale, scale, 1);
        var position = new Position(s.X + s.W / 2f, s.Y + s.H / 2f - lift, 0);
        float ring = f ? 1f : 0f;
        float glowOpacity = f ? (s.BigInput ? 0.58f : 0.70f) : 0f;

        if (s.BigInput)
        {
            if (s.Palette != null)
                s.Card.BackgroundColor = f ? s.Palette.GlassSurfaceFocused : s.Palette.GlassSurface;
            s.Card.BorderlineColor = f ? new Color(0.827f, 0.890f, 0.992f, 0.56f) : Fade(.24f);
            if (s.Cta != null)
            {
                s.Cta.BackgroundColor = f ? GoogleBlueContainer : new Color(1, 1, 1, .12f);
                s.Cta.BorderlineWidth = f ? 0 : 1;
                if (s.CtaIcon != null)
                    s.CtaIcon.Color = f ? GoogleOnContainer : White;
                if (s.CtaLabel != null)
                    s.CtaLabel.TextColor = f ? GoogleOnContainer : White;
            }
        }
        s.Card.BoxShadow = f
            ? new Shadow(54, new Color(0, 0, 0, .70f), new Vector2(s.BigInput ? -8 : 0, 22), new Vector2(0, 0))
            : new Shadow(s.BigInput ? 44 : 30, new Color(0, 0, 0, s.BigInput ? .50f : .44f), new Vector2(s.BigInput ? -6 : 0, s.BigInput ? 18 : 12), new Vector2(0, 0));

        // Material 3 Expressive 3D spatial tilt:
        // Stacked glass Input Bars subtly turn toward the viewer when focused;
        // Bottom favorite dock cards tilt smoothly along X-axis on focus.
        Rotation tilt = s.BigInput
            ? new Rotation(new Radian(f ? 0.014f : s.BaseTiltY), Vector3.YAxis)
            : (f && s.Page == 0 && s.Row == 0 && !s.Circle
                ? new Rotation(new Radian(-0.05f), Vector3.XAxis)
                : new Rotation(new Radian(0f), Vector3.XAxis));

        var embScale = f ? new Vector3(1.06f, 1.06f, 1f) : new Vector3(1f, 1f, 1f);
        var ctaScale = f ? new Vector3(1.05f, 1.05f, 1f) : new Vector3(1f, 1f, 1f);

        if (animation != null)
        {
            animation.AnimateTo(s.Card, "Scale", size);
            animation.AnimateTo(s.Card, "Position", position);
            try { animation.AnimateTo(s.Card, "Orientation", tilt); } catch { }
            if (s.FocusRing != null)
                animation.AnimateTo(s.FocusRing, "Opacity", ring);
            if (s.Underglow != null)
                animation.AnimateTo(s.Underglow, "Opacity", glowOpacity);
            if (s.Emblem != null)
                animation.AnimateTo(s.Emblem, "Scale", embScale);
            if (s.Cta != null)
                animation.AnimateTo(s.Cta, "Scale", ctaScale);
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
            if (s.Emblem != null)
                s.Emblem.Scale = embScale;
            if (s.Cta != null)
                s.Cta.Scale = ctaScale;
        }

        if (s.Label != null && !s.BigInput && s.Page != 2)
        {
            ApplyTypography(s.Label, f ? "Semibold" : "Medium");
            s.Label.TextColor = f ? White : s.Circle ? GoogleSubTint : Fade(.74f);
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
                "\nstyle=m3-expressive-glass-3.2" +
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
