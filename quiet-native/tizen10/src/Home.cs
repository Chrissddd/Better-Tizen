// Adapted from Quiet Tizen cf518d7a9278dca7990e27756218258e44044a29.
// Original MIT license and asset/font notices are retained with this build.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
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
    bool resumed = true;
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
        public string Name, Action, Description, StatusLine, ActionText;
        public LibraryApp App;
        public bool Source, Connected;
        public int Port;
    }

    sealed class Slot
    {
        public View Card, FocusRing, Container, Bar, StatusDot;
        public TextLabel Label, Value;
        public string Name, Action, Description, StatusLine, ActionText;
        public Color Tint;
        public bool Source, Connected;
        public int Row, Index, X, Y, W, H, Page, LabelY;
    }

    // One built page. Pages stay on the scene hidden at zero opacity, so moving
    // between tabs or returning Home swaps visibility without re-creating views.
    sealed class PageView
    {
        public int Key, Page, Version, Source;
        public View Root;
        public readonly List<View> Views = new List<View>();
        public readonly List<Slot> Slots = new List<Slot>();
        public readonly Dictionary<int, View> RowViews = new Dictionary<int, View>();
        public readonly Dictionary<int, float> RowOffsets = new Dictionary<int, float>();
        public readonly Dictionary<int, int> RowMemory = new Dictionary<int, int>();
        public TextLabel[] Tabs;
        public TextLabel Clock, HeaderMeta, Greeting, Notice, Detail, FooterRight, RowCounter;
        public View Hero, HeroDot, Glow;
        public TextLabel HeroStatus, HeroAction;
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
    Slot focused, heroSlot;
    int dataVersion;
    Tizen.NUI.Timer clockTimer, dataTimer, refreshTimer, stateTimer;
    string pendingState;
    bool refreshing;
    readonly Dictionary<string, CachedArtwork> artworkCache = new Dictionary<string, CachedArtwork>();
    readonly Dictionary<string, float> assetAspects = new Dictionary<string, float>();
    View artworkPreloadRoot;
    int artworkViewsCreated, pageArtworkCold;
    List<LibraryApp> library = new List<LibraryApp>();
    int libraryPage;
    string libraryError = "";
    TextLabel clock, headerMeta, greetingLabel, notice, detail, footerRight, rowCounter;
    TextLabel[] tabs;
    Animation focusAnimation, heroAnimation, pageAnimation;
    bool fontLoaded;
    int page, selected = -1, area = 1, lastSource;
    string editing = "";
    long buildMilliseconds;
    int currentVolume, currentMute;
    readonly Dictionary<string, string> settingValues = new Dictionary<string, string>();
    readonly Dictionary<string, string> settingNames = new Dictionary<string, string>();
    readonly Dictionary<string, bool> settingEnabled = new Dictionary<string, bool>();
    double brightnessMin, brightnessMax = 50, brightnessStep = 1;
    string lastKey = "";
    long lastKeyAt;
    static readonly int ProcessId = Environment.ProcessId;

    // ---- Design tokens (Quiet Home 2.0 — Stuekino) ---------------------------
    static readonly Color Bg = new Color(0.027f, 0.035f, 0.059f, 1f);
    static readonly Color BgTop = new Color(0.055f, 0.075f, 0.133f, 1f);
    static readonly Color Surface = new Color(0.078f, 0.098f, 0.149f, 1f);
    static readonly Color TileSurface = new Color(0.071f, 0.090f, 0.137f, 1f);
    static readonly Color TileFocus = new Color(0.090f, 0.118f, 0.180f, 1f);
    static readonly Color TileEdit = new Color(0.102f, 0.141f, 0.220f, 1f);
    static readonly Color PillChrome = new Color(0.059f, 0.078f, 0.129f, 0.62f);
    static readonly Color InkDark = new Color(0.035f, 0.047f, 0.078f, 1f);
    static readonly Color White = new Color(1f, 1f, 1f, 1f);
    static readonly Color Clear = new Color(0f, 0f, 0f, 0f);
    static readonly Color ConnectedGreen = new Color(0.204f, 0.827f, 0.600f, 1f);
    static readonly Color EditAccent = new Color(0.490f, 0.827f, 0.988f, 1f);
    static readonly Color Alert = new Color(0.988f, 0.647f, 0.647f, 1f);
    static readonly Color DefaultTint = new Color(0.26f, 0.34f, 0.54f, 1f);
    static Color Fade(float alpha) => new Color(1f, 1f, 1f, alpha);

    const int Margin = 96;
    const int HomeCardW = 264, HomeCardH = 148, HomeCardPitch = 292, HomeCardRadius = 20, HomeRowTop = 724, MaxFavorites = 12;
    const int GridCardW = 320, GridCardH = 180, GridPitchX = 352, GridTop = 216, GridPitchY = 250, GridRadius = 18;
    const int TileW = 408, TileH = 296, TilePitchX = 440, TilePitchY = 328, TileTop = 224, TileRadius = 24, BarWidth = 352;
    const int FocusMs = 170, HeroFadeMs = 200, PageFadeMs = 150, RepeatGuardMs = 50, StateCoalesceMs = 300;
    static readonly int[] TabWidths = { 136, 146, 224 };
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
        NativeDiagnostics.Initialize(Tizen.Applications.Application.Current.DirectoryInfo.Resource, Tizen.Applications.Application.Current.ApplicationInfo.ApplicationId);
        watcher = new NativeHomeWatcher(Tizen.Applications.Application.Current.ApplicationInfo.ApplicationId, Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "quiet-watcher-state.json"));
        NativeDiagnostics.WatcherSnapshot = () => watcher.Snapshot();
        try { fontLoaded = FontClient.Instance.AddCustomFontDirectory(Root + "fonts"); }
        catch { fontLoaded = false; }
        try
        {
            data = new NativeData(Root, LocalData);
            data.Refresh();
            data.RefreshWeather();
            library = data.Apps;
        }
        catch (Exception ex) { libraryError = ex.Message; throw; }
        // Full-screen 16:9 Snoopy wallpaper needs no DALi clipping on QN85F.
        ambient = new NativeAmbient(Root + "ambient/", activity => { ambientStatus = activity; WriteState(activity, true); }, 1920, 1080, 0);
        Window.Default.BackgroundColor = Bg;
        Window.Default.Title = "Quiet Home";
        Window.Default.KeyEvent += OnKey;
        PreloadArtwork();
        RefreshSource();
        selected = -1;
        BuildPage();
        clockTimer = new Tizen.NUI.Timer(5000);
        clockTimer.Tick += (s, e) => { UpdateHeader(); return true; };
        clockTimer.Start();
        // Installed apps and inputs are re-read off the UI thread; see RefreshDataAsync.
        dataTimer = new Tizen.NUI.Timer(60000);
        dataTimer.Tick += (s, e) => { _ = RefreshDataAsync(); return true; };
        dataTimer.Start();
        holdTimer = new Tizen.NUI.Timer(650);
        holdTimer.Tick += (s, e) => { if (holdPending) { holdHandled = true; OpenOptions(); } return false; };
        WriteState("created");
        NativeDiagnostics.Schedule(StateFile);
        StartPrivateQa();
        StartStartupSetup();
        // Prebuild Apps and Settings while idle so the first tab visit is instant too.
        ScheduleRefresh(1500);
    }

    protected override void OnResume()
    {
        base.OnResume();
        resumed = true;
        watcher?.Lifecycle(true);
        clockTimer?.Start();
        dataTimer?.Start();
        RefreshSource();
        // Stale pages are kept current while paused, so resuming normally rebuilds nothing.
        if (shown != null)
        {
            if (IsStale(shown))
                BuildPage(SelectedAction(), SelectedRow());
            else if (page == 2)
            {
                RefreshSettings();
                UpdateFocus(false);
            }
        }
        UpdateHeader();
        ambient?.SetActive(page == 0);
        WriteState("resumed");
        _ = RefreshDataAsync();
    }

    protected override void OnAppControlReceived(AppControlReceivedEventArgs e)
    {
        base.OnAppControlReceived(e);
        string requested;
        if (e.ReceivedAppControl.ExtraData.TryGet("quiet_page", out requested) && requested == "settings")
            OpenSettings("settings_request");
        else if (requested == "apps")
            OpenApps("apps_request");
        else
        {
            string origin;
            Home(e.ReceivedAppControl.ExtraData.TryGet("quiet_origin", out origin) && origin == "home_watcher" ? "watcher_home_request" : "home_request");
            FlushState();
            _ = NativeDiagnostics.SendAsync("app_control", File.Exists(StateFile) ? File.ReadAllText(StateFile) : "");
        }
    }

    protected override void OnPause()
    {
        base.OnPause();
        resumed = false;
        watcher?.Lifecycle(false);
        editing = "";
        CancelHold();
        CloseOptions();
        clockTimer?.Stop();
        dataTimer?.Stop();
        ambient?.SetActive(false);
        WriteState("paused");
        // Another app is in front: rebuild stale pages now so Home is ready on return.
        ScheduleRefresh(400);
    }

    protected override void OnTerminate()
    {
        watcher?.Dispose();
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
        holdTimer?.Stop();
        holdTimer?.Dispose();
        FlushState();
        stateTimer?.Dispose();
        base.OnTerminate();
    }

    void Home(string activity)
    {
        clockTimer?.Start();
        CancelHold();
        movingFavorite = false;
        RefreshSource();
        if (tabs != null)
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

    void OpenSettings(string activity)
    {
        clockTimer?.Start();
        CancelHold();
        movingFavorite = false;
        page = 2;
        area = 1;
        selected = 0;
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
        int found = slots.FindIndex(slot => slot.Action == "hdmi:" + lastSource);
        return found >= 0 ? found : 0;
    }

    static string Greeting(int hour) => hour >= 5 && hour < 10 ? "God morgen" : hour >= 10 && hour < 17 ? "God dag" : hour >= 17 && hour < 23 ? "God kveld" : "God natt";

    static string HeaderLine(DateTime now, NativeData data)
    {
        string date = ShortDays[(int)now.DayOfWeek] + " " + now.Day + ". " + ShortMonths[now.Month - 1];
        if (string.IsNullOrWhiteSpace(data?.WeatherText))
            return date;
        string compactWeather = data.WeatherText.Replace("° · ", "° ");
        return date + " · " + compactWeather;
    }

    void UpdateHeader()
    {
        var now = DateTime.Now;
        SetText(clock, now.ToString("HH:mm", CultureInfo.InvariantCulture));
        SetText(headerMeta, HeaderLine(now, data));
        SetText(greetingLabel, Greeting(now.Hour));
        if (page == 0)
            SetText(footerRight, "Tilbake · " + SourceName("hdmi:" + lastSource));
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
            if (changed || shown != null && IsStale(shown))
                ScheduleRefresh(resumed ? 1 : 300);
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

    // Rebuilds at most one hidden page per tick, and waits while the user is pressing keys.
    void EnsurePagesFresh()
    {
        if (data == null || shown == null)
            return;
        if (optionsOpen || movingFavorite || editing != "" || holdPending)
        {
            if (resumed)
                ScheduleRefresh(500);
            return;
        }
        if (resumed && Environment.TickCount64 - lastKeyAt < 400)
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
        StopFocusAnimation();
        int key = PageKey();
        if (!pages.TryGetValue(key, out var view) || IsStale(view))
        {
            // Build replacement before disposing the old page so cached artwork stays warm.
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
        UpdateFocus(false);
        UpdateHeader();
        buildMilliseconds = stopwatch.ElapsedMilliseconds;
        ambient?.SetActive(page == 0 && resumed);
        WriteState("page_ready", true);
    }

    void ShowPage(PageView view)
    {
        if (pageAnimation != null)
        {
            pageAnimation.Stop();
            pageAnimation.Dispose();
            pageAnimation = null;
        }
        bool fade = shown != null && shown.Key != view.Key && resumed;
        if (shown != null && shown != view)
        {
            if (focused != null && shown.Slots.Contains(focused))
                ApplySlotStyle(focused, false, null);
            SetTabsFocused(shown, false);
            shown.Root.Opacity = 0;
            shown.Root.Hide();
        }
        if (focused != null && !view.Slots.Contains(focused))
            focused = null;
        heroSlot = null;
        view.Root.Show();
        view.Root.RaiseToTop();
        if (fade)
        {
            view.Root.Opacity = 0;
            pageAnimation = new Animation(PageFadeMs) { EndAction = Animation.EndActions.StopFinal, DefaultAlphaFunction = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseOutSine) };
            pageAnimation.AnimateTo(view.Root, "Opacity", 1f);
            pageAnimation.Play();
        }
        else
            view.Root.Opacity = 1;
        shown = view;
        slots = view.Slots;
        tabs = view.Tabs;
        clock = view.Clock;
        headerMeta = view.HeaderMeta;
        greetingLabel = view.Greeting;
        detail = view.Detail;
        notice = view.Notice;
        footerRight = view.FooterRight;
        rowCounter = view.RowCounter;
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

    // ---- Building blocks -----------------------------------------------------
    View Add(View v)
    {
        building.Views.Add(v);
        building.Root.Add(v);
        return v;
    }

    View Panel(int x, int y, int w, int h, Color color, int radius = 18) =>
        Add(new View { Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), BackgroundColor = color, CornerRadius = new Vector4(radius, radius, radius, radius) });

    TextLabel Text(string text, int x, int y, int w, int h, float size, Color color, string face = "Medium") =>
        (TextLabel)Add(Label(text, x, y, w, h, size, color, face));

    TextLabel Label(string text, int x, int y, int w, int h, float size, Color color, string face = "Medium") =>
        new TextLabel { Text = text, Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), PixelSize = size, FontFamily = "Quiet Inter " + face, TextColor = color, VerticalAlignment = VerticalAlignment.Center };

    // A card is centred on its pivot so focus can scale and lift it cleanly in place.
    View CardView(int x, int y, int w, int h, int radius, Color color, View parent = null)
    {
        var card = new View
        {
            Position = new Position(x + w / 2f, y + h / 2f, 0),
            Size2D = new Size2D(w, h),
            PivotPoint = new Position(.5f, .5f, .5f),
            PositionUsesPivotPoint = true,
            BackgroundColor = color,
            CornerRadius = new Vector4(radius, radius, radius, radius),
            BorderlineWidth = 1,
            BorderlineColor = Fade(.11f),
            BorderlineOffset = -1,
            BoxShadow = new Shadow(28, new Color(0, 0, 0, .48f), new Vector2(0, 12), new Vector2(0, 0))
        };
        if (parent == null)
            Add(card);
        else
            parent.Add(card);
        return card;
    }

    // Crisp outer white focus ring with a small breathing gap around the card.
    View AddRing(View card, int w, int h, float radius, int offset = 8, int width = 4)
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

    static PropertyMap RadialGlowMap(Color tint)
    {
        var map = new PropertyMap();
        map.Add(Visual.Property.Type, new PropertyValue((int)Visual.Type.Gradient));
        map.Add(GradientVisualProperty.Center, new PropertyValue(new Vector2(.18f, -.10f)));
        map.Add(GradientVisualProperty.Radius, new PropertyValue(.68f));
        var stops = new PropertyArray();
        stops.Add(new PropertyValue(0f));
        stops.Add(new PropertyValue(1f));
        map.Add(GradientVisualProperty.StopOffset, new PropertyValue(stops));
        var tints = new PropertyArray();
        tints.Add(new PropertyValue(new Vector4(tint.R, tint.G, tint.B, .42f)));
        tints.Add(new PropertyValue(new Vector4(tint.R, tint.G, tint.B, 0f)));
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
        var root = new View { Size2D = new Size2D(1920, 1080), Opacity = 0 };
        root.Hide();
        building = new PageView { Key = key, Page = page, Version = dataVersion, Source = lastSource, Root = root };
        Window.Default.Add(root);
        if (page == 0)
            BuildHome();
        else if (page == 1)
            BuildLibrary();
        else
            BuildSettings();
        BuildChrome();
        foreach (var slot in building.Slots)
            ApplySlotStyle(slot, false, null);
        var result = building;
        building = null;
        return result;
    }

    // Shared floating top chrome: whisper-quiet wordmark, centred pill nav, clock + weather.
    void BuildChrome()
    {
        Text("quiet", Margin, 56, 220, 52, 26, Fade(.58f), "Semibold");
        string[] nav = { "Hjem", "Apper", "Innstillinger" };
        int pad = 6, pillWidth = pad * 2 + TabWidths.Sum(), pillX = (1920 - pillWidth) / 2;
        var pill = Panel(pillX, 48, pillWidth, 68, PillChrome, 34);
        pill.BorderlineWidth = 1;
        pill.BorderlineColor = Fade(.16f);
        pill.BorderlineOffset = -1;
        pill.BoxShadow = new Shadow(32, new Color(0, 0, 0, .36f), new Vector2(0, 12), new Vector2(0, 0));
        var pageTabs = new TextLabel[3];
        int cursor = pillX + pad;
        for (int i = 0; i < 3; i++)
        {
            bool active = i == page;
            pageTabs[i] = Text(nav[i], cursor, 54, TabWidths[i], 56, 25, active ? White : Fade(.62f), active ? "Semibold" : "Medium");
            pageTabs[i].HorizontalAlignment = HorizontalAlignment.Center;
            pageTabs[i].CornerRadius = new Vector4(28, 28, 28, 28);
            pageTabs[i].BackgroundColor = active ? Fade(.17f) : Clear;
            cursor += TabWidths[i];
        }
        building.Tabs = pageTabs;
        var now = DateTime.Now;
        building.Clock = Text(now.ToString("HH:mm", CultureInfo.InvariantCulture), 1920 - Margin - 420, 44, 420, 42, 34, White, "Semibold");
        building.Clock.HorizontalAlignment = HorizontalAlignment.End;
        building.HeaderMeta = Text(HeaderLine(now, data), 1920 - Margin - 520, 88, 520, 28, 19, Fade(.68f));
        building.HeaderMeta.HorizontalAlignment = HorizontalAlignment.End;
        building.Notice = Text("", Margin, 968, 1728, 32, 21, Alert);
        building.Detail = Text("", Margin, 1012, 1100, 32, 19, Fade(.44f));
        string hint = page == 0
            ? "Tilbake · " + SourceName("hdmi:" + lastSource)
            : page == 2
                ? "Tilbake til Hjem"
                : AppLibrary.PageCount(library.Count) <= 1
                    ? "OK for å åpne · Tilbake til Hjem"
                    : libraryPage + 1 < AppLibrary.PageCount(library.Count)
                        ? "Ned for flere apper · Tilbake til Hjem"
                        : "Opp for forrige side · Tilbake til Hjem";
        building.FooterRight = Text(hint, 1920 - Margin - 620, 1012, 620, 32, 19, Fade(.44f));
        building.FooterRight.HorizontalAlignment = HorizontalAlignment.End;
    }

    // ---- Home (Mørk stue-kino) -----------------------------------------------
    void BuildHome()
    {
        var view = building;
        // Full-screen 1920x1080 living Snoopy canvas, or deep twilight glow if no media.
        Add(new View { Size2D = new Size2D(1920, 1080), Background = LinearGradientMap(false, new[] { 0f, 1f }, new[] { BgTop, Bg }) });
        var wallpaper = Add(new View { Size2D = new Size2D(1920, 1080) });
        ambient.Attach(wallpaper);
        ambientHost = view;
        view.Glow = Add(new View { Position2D = new Position2D(560, 0), Size2D = new Size2D(1360, 760), Opacity = ambient.HasMedia ? 0 : 1 });
        // Surgical cinema scrims preserve bright and dark Snoopy scenes while guaranteeing contrast.
        Scrim(0, 0, 1920, 240, false, new[] { 0f, 1f }, new[] { .78f, 0f });
        Scrim(0, 0, 960, 1080, true, new[] { 0f, .50f, 1f }, new[] { .74f, .34f, 0f });
        Scrim(0, 470, 1920, 610, false, new[] { 0f, .46f, 1f }, new[] { 0f, .58f, .95f });

        // Calm editorial welcome + smoothly cross-fading focus spotlight strip.
        view.Greeting = Text(Greeting(DateTime.Now.Hour), Margin, 252, 720, 34, 24, Fade(.74f));
        Text("Velkommen hjem", Margin - 4, 290, 960, 104, 84, White, "Display");
        view.Hero = Add(new View { Position2D = new Position2D(0, 412), Size2D = new Size2D(1120, 104) });
        view.HeroDot = new View { Position2D = new Position2D(Margin, 17), Size2D = new Size2D(10, 10), BackgroundColor = ConnectedGreen, CornerRadius = new Vector4(5, 5, 5, 5) };
        view.Hero.Add(view.HeroDot);
        view.HeroStatus = Label("", Margin + 24, 4, 960, 36, 25, Fade(.92f), "Semibold");
        view.Hero.Add(view.HeroStatus);
        var keycap = new View { Position2D = new Position2D(Margin, 55), Size2D = new Size2D(48, 30), BackgroundColor = Fade(.08f), CornerRadius = new Vector4(15, 15, 15, 15), BorderlineWidth = 1.5f, BorderlineColor = Fade(.46f), BorderlineOffset = -1 };
        var keyLabel = Label("OK", 0, 0, 48, 30, 15, White, "Semibold");
        keyLabel.HorizontalAlignment = HorizontalAlignment.Center;
        keycap.Add(keyLabel);
        view.Hero.Add(keycap);
        view.HeroAction = Label("", Margin + 62, 52, 860, 36, 21, Fade(.70f));
        view.Hero.Add(view.HeroAction);

        // Unified Favorites row: HDMI inputs + favourite apps + Alle apper tile.
        var tiles = HomeTiles();
        Text("Favoritter", Margin, 656, 600, 34, 24, Fade(.88f), "Semibold");
        view.RowCounter = Text("", 1920 - Margin - 220, 658, 220, 30, 20, Fade(.48f));
        view.RowCounter.HorizontalAlignment = HorizontalAlignment.End;
        BuildHomeRow(tiles);
    }

    List<RuntimeCard> HomeTiles()
    {
        var tiles = FavoriteCards().Take(MaxFavorites).ToList();
        tiles.Add(AllAppsCard());
        return tiles;
    }

    void BuildHomeRow(List<RuntimeCard> tiles)
    {
        var container = Add(new View { Position2D = new Position2D(0, HomeRowTop), Size2D = new Size2D(1920, 240) });
        building.RowViews[0] = container;
        building.RowOffsets[0] = 0;
        for (int i = 0; i < tiles.Count; i++)
        {
            var entry = tiles[i];
            int x = Margin + i * HomeCardPitch;
            var card = CardView(x, 0, HomeCardW, HomeCardH, HomeCardRadius, Surface, container);
            FillCard(card, entry, HomeCardW, HomeCardH);
            if (entry.Source)
                card.Add(new View { Position2D = new Position2D(HomeCardW - 22, 14), Size2D = new Size2D(8, 8), BackgroundColor = entry.Connected ? ConnectedGreen : Fade(.28f), CornerRadius = new Vector4(4, 4, 4, 4) });
            var ring = AddRing(card, HomeCardW, HomeCardH, HomeCardRadius);
            int labelY = HomeCardH + 22;
            var label = Label(entry.Name, x - 10, labelY, HomeCardW + 20, 34, 22, Fade(.58f));
            label.HorizontalAlignment = HorizontalAlignment.Center;
            container.Add(label);
            building.Slots.Add(new Slot
            {
                Card = card,
                FocusRing = ring,
                Container = container,
                Label = label,
                Name = entry.Name,
                Action = entry.Action,
                Description = entry.Description,
                StatusLine = entry.StatusLine,
                ActionText = entry.ActionText,
                Tint = CardTint(entry),
                Source = entry.Source,
                Connected = entry.Connected,
                Row = 0,
                Index = i,
                X = x,
                Y = 0,
                W = HomeCardW,
                H = HomeCardH,
                Page = 0,
                LabelY = labelY
            });
        }
        int activeIndex = tiles.FindIndex(tile => tile.Action == "hdmi:" + lastSource);
        building.RowMemory[0] = Math.Max(0, activeIndex);
    }

    void FillCard(View card, RuntimeCard entry, int w, int h)
    {
        if (entry.Action == "page:1")
        {
            card.BackgroundColor = Fade(.11f);
            for (int i = 0; i < 9; i++)
                card.Add(new View { Position2D = new Position2D(w / 2 - 23 + (i % 3) * 18, h / 2 - 23 + (i / 3) * 18), Size2D = new Size2D(10, 10), BackgroundColor = Fade(.92f), CornerRadius = new Vector4(5, 5, 5, 5) });
            return;
        }
        if (entry.App != null)
        {
            card.BackgroundColor = HexColor(entry.App.Background);
            AddAppArtwork(card, entry.App, w, h);
            return;
        }
        // HDMI input without device artwork: crisp icon, name and port status.
        card.Add(new ImageView { ResourceUrl = Root + "symbol-hdmi.png", Color = Fade(.72f), Position2D = new Position2D(24, 22), Size2D = new Size2D(22, 30) });
        card.Add(Label(entry.Name, 24, h - 68, w - 48, 32, 24, White, "Semibold"));
        card.Add(Label("HDMI " + entry.Port + " · " + (entry.Connected ? "Tilkoblet" : "Hvilemodus"), 24, h - 38, w - 48, 24, 18, Fade(.56f)));
    }

    Color CardTint(RuntimeCard entry)
    {
        if (entry.App == null)
            return DefaultTint;
        var color = HexColor(entry.App.Background);
        float luma = .2126f * color.R + .7152f * color.G + .0722f * color.B;
        return luma < .12f || luma > .85f ? DefaultTint : color;
    }

    RuntimeCard AllAppsCard()
    {
        int count = library.Count(app => !app.Utility);
        string status = count == 1 ? "Alle apper · 1 installert app" : "Alle apper · " + count + " installerte apper";
        return new RuntimeCard { Name = "Alle apper", Action = "page:1", Description = count + " apper på TV-en", StatusLine = status, ActionText = "Utforsk alle apper" };
    }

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
                brand = new LibraryApp { Id = action, Name = name, Asset = "brands/appletv.svg", Fit = "contain", Background = "#171717", Width = 24, Height = 24 };
            else if (lower.Contains("playstation") || lower.Contains("ps5"))
                brand = new LibraryApp { Id = action, Name = name, Asset = "brands/playstation5.svg", Fit = "contain", Background = "#3346B5", Width = 24, Height = 6 };
            string state = source.Connected ? "Tilkoblet" : "Hvilemodus";
            return new RuntimeCard
            {
                Name = name,
                Action = action,
                Source = true,
                Connected = source.Connected,
                Port = source.Port,
                App = brand,
                Description = "HDMI " + source.Port + " · " + state,
                StatusLine = name + " · HDMI " + source.Port + " · " + state,
                ActionText = "Bytt til " + name
            };
        }
        if (action.StartsWith("app:"))
        {
            var app = library.FirstOrDefault(item => item.Id == action.Substring(4));
            if (app != null)
            {
                string desc = NormalizeDescription(app.Description);
                return new RuntimeCard
                {
                    Name = app.Name,
                    Action = action,
                    App = app,
                    Description = desc,
                    StatusLine = app.Name + " · " + desc,
                    ActionText = "Åpne " + app.Name
                };
            }
        }
        return null;
    }

    static string NormalizeDescription(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return "Installert på TV-en";
        string trimmed = description.Trim();
        if (trimmed.Equals("Streaming", StringComparison.OrdinalIgnoreCase))
            return "Strømming";
        return trimmed;
    }

    string SourceName(string action)
    {
        int id;
        var source = action.StartsWith("hdmi:") && int.TryParse(action.Substring(5), out id) ? data.Sources.FirstOrDefault(item => item.Id == id) : null;
        return source == null ? "inngang" : string.IsNullOrWhiteSpace(source.Name) ? "HDMI " + source.Port : source.Name;
    }

    List<RuntimeCard> FavoriteCards() => data.FavoriteKeys.Select(ResolveCard).Where(item => item != null).ToList();

    void UpdateHero(Slot slot, bool animate)
    {
        if (shown?.HeroStatus == null || slot == null || ReferenceEquals(slot, heroSlot))
            return;
        heroSlot = slot;
        SetText(shown.HeroStatus, slot.StatusLine ?? slot.Name ?? "");
        SetText(shown.HeroAction, slot.ActionText ?? "");
        if (shown.HeroDot != null)
            shown.HeroDot.BackgroundColor = slot.Source ? (slot.Connected ? ConnectedGreen : Fade(.34f)) : Fade(.78f);
        if (!ambient.HasMedia && shown.Glow != null)
            shown.Glow.Background = RadialGlowMap(slot.Tint ?? DefaultTint);
        if (heroAnimation != null)
        {
            heroAnimation.Stop();
            heroAnimation.Dispose();
            heroAnimation = null;
        }
        if (animate && resumed)
        {
            shown.Hero.Opacity = .25f;
            heroAnimation = new Animation(HeroFadeMs) { EndAction = Animation.EndActions.StopFinal, DefaultAlphaFunction = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseOutSine) };
            heroAnimation.AnimateTo(shown.Hero, "Opacity", 1f);
            heroAnimation.Play();
        }
        else
            shown.Hero.Opacity = 1f;
    }

    // Smoothly keeps the focused card inside the safe living-room margins.
    void ScrollRow(Slot slot, Animation animation)
    {
        var view = shown;
        if (view == null || slot.Container == null)
            return;
        float offset = view.RowOffsets.TryGetValue(slot.Row, out var current) ? current : 0;
        float rightEdge = 1920 - Margin - slot.W;
        if (slot.X - offset > rightEdge)
            offset = slot.X - rightEdge;
        if (slot.X - offset < Margin)
            offset = slot.X - Margin;
        offset = Math.Max(0, offset);
        if (Math.Abs(offset - current) < .5f)
            return;
        view.RowOffsets[slot.Row] = offset;
        var target = new Position(-offset, slot.Container.PositionY, 0);
        if (animation != null)
            animation.AnimateTo(slot.Container, "Position", target);
        else
            slot.Container.Position = target;
    }

    // ---- Apps ----------------------------------------------------------------
    void BuildLibrary()
    {
        Add(new View { Size2D = new Size2D(1920, 1080), Background = LinearGradientMap(false, new[] { 0f, 1f }, new[] { BgTop, Bg }) });
        int total = library.Count(app => !app.Utility);
        Text("Apper", Margin, 142, 200, 42, 32, White, "Semibold");
        Text(total == 1 ? "1 installert" : total + " installert", 212, 148, 360, 34, 22, Fade(.48f));
        if (library.Count == 0)
        {
            Text("Fant ingen installerte apper.", Margin, 320, 1500, 70, 32, White);
            return;
        }
        int pageCount = AppLibrary.PageCount(library.Count);
        libraryPage = Math.Clamp(libraryPage, 0, pageCount - 1);
        if (pageCount > 1)
        {
            int dotsWidth = (pageCount - 1) * 15 + 22;
            var pageLabel = Text("Side " + (libraryPage + 1) + " av " + pageCount, 1920 - Margin - dotsWidth - 14 - 240, 148, 240, 34, 21, Fade(.52f));
            pageLabel.HorizontalAlignment = HorizontalAlignment.End;
            int dotX = 1920 - Margin - dotsWidth;
            for (int p = 0; p < pageCount; p++)
            {
                int w = p == libraryPage ? 22 : 8;
                Panel(dotX, 161, w, 8, p == libraryPage ? White : Fade(.22f), 4);
                dotX += w + 7;
            }
        }
        int start = libraryPage * AppLibrary.PageSize, count = AppLibrary.VisibleCount(library.Count, libraryPage);
        for (int i = 0; i < count; i++)
        {
            var app = library[start + i];
            int x = Margin + (i % AppLibrary.Columns) * GridPitchX;
            int y = GridTop + (i / AppLibrary.Columns) * GridPitchY;
            var card = CardView(x, y, GridCardW, GridCardH, GridRadius, HexColor(app.Background));
            AddAppArtwork(card, app, GridCardW, GridCardH);
            var ring = AddRing(card, GridCardW, GridCardH, GridRadius);
            int labelY = y + GridCardH + 18;
            var label = Text(app.Name, x, labelY, GridCardW, 34, 22, Fade(.58f));
            building.Slots.Add(new Slot
            {
                Card = card,
                FocusRing = ring,
                Label = label,
                Name = app.Name,
                Action = "app:" + app.Id,
                Description = NormalizeDescription(app.Description),
                Row = i / AppLibrary.Columns,
                Index = i % AppLibrary.Columns,
                X = x,
                Y = y,
                W = GridCardW,
                H = GridCardH,
                Page = 1,
                LabelY = labelY
            });
        }
    }

    // ---- Settings (Hurtiginnstillinger) --------------------------------------
    void BuildSettings()
    {
        Add(new View { Size2D = new Size2D(1920, 1080), Background = LinearGradientMap(false, new[] { 0f, 1f }, new[] { BgTop, Bg }) });
        Text("Hurtiginnstillinger", Margin, 142, 340, 42, 32, White, "Semibold");
        Text("Daglige TV-kontroller", 410, 148, 500, 34, 22, Fade(.48f));
        RefreshSettings();
        SettingsTile("Volum", "volume", "OK · venstre / høyre justerer", 0, 0, bar: true, dot: false, icon: null);
        SettingsTile("Lysstyrke", "brightness", "OK · venstre / høyre justerer", 1, 0, bar: true, dot: false, icon: null);
        SettingsTile("Spillmodus", "game-mode", "Trykk OK for å slå på eller av", 2, 0, bar: false, dot: true, icon: null);
        SettingsTile("Innsovning", "sleeptimer", "Trykk OK for å endre tiden", 3, 0, bar: false, dot: true, icon: null);
        SettingsTile("Lyd", "mute", "Trykk OK for å dempe lyden", 0, 1, bar: false, dot: true, icon: null);
        SettingsTile("Kontrollere", "controllers", "DualSense · hold PS + Create", 1, 1, bar: false, dot: false, icon: "symbol-gamepad.png");
        SettingsTile("Nettverk", "network", "Wi-Fi og nettverksoppsett", 2, 1, bar: false, dot: false, icon: null);
        SettingsTile("Avansert", "app:org.tizen.menu", "Samsungs fullstendige meny", 3, 1, bar: false, dot: false, icon: "symbol-tv_settings.png");
    }

    void SettingsTile(string name, string action, string description, int column, int row, bool bar, bool dot, string icon)
    {
        int x = Margin + column * TilePitchX, y = TileTop + row * TilePitchY;
        var card = CardView(x, y, TileW, TileH, TileRadius, TileSurface);
        card.Add(Label(name, 28, 28, TileW - 88, 34, 23, Fade(.60f)));
        View statusDot = null;
        if (dot)
        {
            statusDot = new View { Position2D = new Position2D(TileW - 38, 36), Size2D = new Size2D(10, 10), BackgroundColor = Fade(.22f), CornerRadius = new Vector4(5, 5, 5, 5) };
            card.Add(statusDot);
        }
        else if (!string.IsNullOrEmpty(icon) && File.Exists(Root + icon))
        {
            card.Add(new ImageView { ResourceUrl = Root + icon, Color = Fade(.42f), Position2D = new Position2D(TileW - 54, 28), Size2D = new Size2D(26, 26) });
        }
        var value = Label("", 28, 126, TileW - 56, 68, 52, White, "Display");
        card.Add(value);
        View fill = null;
        if (bar)
        {
            card.Add(new View { Position2D = new Position2D(28, TileH - 66), Size2D = new Size2D(BarWidth, 8), BackgroundColor = Fade(.14f), CornerRadius = new Vector4(4, 4, 4, 4) });
            fill = new View { Position2D = new Position2D(28, TileH - 66), Size2D = new Size2D(0, 8), BackgroundColor = White, CornerRadius = new Vector4(4, 4, 4, 4), Opacity = 0 };
            card.Add(fill);
        }
        card.Add(Label(description, 28, TileH - 52, TileW - 56, 30, 19, Fade(.44f)));
        var ring = AddRing(card, TileW, TileH, TileRadius);
        building.Slots.Add(new Slot
        {
            Card = card,
            FocusRing = ring,
            Value = value,
            Bar = fill,
            StatusDot = statusDot,
            Name = name,
            Action = action,
            Description = description,
            Row = row,
            Index = column,
            X = x,
            Y = y,
            W = TileW,
            H = TileH,
            Page = 2
        });
    }

    void SetBar(View bar, double fraction, bool activeEdit)
    {
        if (bar == null)
            return;
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        bar.Size2D = new Size2D((int)Math.Round(BarWidth * fraction), 8);
        bar.BackgroundColor = activeEdit ? EditAccent : White;
        bar.Opacity = fraction > 0 ? 1 : 0;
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
            slot.Card.BackgroundColor = isEditing ? TileEdit : isFocused ? TileFocus : TileSurface;
            switch (slot.Action)
            {
                case "volume":
                    SetText(slot.Value, currentVolume < 0 ? "Utilgjengelig" : currentVolume.ToString(CultureInfo.InvariantCulture));
                    SetBar(slot.Bar, currentVolume / 100.0, isEditing);
                    break;
                case "brightness":
                    bool numeric = double.TryParse(SettingValue("brightness"), NumberStyles.Float, CultureInfo.InvariantCulture, out var level);
                    SetText(slot.Value, numeric ? level.ToString("0", CultureInfo.InvariantCulture) : SettingName("brightness"));
                    SetBar(slot.Bar, numeric && brightnessMax > brightnessMin ? (level - brightnessMin) / (brightnessMax - brightnessMin) : 0, isEditing);
                    break;
                case "game-mode":
                    string gm = SettingName("game-mode");
                    SetText(slot.Value, gm);
                    if (slot.StatusDot != null)
                        slot.StatusDot.BackgroundColor = SettingValue("game-mode") == "1" ? ConnectedGreen : Fade(.22f);
                    break;
                case "sleeptimer":
                    string st = SettingName("sleeptimer");
                    SetText(slot.Value, st);
                    if (slot.StatusDot != null)
                        slot.StatusDot.BackgroundColor = !string.IsNullOrEmpty(SettingValue("sleeptimer")) && SettingValue("sleeptimer") != "0" ? EditAccent : Fade(.22f);
                    break;
                case "mute":
                    SetText(slot.Value, currentMute < 0 ? "Utilgjengelig" : currentMute == 1 ? "Lyd av" : "Lyd på");
                    if (slot.StatusDot != null)
                        slot.StatusDot.BackgroundColor = currentMute == 0 ? ConnectedGreen : currentMute == 1 ? Alert : Fade(.22f);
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

    // ---- Options (hold OK) ---------------------------------------------------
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
        if (!slot.Action.StartsWith("app:") && !slot.Action.StartsWith("hdmi:"))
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
        foreach (var view in optionViews)
        {
            Window.Default.Remove(view);
            view.Dispose();
        }
        optionViews.Clear();
        optionsOpen = false;
    }

    void DrawOptions()
    {
        foreach (var view in optionViews)
        {
            Window.Default.Remove(view);
            view.Dispose();
        }
        optionViews.Clear();
        optionCommands.Clear();
        bool favorite = data.FavoriteKeys.Contains(optionAction);
        optionCommands.Add("pin");
        if (favorite && page == 0)
            optionCommands.Add("move");
        optionCommands.Add("cancel");
        AddOptionView(new View { Size2D = new Size2D(1920, 1080), BackgroundColor = new Color(.016f, .024f, .043f, .72f) });
        int height = 180 + optionCommands.Count * 92;
        var panel = new View
        {
            Position2D = new Position2D(620, (1080 - height) / 2),
            Size2D = new Size2D(680, height),
            BackgroundColor = Surface,
            CornerRadius = new Vector4(28, 28, 28, 28),
            BorderlineWidth = 1,
            BorderlineColor = Fade(.14f),
            BorderlineOffset = -1,
            BoxShadow = new Shadow(60, new Color(0, 0, 0, .65f), new Vector2(0, 24), new Vector2(0, 0))
        };
        panel.Add(Label(optionName, 40, 30, 600, 56, 38, White, "Display"));
        panel.Add(Label("Favoritter lagres lokalt på denne TV-en.", 40, 88, 600, 34, 21, Fade(.55f)));
        for (int i = 0; i < optionCommands.Count; i++)
        {
            string command = optionCommands[i];
            string name = command == "pin" ? (favorite ? "Fjern fra favoritter" : "Legg til i favoritter") : command == "move" ? "Flytt i favoritter" : "Avbryt";
            bool active = i == optionIndex;
            var row = new View
            {
                Position2D = new Position2D(28, 148 + i * 92),
                Size2D = new Size2D(624, 74),
                BackgroundColor = active ? White : Fade(.06f),
                CornerRadius = new Vector4(37, 37, 37, 37)
            };
            row.Add(Label(name, 30, 0, 564, 74, 25, active ? InkDark : Fade(.86f), "Semibold"));
            panel.Add(row);
        }
        AddOptionView(panel);
    }

    void HandleOptionsKey(string key)
    {
        if (key == "Up" || key == "Down")
        {
            optionIndex = (optionIndex + (key == "Up" ? -1 : 1) + optionCommands.Count) % optionCommands.Count;
            DrawOptions();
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
        int row = SelectedRow();
        suppressEnterRelease = true;
        CloseOptions();
        CancelHold();
        if (command == "pin")
        {
            data.ToggleFavorite(action);
            dataVersion++;
            BuildPage(action, row);
        }
        if (command == "move")
        {
            movingFavorite = true;
            area = 1;
            BuildPage(action, 0);
            notice.Text = "Venstre / høyre flytter favoritt · OK eller Tilbake for å lagre";
        }
    }

    void HandleMoveKey(string key)
    {
        if (key == "Left" || key == "Right")
        {
            data.MoveFavorite(optionAction, key == "Left" ? -1 : 1);
            dataVersion++;
            area = 1;
            BuildPage(optionAction, 0);
            notice.Text = "Venstre / høyre flytter favoritt · OK eller Tilbake for å lagre";
        }
        else if (key == "Return" || key == "KP_Enter" || IsBack(key))
        {
            movingFavorite = false;
            if (key == "Return" || key == "KP_Enter")
                suppressEnterRelease = true;
            BuildPage(optionAction, 0);
        }
    }

    // ---- Artwork -------------------------------------------------------------
    Color HexColor(string hex)
    {
        try
        {
            int n = Convert.ToInt32(hex.TrimStart('#'), 16);
            return new Color(((n >> 16) & 255) / 255f, ((n >> 8) & 255) / 255f, (n & 255) / 255f, 1);
        }
        catch { return Surface; }
    }

    void AddAppArtwork(View card, LibraryApp app, int w, int h)
    {
        if (string.IsNullOrWhiteSpace(app.Asset))
        {
            var background = HexColor(app.Background);
            float luma = .2126f * background.R + .7152f * background.G + .0722f * background.B;
            var name = Label(app.Name, 18, 0, w - 36, h, Math.Min(28, h / 5), luma > .6f ? InkDark : White, "Semibold");
            name.HorizontalAlignment = HorizontalAlignment.Center;
            card.Add(name);
            return;
        }
        if (app.Id.StartsWith("hdmi:") && app.Asset == "brands/playstation5.svg")
        {
            float bgRadius = h < 160 ? HomeCardRadius : GridRadius;
            card.Add(new ImageView { ResourceUrl = Root + "brands/source-playstation-bg.svg", Size2D = new Size2D(w, h), CornerRadius = new Vector4(bgRadius, bgRadius, bgRadius, bgRadius) });
            float k = Math.Min(1f, (w - 40f) / (52 + 17 + 144));
            int icon = (int)(52 * k), gap = (int)(17 * k), word = (int)(144 * k), wordHeight = (int)(36 * k), left = (w - icon - gap - word) / 2;
            AddBrandImage(card, "brands/playstation.svg", left, h / 2 - icon / 2, icon, icon);
            AddBrandImage(card, "brands/playstation5.svg", left + icon + gap, h / 2 - wordHeight / 2, word, wordHeight);
            return;
        }
        if (app.Name.IndexOf("stremio", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            int side = h < 160 ? 44 : 56;
            int total = side + 14 + (h < 160 ? 116 : 142), left = (w - total) / 2;
            AddBrandImage(card, app.Asset, left, h / 2 - side / 2, side, side);
            card.Add(Label("stremio", left + side + 14, h / 2 - 22, total - side - 14, 44, h < 160 ? 26 : 31, White, "Semibold"));
            return;
        }
        if (!app.Utility)
        {
            var cached = GetArtwork(app, w, h);
            // Reuse the preloaded view unless another live page already displays it.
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
                card.Add(CreateArtworkImage(app, w, h));
            return;
        }
        card.Add(new View { Position2D = new Position2D(w / 2 - 26, h / 2 - 2), Size2D = new Size2D(52, 4), BackgroundColor = White });
        card.Add(new View { Position2D = new Position2D(w / 2 - 2, h / 2 - 26), Size2D = new Size2D(4, 52), BackgroundColor = White });
    }

    void PreloadArtwork()
    {
        // Keep real ImageViews on a zero-opacity root so switching pages never
        // destroys decoded textures. Do not call Hide() on artworkPreloadRoot.
        artworkPreloadRoot = new View { Size2D = new Size2D(1920, 1080), Opacity = 0 };
        Window.Default.Add(artworkPreloadRoot);
        foreach (var app in library)
            if (!app.Utility && !string.IsNullOrWhiteSpace(app.Asset))
                GetArtwork(app, GridCardW, GridCardH);
        foreach (var key in data.FavoriteKeys.Take(MaxFavorites))
        {
            if (!key.StartsWith("app:"))
                continue;
            var app = library.Find(a => "app:" + a.Id == key);
            if (app != null && !app.Utility && !string.IsNullOrWhiteSpace(app.Asset))
                GetArtwork(app, HomeCardW, HomeCardH);
        }
    }

    void AddBrandImage(View parent, string asset, int x, int y, int width, int height)
    {
        var image = new ImageView
        {
            Position2D = new Position2D(x, y),
            Size2D = new Size2D(width, height),
            DesiredWidth = width * 2,
            DesiredHeight = height * 2,
            FittingMode = FittingModeType.ShrinkToFit,
            SamplingMode = SamplingModeType.BoxThenLanczos
        };
        parent.Add(image);
        image.ResourceUrl = Root + asset;
    }

    float AssetAspect(LibraryApp app)
    {
        float result;
        if (assetAspects.TryGetValue(app.Asset, out result))
            return result;
        result = app.Width > 0 && app.Height > 0 ? app.Width / (float)app.Height : 1;
        try
        {
            string path = Root + app.Asset;
            if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                var svg = XDocument.Load(path).Root;
                var box = Regex.Split(((string)svg.Attribute("viewBox") ?? "").Trim(), @"[ ,]+");
                float width, height;
                if (box.Length == 4 && float.TryParse(box[2], NumberStyles.Float, CultureInfo.InvariantCulture, out width) && float.TryParse(box[3], NumberStyles.Float, CultureInfo.InvariantCulture, out height) && width > 0 && height > 0)
                    result = width / height;
            }
            else if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                byte[] header = new byte[24];
                using (var file = File.OpenRead(path))
                {
                    if (file.Read(header, 0, 24) == 24)
                    {
                        int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
                        int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
                        if (width > 0 && height > 0)
                            result = width / (float)height;
                    }
                }
            }
        }
        catch { }
        assetAspects[app.Asset] = result;
        return result;
    }

    CachedArtwork GetArtwork(LibraryApp app, int w, int h)
    {
        string key = app.Id + "@" + w + "x" + h;
        if (artworkCache.TryGetValue(key, out var cached))
            return cached;
        var image = CreateArtworkImage(app, w, h, false);
        cached = new CachedArtwork { Image = image, Parent = artworkPreloadRoot };
        artworkCache.Add(key, cached);
        artworkViewsCreated++;
        image.ResourceReady += (s, e) => WriteState("artwork_ready", true);
        artworkPreloadRoot.Add(image);
        image.ResourceUrl = Root + app.Asset;
        return cached;
    }

    ImageView CreateArtworkImage(LibraryApp app, int w, int h, bool load = true)
    {
        bool cover = app.Fit == "cover", full = cover || app.Fit == "contain-full";
        int iw = full ? w : Math.Min(w - 54, 224), ih = full ? h : Math.Min(h - 44, 86);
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
            iw = Math.Min(w - 60, h < 160 ? 138 : 166);
            ih = iw;
        }
        float cropWidth = crop == null ? 1 : crop[2], cropHeight = crop == null ? 1 : crop[3];
        float radius = h < 160 ? HomeCardRadius : GridRadius;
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

    int ArtworkReadyCount()
    {
        int count = 0;
        foreach (var cached in artworkCache.Values)
            if (cached.Image.LoadingStatus == ImageView.LoadingStatusType.Ready)
                count++;
        return count;
    }

    string ArtworkPending()
    {
        var pending = new List<string>();
        foreach (var entry in artworkCache)
            if (entry.Value.Image.LoadingStatus != ImageView.LoadingStatusType.Ready)
                pending.Add(entry.Key + ":" + entry.Value.Image.LoadingStatus);
        return string.Join(";", pending);
    }

    // ---- Focus ---------------------------------------------------------------
    void StopFocusAnimation()
    {
        if (focusAnimation != null)
        {
            focusAnimation.Stop();
            focusAnimation.Dispose();
            focusAnimation = null;
        }
    }

    // Only the slot losing focus and the slot gaining it are restyled.
    void UpdateFocus(bool animate = true)
    {
        StopFocusAnimation();
        Slot next = area != 0 && selected >= 0 && selected < slots.Count ? slots[selected] : null;
        SetTabsFocused(shown, area == 0);
        if (!ReferenceEquals(next, focused))
        {
            if (animate)
                focusAnimation = new Animation(FocusMs) { EndAction = Animation.EndActions.StopFinal, DefaultAlphaFunction = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseOutSine) };
            if (focused != null)
                ApplySlotStyle(focused, false, focusAnimation);
            if (next != null)
            {
                ApplySlotStyle(next, true, focusAnimation);
                next.Card.RaiseToTop();
                if (next.Container != null)
                    ScrollRow(next, focusAnimation);
                shown.RowMemory[next.Row] = next.Index;
            }
            focused = next;
            focusAnimation?.Play();
        }
        else if (next != null && next.Container != null)
            ScrollRow(next, null);
        if (page == 0)
        {
            var heroTarget = next ?? (selected >= 0 && selected < slots.Count ? slots[selected] : null);
            if (next == null && heroTarget?.Container != null)
                ScrollRow(heroTarget, null);
            UpdateHero(heroTarget, animate);
            SetText(rowCounter, slots.Count > 1 && heroTarget != null ? (heroTarget.Index + 1) + " / " + slots.Count : "");
        }
        if (page == 2)
            UpdateSettingsValues();
        string detailText = "";
        if (editing != "")
            detailText = "Venstre / høyre justerer " + (editing == "volume" ? "volum" : "lysstyrke") + " · OK eller Tilbake for å fullføre";
        else if (page == 0)
            detailText = "Hold OK for å endre favoritter";
        else if (page == 1 && next != null)
            detailText = next.Name + " · " + next.Description + " · Hold OK for favoritter";
        else if (page == 2)
            detailText = "Velg en flis for å justere";
        SetText(detail, detailText);
        WriteState("focus", true);
    }

    void SetTabsFocused(PageView view, bool value)
    {
        if (view == null || view.TabsFocused == value)
            return;
        view.TabsFocused = value;
        var tab = view.Tabs[view.Page];
        tab.BackgroundColor = value ? White : Fade(.17f);
        tab.TextColor = value ? InkDark : White;
    }

    void ApplySlotStyle(Slot s, bool f, Animation animation)
    {
        float scale = f ? (s.Page == 0 ? 1.065f : s.Page == 1 ? 1.055f : 1.035f) : 1f;
        int lift = f ? 4 : 0;
        var size = new Vector3(scale, scale, 1);
        var position = new Position(s.X + s.W / 2f, s.Y + s.H / 2f - lift, 0);
        float ring = f ? 1f : 0f;
        s.Card.BoxShadow = f
            ? new Shadow(46, new Color(0, 0, 0, .72f), new Vector2(0, 18), new Vector2(0, 0))
            : new Shadow(28, new Color(0, 0, 0, .48f), new Vector2(0, 12), new Vector2(0, 0));
        if (animation != null)
        {
            animation.AnimateTo(s.Card, "Scale", size);
            animation.AnimateTo(s.Card, "Position", position);
            if (s.FocusRing != null)
                animation.AnimateTo(s.FocusRing, "Opacity", ring);
        }
        else
        {
            s.Card.Scale = size;
            s.Card.Position = position;
            if (s.FocusRing != null)
                s.FocusRing.Opacity = ring;
        }
        if (s.Label != null && s.Page != 2)
        {
            string face = "Quiet Inter " + (f ? "Semibold" : "Medium");
            if (s.Label.FontFamily != face)
                s.Label.FontFamily = face;
            s.Label.TextColor = f ? White : Fade(.58f);
            float labelY = s.LabelY + (f ? (s.Page == 0 ? 6 : 4) : 0);
            var labelPos = new Position(s.Label.PositionX, labelY, 0);
            if (animation != null)
                animation.AnimateTo(s.Label, "Position", labelPos);
            else
                s.Label.Position = labelPos;
        }
    }

    // ---- Keys ----------------------------------------------------------------
    static bool IsBack(string k) => k == "XF86Back" || k == "Back" || k == "Escape" || k == "XF86Exit";

    void OnKey(object sender, Window.KeyEventArgs e)
    {
        if (e.Key == null)
            return;
        string k = e.Key.KeyPressedName;
        if (e.Key.State == Key.StateType.Down)
        {
            if (k == "XF86Home")
            {
                Home("home_key");
                return;
            }
            if (k == "XF86SysMenu" || k == "XF86More")
            {
                OpenSettings("settings_key");
                return;
            }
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
                        if (editing != "")
                        {
                            editing = "";
                            UpdateFocus();
                        }
                        else if (area == 0)
                            EnterContent();
                        else
                            Activate();
                    }
                    catch (Exception ex) { ShowError(ex.Message); ambient?.SetActive(page == 0 && resumed); }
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
                    if (editing == "volume")
                        ChangeVolume(d);
                    else
                        ChangeBrightness(d);
                }
                else if (IsBack(k))
                {
                    editing = "";
                    UpdateFocus();
                }
                return;
            }
            if (IsBack(k))
            {
                if (page != 0)
                    Home("back_key");
                else
                    SelectSource(lastSource);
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
            if (page == 1)
                HandleLibraryKey(k);
            else
                MoveContent(k);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    void EnterContent()
    {
        if (slots.Count == 0)
            return;
        area = 1;
        if (selected < 0 || selected >= slots.Count)
            selected = DefaultSelection();
        UpdateFocus();
    }

    void MoveContent(string k)
    {
        if (slots.Count == 0)
            return;
        if (selected < 0 || selected >= slots.Count)
            selected = DefaultSelection();
        var current = slots[selected];
        if (k == "Left" || k == "Right")
        {
            int target = slots.FindIndex(slot => slot.Row == current.Row && slot.Index == current.Index + (k == "Left" ? -1 : 1));
            if (target >= 0)
            {
                selected = target;
                UpdateFocus();
            }
            return;
        }
        if (k != "Up" && k != "Down")
            return;
        var rows = slots.Select(slot => slot.Row).Distinct().OrderBy(row => row).ToList();
        int rowIndex = rows.IndexOf(current.Row) + (k == "Up" ? -1 : 1);
        if (rowIndex < 0)
        {
            area = 0;
            UpdateFocus();
            return;
        }
        if (rowIndex >= rows.Count)
            return;
        int row = rows[rowIndex];
        var members = slots.Where(slot => slot.Row == row).ToList();
        int want = page == 2 ? current.Index : shown.RowMemory.TryGetValue(row, out var remembered) ? remembered : current.Index;
        selected = slots.IndexOf(members[Math.Clamp(want, 0, members.Count - 1)]);
        UpdateFocus();
    }

    void HandleLibraryKey(string key)
    {
        if (library.Count == 0)
        {
            if (key == "Up")
            {
                area = 0;
                UpdateFocus();
            }
            return;
        }
        if (key != "Left" && key != "Right" && key != "Up" && key != "Down")
            return;
        int next = AppLibrary.Move(library.Count, libraryPage * AppLibrary.PageSize + selected, key);
        if (next < 0)
        {
            area = 0;
            UpdateFocus();
            return;
        }
        int nextPage = next / AppLibrary.PageSize;
        selected = next % AppLibrary.PageSize;
        if (nextPage != libraryPage)
        {
            libraryPage = nextPage;
            BuildPage();
        }
        else
            UpdateFocus();
    }

    void Activate()
    {
        if (selected < 0 || selected >= slots.Count)
            return;
        string a = slots[selected].Action;
        notice.Text = "";
        if (a.StartsWith("hdmi:"))
        {
            SelectSource(int.Parse(a.Substring(5), CultureInfo.InvariantCulture));
            return;
        }
        if (a.StartsWith("page:"))
        {
            page = int.Parse(a.Substring(5), CultureInfo.InvariantCulture);
            if (page == 1)
                libraryPage = 0;
            selected = page == 0 ? -1 : 0;
            area = 1;
            BuildPage();
            return;
        }
        if (a.StartsWith("app:"))
        {
            Launch(a.Substring(4));
            return;
        }
        if (a == "controllers")
        {
            Launch("org.tizen.menu", "add-bluetooth-keyboard");
            return;
        }
        if (a == "network")
        {
            Launch("org.tizen.menu", "networksettings");
            return;
        }
        if (a == "volume" || a == "brightness")
        {
            RefreshSettings();
            if (a == "brightness" && !CanEdit(a))
            {
                ShowError("Lysstyrke er ikke tilgjengelig for denne inngangen.");
                return;
            }
            editing = a;
            UpdateFocus();
            return;
        }
        if (a == "game-mode")
        {
            RefreshSettings();
            SetSetting(a, SettingValue(a) == "1" ? "0" : "1");
            return;
        }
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
            if (r == 0)
                r = sound_manager_set_master_mute(n == 1 ? 0 : 1);
            if (r != 0)
                ShowError("Bruk demp-knappen på fjernkontrollen.");
            RefreshSettings();
            UpdateFocus();
            WriteState("mute_changed");
        }
    }

    // ---- Native TV settings & launching --------------------------------------
    void RefreshSettings()
    {
        currentVolume = sound_manager_get_master_volume(out var v) == 0 ? v : -1;
        currentMute = sound_manager_get_master_mute(out var m) == 0 ? m : -1;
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
                brightnessMin = 0;
                brightnessMax = 50;
                brightnessStep = 1;
            }
        }
        catch { }
    }

    string SettingValue(string id) => settingValues.TryGetValue(id, out var v) ? v : "";
    string SettingName(string id) => settingNames.TryGetValue(id, out var v) ? v : "Utilgjengelig";
    bool CanEdit(string id) => settingEnabled.TryGetValue(id, out var enabled) && enabled && settingValues.ContainsKey(id);

    void SetSetting(string id, string value)
    {
        if (!CanEdit(id))
        {
            ShowError("Innstillingen er ikke tilgjengelig for denne inngangen.");
            return;
        }
        bool ok = false;
        try { ok = CSharpSetItemValue(id, value); }
        catch { }
        RefreshSettings();
        UpdateFocus();
        bool verified = ok && SettingValue(id) == value;
        if (!verified)
            ShowError("TV-en kunne ikke bruke innstillingen. Prøv Avansert.");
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
        if (r == 0)
            r = sound_manager_set_master_volume(Math.Max(0, Math.Min(100, n + delta)));
        if (r != 0)
            ShowError("Bruk volumknappene på fjernkontrollen.");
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
        ambient?.SetActive(false);
        int r = connect_source(source);
        if (r < 0)
        {
            ShowError("Kunne ikke bytte inngang. Sjekk tilkoblingen under Avansert.");
            WriteState("source_failed:" + r);
            ambient?.SetActive(page == 0 && resumed);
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
        ambient?.SetActive(false);
        IntPtr c;
        int r = app_control_create(out c);
        if (r != 0)
        {
            ShowError("Kunne ikke åpne appen.");
            ambient?.SetActive(page == 0 && resumed);
            return false;
        }
        watcher?.BeforeExternalLaunch(id);
        try
        {
            r = app_control_set_app_id(c, id);
            if (r == 0)
                r = app_control_set_operation(c, "http://tizen.org/appcontrol/operation/default");
            if (r == 0 && id == "org.tizen.menu")
            {
                if (menuItem != null)
                {
                    r = app_control_add_extra_data(c, "menuitem", menuItem);
                    if (r == 0)
                        r = app_control_add_extra_data(c, "launchoption", "pressed");
                }
                if (r == 0)
                    r = app_control_add_extra_data(c, "__K_EX_FORCE_BOOST", "enable");
                if (r == 0)
                    r = app_control_add_extra_data(c, "__K_SPLASH_SCREEN", "LA_UI_VR_TRANSPARENT");
            }
            if (r == 0)
                r = app_control_send_launch_request(c, IntPtr.Zero, IntPtr.Zero);
            WriteState("launch:" + id + (menuItem == null ? "" : ":" + menuItem) + ":" + r);
            if (r != 0)
            {
                ShowError("Kunne ikke åpne denne siden. Prøv Avansert.");
                ambient?.SetActive(page == 0 && resumed);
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
        if (notice != null)
            notice.Text = text;
    }

    // ---- State, startup setup and optional private QA ------------------------
    // Focus and artwork events are coalesced so key presses never block on file IO.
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
                "\nstyle=stuekino-2.0" +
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
                "\nrecent_keys=" + StateValue(data == null ? "" : string.Join("|", data.RecentKeys.Take(2))) +
                "\nfavorites=" + StateValue(data == null ? "" : string.Join("|", data.FavoriteKeys.Take(MaxFavorites))) +
                "\nweather=" + StateValue(data?.WeatherText) +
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
            if (startupSetupStarted)
                return false;
            startupSetupAttempts++;
            if (data == null || !fontLoaded || data.LastAppResult != 0 || data.Apps.Count == 0 || data.Sources.Count == 0 || slots.Count == 0)
            {
                if (startupSetupAttempts < 8)
                {
                    _ = RefreshDataAsync();
                    return true;
                }
                startupSetupStarted = true;
                _ = NativeDiagnostics.SendStartupAsync(new
                {
                    status = "refused_unhealthy_ui_data",
                    font_loaded = fontLoaded,
                    apps = data?.Apps.Count,
                    sources = data?.Sources.Count,
                    app_result = data?.LastAppResult
                });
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
