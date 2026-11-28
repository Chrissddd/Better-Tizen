// Adapted from Quiet Tizen cf518d7a9278dca7990e27756218258e44044a29.
// Original MIT license and asset/font notices are retained with this build.
using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Linq;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Tizen.Applications;
using Path = System.IO.Path;

public sealed class QuietHome : NUIApplication
{
    static string Root => Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Resource, "quiet-home") + Path.DirectorySeparatorChar;
    static string StateFile => Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "quiet-home-state.txt");
    static string LocalData => Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "quiet-local.json");
    NativeData data; NativeAmbient ambient; NativeHomeWatcher watcher; bool resumed = true; string ambientStatus = "";
    Tizen.NUI.Timer startupSetupTimer; bool startupSetupStarted; int startupSetupAttempts;
    // High-frequency activities (focus moves, artwork decode callbacks) are
    // coalesced so a key press never waits on a synchronous state-file write.
    const int StateCoalesceMilliseconds = 250;
    static readonly HashSet<string> CoalescedActivities = new HashSet<string>(StringComparer.Ordinal) { "focus", "artwork_ready" };
    static readonly int ProcessId = Environment.ProcessId;
    Tizen.NUI.Timer stateTimer; string pendingStateActivity;
    Tizen.NUI.Timer qaTimer; BetterTizen.Diagnostics.OwnWindowCapture qaCapture; bool qaCaptureFinished; int qaPage; long qaWaitStarted;
    TextLabel dateLabel, greetingLabel;
    Tizen.NUI.Timer holdTimer; bool holdPending, holdHandled, suppressEnterRelease;
    bool optionsOpen, movingFavorite; int optionIndex; string optionAction = "", optionName = "";
    readonly List<View> optionViews = new List<View>();
    readonly List<string> optionCommands = new List<string>();
    sealed class RuntimeCard
    {
        public string Name, Action, Description, Asset; public LibraryApp App; public bool Source;
    }
    sealed class Slot
    {
        public View Card, Shadow, FocusRing; public TextLabel Label; public string Name, Action, Description; public int Row, X, Y, W, H;
    }
    sealed class CachedArtwork
    {
        public ImageView Image; public View Parent;
    }
    readonly List<Slot> slots = new List<Slot>();
    readonly List<View> scene = new List<View>();
    readonly Dictionary<string, CachedArtwork> artworkCache = new Dictionary<string, CachedArtwork>();
    readonly Dictionary<string, float> assetAspects = new Dictionary<string, float>();
    View artworkPreloadRoot;
    int artworkViewsCreated, pageArtworkCold;
    List<LibraryApp> library = new List<LibraryApp>();
    int libraryPage;
    string libraryError = "";
    TextLabel clock, notice, detail;
    TextLabel[] tabs;
    Animation focusAnimation;
    bool fontLoaded;
    Tizen.NUI.Timer clockTimer;
    int page, selected, area = 1, lastSource;
    string editing = "";
    long buildMilliseconds;
    int currentVolume, currentMute;
    readonly Dictionary<string, string> settingValues = new Dictionary<string, string>();
    readonly Dictionary<string, string> settingNames = new Dictionary<string, string>();
    readonly Dictionary<string, bool> settingEnabled = new Dictionary<string, bool>();
    double brightnessMin, brightnessMax = 50, brightnessStep = 1;
    string lastKey = "";
    long lastKeyAt;
    // Cinema theme: light text over a dimmed, full-screen Snoopy background.
    readonly Color ink = new Color(0.97f, 0.97f, 0.99f, 1);
    readonly Color muted = new Color(0.70f, 0.73f, 0.81f, 1);
    readonly Color white = new Color(1, 1, 1, 1);
    readonly Color accent = new Color(0.62f, 0.74f, 1f, 1);
    readonly Color onLight = new Color(0.07f, 0.08f, 0.12f, 1);
    readonly Color night = new Color(0.024f, 0.035f, 0.075f, 1);
    readonly Color surface = new Color(0.10f, 0.12f, 0.19f, 1);
    const int Margin = 96, TileWidth = 224, TileHeight = 126, TileTop = 760, MaxHomeTiles = 7;
    static readonly string[] NorwegianDays = { "Søndag", "Mandag", "Tirsdag", "Onsdag", "Torsdag", "Fredag", "Lørdag" };
    static readonly string[] NorwegianMonths = { "januar", "februar", "mars", "april", "mai", "juni", "juli", "august", "september", "oktober", "november", "desember" };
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



    protected override void OnCreate()
    {
        base.OnCreate();
        NativeDiagnostics.Initialize(Tizen.Applications.Application.Current.DirectoryInfo.Resource, Tizen.Applications.Application.Current.ApplicationInfo.ApplicationId);
        watcher = new NativeHomeWatcher(Tizen.Applications.Application.Current.ApplicationInfo.ApplicationId, Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "quiet-watcher-state.json"));
        NativeDiagnostics.WatcherSnapshot = () => watcher.Snapshot();
        try
        {
            fontLoaded = FontClient.Instance.AddCustomFontDirectory(Root + "fonts");
        }
        catch { fontLoaded = false; }
        try
        {
            data = new NativeData(Root, LocalData);
            data.Refresh();
            data.RefreshWeather();
            library = data.Apps;
        }
        catch (Exception ex) { libraryError = ex.Message; throw; }
        ambient = new NativeAmbient(Root + "ambient/", activity => { ambientStatus = activity; WriteState(activity); }, 1920, 1080, 0);
        Window.Default.BackgroundColor = night;
        Window.Default.Title = "Quiet Home";
        Window.Default.KeyEvent += OnKey;
        PreloadArtwork();
        RefreshSource();
        selected = SourceIndex();
        BuildPage();
        clockTimer = new Tizen.NUI.Timer(30000);
        clockTimer.Tick += (s, e) => { RefreshData(); UpdateHeader(); return true; };
        clockTimer.Start();
        holdTimer = new Tizen.NUI.Timer(650);
        holdTimer.Tick += (s, e) => { if (holdPending) { holdHandled = true; OpenOptions(); } return false; };
        WriteState("created");
        NativeDiagnostics.Schedule(StateFile);
        StartPrivateQa();
        StartStartupSetup();
    }
    protected override void OnResume()
    {
        base.OnResume();
        resumed = true;
        watcher?.Lifecycle(true);
        clockTimer?.Start();
        RefreshData();
        RefreshSource();
        if (tabs != null && page == 0)
            BuildPage();
        if (tabs != null && page == 2)
        {
            RefreshSettings();
            UpdateFocus(false);
        }
        ambient?.SetActive(page == 0);
        WriteState("resumed");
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
        ambient?.SetActive(false);
        WriteState("paused");
    }
    protected override void OnTerminate()
    {
        watcher?.Dispose();
        startupSetupTimer?.Stop();
        startupSetupTimer?.Dispose();
        qaTimer?.Stop();
        qaCapture?.Dispose();
        qaTimer?.Dispose();
        FlushState(pendingStateActivity ?? "terminating");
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
            selected = SourceIndex();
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
    int SourceIndex()
    {
        // Home tiles are the first slots on page 0, in HomeTiles() order.
        return Math.Max(0, HomeTiles().FindIndex(tile => tile.Action == "hdmi:" + lastSource));
    }
    void UpdateHeader()
    {
        var now = DateTime.Now;
        if (clock != null)
            clock.Text = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (greetingLabel != null)
            greetingLabel.Text = Greeting(now.Hour).ToUpperInvariant();
        if (dateLabel != null)
        {
            string date = NorwegianDays[(int)now.DayOfWeek] + " " + now.Day + ". " + NorwegianMonths[now.Month - 1];
            dateLabel.Text = string.IsNullOrWhiteSpace(data.WeatherText) ? date : date + "   ·   " + data.WeatherText.ToLowerInvariant() + " i " + data.WeatherCity;
        }
    }
    static string Greeting(int hour) => hour >= 5 && hour < 10 ? "God morgen" : hour >= 10 && hour < 17 ? "God dag" : hour >= 17 && hour < 23 ? "God kveld" : "God natt";
    void RefreshData()
    {
        try
        {
            string previous = SelectedAction();
            bool changed = data.Refresh();
            data.RefreshWeather();
            library = data.Apps;
            RefreshSource();
            if (changed && tabs != null && !optionsOpen && !movingFavorite)
                BuildPage(previous);
        }
        catch (Exception ex) { libraryError = ex.Message; }
    }
    string SelectedAction()
    {
        return selected >= 0 && selected < slots.Count ? slots[selected].Action : "";
    }
    View Add(View v)
    {
        scene.Add(v);
        Window.Default.Add(v);
        return v;
    }
    View Panel(int x, int y, int w, int h, Color color, int radius = 18)
    {
        return Add(new View { Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), BackgroundColor = color, CornerRadius = new Vector4(radius, radius, radius, radius) });
    }
    TextLabel Text(string text, int x, int y, int w, int h, float size, Color color, string face = "Medium")
    {
        return (TextLabel)Add(Label(text, x, y, w, h, size, color, face));
    }
    TextLabel Label(string text, int x, int y, int w, int h, float size, Color color, string face = "Medium")
    {
        return new TextLabel { Text = text, Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), PixelSize = size, FontFamily = "Quiet Inter " + face, TextColor = color, VerticalAlignment = VerticalAlignment.Center };
    }
    void BuildPage(string restoreAction = null)
    {
        CloseOptions();
        ambient?.Detach();
        var stopwatch = Stopwatch.StartNew();
        if (focusAnimation != null)
        {
            focusAnimation.Stop();
            focusAnimation.Dispose();
            focusAnimation = null;
        }
        ParkArtwork();
        pageArtworkCold = 0;
        foreach (var v in scene)
        {
            Window.Default.Remove(v);
            v.Dispose();
        }
        scene.Clear();
        slots.Clear();
        greetingLabel = null;
        dateLabel = null;
        Add(new View { Size2D = new Size2D(1920, 1080), BackgroundColor = night });
        if (page == 0)
        {
            // Full-screen Snoopy as a living wallpaper. The video needs no
            // clipping at 1920x1080; scrims keep the text readable on top.
            var wallpaper = Add(new View { Size2D = new Size2D(1920, 1080) });
            ambient.Attach(wallpaper);
            Add(new View { Size2D = new Size2D(1920, 1080), BackgroundColor = new Color(night.R, night.G, night.B, .22f) });
            Gradient(0, 0, 1320, 1080, false, .82f, 0);
            Gradient(0, 0, 1920, 230, true, .60f, 0);
            Gradient(0, 540, 1920, 540, true, 0, .92f);
        }
        else
            Gradient(0, 0, 1920, 1080, true, 0, 0, new Color(.09f, .11f, .21f, 1), night);
        BuildChrome();
        if (page == 0)
            BuildHome();
        else if (page == 1)
        {
            Text("Apper", Margin, 168, 1100, 96, 72, ink, "Display");
            BuildLibrary();
        }
        else
        {
            Text("Hurtiginnstillinger", Margin, 168, 1400, 96, 72, ink, "Display");
            RefreshSettings();
            SettingsTile("Volum", "volume", "Velg · venstre/høyre justerer", "volume", 0, 0);
            SettingsTile("Lysstyrke", "brightness", "Velg · venstre/høyre justerer", "brightness", 1, 0);
            SettingsTile("Spillmodus", "game-mode", "Velg for å slå av eller på", "game", 2, 0);
            SettingsTile("Innsovning", "sleeptimer", "Velg for å endre tiden", "sleep", 3, 0);
            SettingsTile("Lyd", "mute", "Velg for å dempe lyden", "mute", 0, 1);
            SettingsTile("Kontrollere", "controllers", "DualSense · hold PS + Create", "controller", 1, 1);
            SettingsTile("Nettverk", "network", "Wi-Fi og tilkobling", "network", 2, 1);
            SettingsTile("Avansert", "app:org.tizen.menu", "Alle Samsung-innstillinger", "settings", 3, 1);
        }
        detail = Text("", Margin, 996, 1000, 40, 24, muted);
        notice = Text("", Margin, 1034, 1728, 36, 24, accent);
        string hintText = page == 1 ? (AppLibrary.PageCount(library.Count) <= 1 ? "Tilbake: hjem" : libraryPage + 1 < AppLibrary.PageCount(library.Count) ? "Ned for flere apper · Tilbake: hjem" : "Opp for forrige side · Tilbake: hjem")
            : page == 0 ? "Hold OK for å endre favoritter · Tilbake: " + SourcePort("hdmi:" + lastSource) : "Tilbake: " + SourcePort("hdmi:" + lastSource);
        var hint = Text(hintText, 1920 - Margin - 760, 996, 760, 40, 22, muted);
        hint.HorizontalAlignment = HorizontalAlignment.End;
        if (restoreAction != null)
        {
            int found = slots.FindIndex(slot => slot.Action == restoreAction && slot.Row == (area == 2 ? 1 : 0));
            if (found < 0)
                found = slots.FindIndex(slot => slot.Action == restoreAction);
            if (found >= 0)
            {
                selected = found;
                if (area != 0)
                    area = page == 1 ? 1 : Math.Max(1, slots[found].Row + 1);
            }
        }
        if (area == 2 && Row(1).Count == 0)
            area = 1;
        selected = Math.Max(0, Math.Min(selected, slots.Count - 1));
        UpdateFocus(false);
        buildMilliseconds = stopwatch.ElapsedMilliseconds;
        ambient?.SetActive(page == 0 && resumed);
        WriteState("page_ready");
    }
    // Wordmark, centred pill navigation and clock: the same on every page.
    void BuildChrome()
    {
        Text("quiet", Margin, 62, 300, 56, 38, ink, "Semibold");
        string[] nav = { "Hjem", "Apper", "Innstillinger" };
        int[] widths = { 150, 162, 248 };
        int pad = 8, pillWidth = pad * 2 + widths.Sum(), x = (1920 - pillWidth) / 2;
        Panel(x, 52, pillWidth, 76, new Color(1, 1, 1, .14f), 38);
        tabs = new TextLabel[3];
        int cursor = x + pad;
        for (int i = 0; i < 3; i++)
        {
            tabs[i] = Text(nav[i], cursor, 60, widths[i], 60, 28, ink);
            tabs[i].HorizontalAlignment = HorizontalAlignment.Center;
            tabs[i].CornerRadius = new Vector4(30, 30, 30, 30);
            cursor += widths[i];
        }
        clock = Text("", 1920 - Margin - 300, 62, 300, 56, 40, ink, "Semibold");
        clock.HorizontalAlignment = HorizontalAlignment.End;
        UpdateHeader();
    }
    void BuildHome()
    {
        greetingLabel = Text("", Margin + 4, 286, 900, 40, 26, new Color(1, 1, 1, .86f), "Semibold");
        greetingLabel.CharacterSpacing = 5;
        Text("Velkommen hjem", Margin - 4, 326, 1500, 150, 128, ink, "Display");
        dateLabel = Text("", Margin + 2, 482, 1500, 50, 34, new Color(.90f, .92f, .97f, 1));
        UpdateHeader();
        Text("Favoritter", Margin, 700, 600, 40, 27, ink, "Semibold");
        var tiles = HomeTiles();
        for (int i = 0; i < tiles.Count; i++)
            HomeTile(tiles[i], i, tiles.Count);
    }
    // Favourites (inputs and apps) followed by an "Alle apper" tile, at most seven.
    List<RuntimeCard> HomeTiles()
    {
        var tiles = FavoriteCards().Take(MaxHomeTiles - 1).ToList();
        tiles.Add(new RuntimeCard { Name = "Alle apper", Action = "page:1", Description = library.Count(app => !app.Utility) + " apper på TV-en" });
        return tiles;
    }
    void HomeTile(RuntimeCard tile, int n, int count)
    {
        int gap = (1920 - 2 * Margin - MaxHomeTiles * TileWidth) / (MaxHomeTiles - 1);
        int x = Margin + n * (TileWidth + gap), w = TileWidth, h = TileHeight;
        var card = Panel(x + w / 2, TileTop + h / 2, w, h, surface, 20);
        card.PivotPoint = new Position(.5f, .5f, .5f);
        card.PositionUsesPivotPoint = true;
        card.BoxShadow = new Shadow(28, new Color(0, 0, 0, .55f), new Vector2(0, 12), new Vector2(0, 0));
        var art = tile.App ?? (tile.Action.StartsWith("app:") ? library.Find(a => "app:" + a.Id == tile.Action) : null);
        if (tile.Action == "page:1")
        {
            card.BackgroundColor = new Color(1, 1, 1, .16f);
            for (int i = 0; i < 9; i++)
                card.Add(new View { Position2D = new Position2D(w / 2 - 26 + (i % 3) * 20, h / 2 - 26 + (i / 3) * 20), Size2D = new Size2D(12, 12), BackgroundColor = white, CornerRadius = new Vector4(6, 6, 6, 6) });
        }
        else if (art != null)
        {
            card.BackgroundColor = HexColor(art.Background);
            AddAppArtwork(card, art, w, h);
        }
        else
        {
            var name = Label(tile.Name, 14, 0, w - 28, h, 28, ink, "Semibold");
            name.HorizontalAlignment = HorizontalAlignment.Center;
            card.Add(name);
        }
        var label = Text(tile.Name, x - 24, TileTop + h + 20, w + 48, 40, 25, muted);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        slots.Add(new Slot { Card = card, Label = label, Name = tile.Name, Action = tile.Action, Description = tile.Description, Row = 0, X = x, Y = TileTop, W = w, H = h });
    }
    // Linear gradient from `from` to `to` (or the night colour at two alphas).
    View Gradient(int x, int y, int w, int h, bool vertical, float alphaFrom, float alphaTo, Color from = null, Color to = null)
    {
        from = from ?? new Color(night.R, night.G, night.B, alphaFrom);
        to = to ?? new Color(night.R, night.G, night.B, alphaTo);
        var map = new PropertyMap();
        map.Add(Visual.Property.Type, new PropertyValue((int)Visual.Type.Gradient));
        map.Add(GradientVisualProperty.StartPosition, new PropertyValue(vertical ? new Vector2(0, -.5f) : new Vector2(-.5f, 0)));
        map.Add(GradientVisualProperty.EndPosition, new PropertyValue(vertical ? new Vector2(0, .5f) : new Vector2(.5f, 0)));
        var offsets = new PropertyArray();
        offsets.Add(new PropertyValue(0f));
        offsets.Add(new PropertyValue(1f));
        map.Add(GradientVisualProperty.StopOffset, new PropertyValue(offsets));
        var colors = new PropertyArray();
        colors.Add(new PropertyValue(new Vector4(from.R, from.G, from.B, from.A)));
        colors.Add(new PropertyValue(new Vector4(to.R, to.G, to.B, to.A)));
        map.Add(GradientVisualProperty.StopColor, new PropertyValue(colors));
        return Add(new View { Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), Background = map });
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
            string asset = lower.Contains("playstation") || lower.Contains("ps5") ? "feature-ps5.svg" : lower.Contains("nintendo") || lower.Contains("switch") ? "feature-switch.svg" : "feature-hdmi.svg";
            LibraryApp brand = null;
            if (lower.Contains("apple") && lower.Contains("tv"))
                brand = new LibraryApp { Id = action, Name = name, Asset = "brands/appletv.svg", Fit = "contain", Background = "#171717", Width = 24, Height = 24 };
            else if (lower.Contains("playstation") || lower.Contains("ps5"))
                brand = new LibraryApp { Id = action, Name = name, Asset = "brands/playstation5.svg", Fit = "contain", Background = "#3346B5", Width = 24, Height = 6 };
            return new RuntimeCard { Name = name, Action = action, Description = "HDMI " + source.Port + " · " + (source.Connected ? "Tilkoblet" : "Hvilemodus"), Asset = asset, Source = true, App = brand };
        }
        if (action.StartsWith("app:"))
        {
            var app = library.FirstOrDefault(item => item.Id == action.Substring(4));
            if (app != null)
                return new RuntimeCard { Name = app.Name, Action = action, Description = "Installert på TV-en", Asset = app.Asset, App = app };
        }
        return null;
    }
    string SourcePort(string action)
    {
        int id;
        var source = action.StartsWith("hdmi:") && int.TryParse(action.Substring(5), out id) ? data.Sources.FirstOrDefault(item => item.Id == id) : null;
        return source == null ? "inngang" : "HDMI " + source.Port;
    }
    List<RuntimeCard> FavoriteCards()
    {
        return data.FavoriteKeys.Select(ResolveCard).Where(item => item != null).ToList();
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
        if (favorite)
            optionCommands.Add("move");
        optionCommands.Add("cancel");
        AddOptionView(new View { Size2D = new Size2D(1920, 1080), BackgroundColor = new Color(night.R, night.G, night.B, .72f) });
        var panel = new View { Position2D = new Position2D(580, 265), Size2D = new Size2D(760, 545), BackgroundColor = surface, CornerRadius = new Vector4(32, 32, 32, 32), BoxShadow = new Shadow(60, new Color(0, 0, 0, .6f), new Vector2(0, 24), new Vector2(0, 0)) };
        panel.Add(Label(optionName, 42, 30, 680, 65, 38, ink, "Display"));
        panel.Add(Label("Favorittene lagres på denne TV-en.", 42, 98, 680, 40, 22, muted));
        for (int i = 0; i < optionCommands.Count; i++)
        {
            string command = optionCommands[i], name = command == "pin" ? (favorite ? "Fjern fra favoritter" : "Legg til i favoritter") : command == "move" ? "Flytt favoritt" : "Avbryt";
            var row = new View { Position2D = new Position2D(40, 165 + i * 100), Size2D = new Size2D(680, 78), BackgroundColor = i == optionIndex ? white : new Color(1, 1, 1, .08f), CornerRadius = new Vector4(39, 39, 39, 39) };
            row.Add(Label(name, 30, 10, 620, 58, 26, i == optionIndex ? onLight : ink, "Semibold"));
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
        if (key == "XF86Back" || key == "Back" || key == "Escape")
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
            data.ToggleFavorite(action);
            BuildPage(action);
        }
        if (command == "move")
        {
            movingFavorite = true;
            BuildPage(action);
            notice.Text = "Venstre/høyre flytter · OK eller Tilbake for å fullføre";
        }
    }
    void HandleMoveKey(string key)
    {
        if (key == "Left" || key == "Right")
        {
            data.MoveFavorite(optionAction, key == "Left" ? -1 : 1);
            BuildPage(optionAction);
            notice.Text = "Venstre/høyre flytter · OK eller Tilbake for å fullføre";
        }
        else if (key == "Return" || key == "KP_Enter" || key == "XF86Back" || key == "Back" || key == "Escape")
        {
            movingFavorite = false;
            if (key == "Return" || key == "KP_Enter")
                suppressEnterRelease = true;
            BuildPage(optionAction);
        }
    }
    void BuildLibrary()
    {
        if (library.Count == 0)
        {
            Text("Fant ingen apper.", Margin, 320, 1500, 70, 34, ink);
            return;
        }
        libraryPage = Math.Clamp(libraryPage, 0, AppLibrary.PageCount(library.Count) - 1);
        int start = libraryPage * AppLibrary.PageSize, count = AppLibrary.VisibleCount(library.Count, libraryPage);
        for (int i = 0; i < count; i++)
        {
            var app = library[start + i];
            int x = Margin + (i % 5) * 352, y = 290 + (i / 5) * 230, w = 320, h = 180;
            View shadow = null;
            var card = Panel(x + w / 2, y + h / 2, w, h, HexColor(app.Background), 18);
            card.BoxShadow = new Shadow(26, new Color(0, 0, 0, .5f), new Vector2(0, 10), new Vector2(0, 0));
            card.PivotPoint = new Position(.5f, .5f, .5f);
            card.PositionUsesPivotPoint = true;
            AddAppArtwork(card, app, w, h);
            var ring = new View { Size2D = new Size2D(w, h), BackgroundColor = new Color(0, 0, 0, 0), CornerRadius = new Vector4(18, 18, 18, 18), BorderlineWidth = 4, BorderlineColor = white, Opacity = 0 };
            card.Add(ring);
            var label = Text(app.Name, x, y + h + 14, w, 38, 26, muted);
            slots.Add(new Slot { Card = card, Shadow = shadow, FocusRing = ring, Label = label, Name = app.Name, Action = "app:" + app.Id, Description = app.Description, Row = i / 5, X = x, Y = y, W = w, H = h });
        }
        var total = Text(library.FindAll(a => !a.Utility).Count + " apper", 1920 - Margin - 500, 200, 500, 40, 26, muted);
        total.HorizontalAlignment = HorizontalAlignment.End;
        if (AppLibrary.PageCount(library.Count) > 1)
        {
            var pages = Text("Side " + (libraryPage + 1) + " av " + AppLibrary.PageCount(library.Count), 1920 - Margin - 500, 236, 500, 34, 22, muted);
            pages.HorizontalAlignment = HorizontalAlignment.End;
        }
    }
    Color HexColor(string hex)
    {
        try
        {
            int n = Convert.ToInt32(hex.TrimStart('#'), 16);
            return new Color(((n >> 16) & 255) / 255f, ((n >> 8) & 255) / 255f, (n & 255) / 255f, 1);
        }
        catch { return white; }
    }
    void AddAppArtwork(View card, LibraryApp app, int w, int h)
    {
        if (string.IsNullOrWhiteSpace(app.Asset))
        {
            var name = Label(app.Name, 20, 0, w - 40, h, Math.Min(29, h / 4), onLight, "Semibold");
            name.HorizontalAlignment = HorizontalAlignment.Center;
            card.Add(name);
            return;
        }
        if (app.Id.StartsWith("hdmi:") && app.Asset == "brands/playstation5.svg")
        {
            card.Add(new ImageView { ResourceUrl = Root + "brands/source-playstation-bg.svg", Size2D = new Size2D(w, h) });
            if (h > 300)
            {
                AddBrandImage(card, "brands/playstation.svg", w / 2 - 54, h / 2 - 96, 108, 108);
                AddBrandImage(card, "brands/playstation5.svg", w / 2 - 116, h / 2 + 43, 232, 58);
            }
            else
            {
                // Symbol + wordmark, scaled down to fit narrow home tiles and centred.
                float k = Math.Min(1f, (w - 40f) / (52 + 17 + 144));
                int icon = (int)(52 * k), gap = (int)(17 * k), word = (int)(144 * k), wordHeight = (int)(36 * k), left = (w - icon - gap - word) / 2;
                AddBrandImage(card, "brands/playstation.svg", left, h / 2 - icon / 2, icon, icon);
                AddBrandImage(card, "brands/playstation5.svg", left + icon + gap, h / 2 - wordHeight / 2, word, wordHeight);
            }
            return;
        }
        if (app.Name.IndexOf("stremio", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            if (h > 300)
            {
                AddBrandImage(card, app.Asset, w / 2 - 49, h / 2 - 96, 98, 98);
                var wordmark = Label("stremio", 10, h / 2 + 27, w - 20, 58, 38, white, "Semibold");
                wordmark.HorizontalAlignment = HorizontalAlignment.Center;
                card.Add(wordmark);
            }
            else
            {
                int side = h < 150 ? 43 : 57;
                int total = side + 16 + (h < 150 ? 120 : 145), left = (w - total) / 2;
                AddBrandImage(card, app.Asset, left, h / 2 - side / 2, side, side);
                card.Add(Label("stremio", left + side + 16, h / 2 - 23, total - side - 16, 46, h < 150 ? 27 : 31, white, "Semibold"));
            }
            return;
        }
        if (!app.Utility)
        {
            var cached = GetArtwork(app, w, h);
            if (cached.Image.LoadingStatus != ImageView.LoadingStatusType.Ready)
                pageArtworkCold++;
            cached.Parent.Remove(cached.Image);
            card.Add(cached.Image);
            cached.Parent = card;
        }
        if (app.Utility)
        {
            card.Add(new View { Position2D = new Position2D(w / 2 - 28, h / 2 - 2), Size2D = new Size2D(56, 4), BackgroundColor = onLight });
            card.Add(new View { Position2D = new Position2D(w / 2 - 2, h / 2 - 28), Size2D = new Size2D(4, 56), BackgroundColor = onLight });
        }
    }
    void PreloadArtwork()
    {
        // Keep the real image views alive on the scene; moving between pages never
        // destroys their decoded textures. The zero-opacity parent is never drawn.
        artworkPreloadRoot = new View { Size2D = new Size2D(1920, 1080), Opacity = 0 };
        Window.Default.Add(artworkPreloadRoot);
        foreach (var app in library)
            if (!app.Utility && !string.IsNullOrWhiteSpace(app.Asset))
                GetArtwork(app, 328, 184);
        foreach (var id in new[] { "org.tizen.netflix-app", "com.samsung.tv.cobalt-yt", "org.tizen.primevideo" })
        {
            var app = library.Find(a => a.Id == id);
            if (app != null && !string.IsNullOrWhiteSpace(app.Asset))
                GetArtwork(app, 253, 126);
        }
    }
    void AddBrandImage(View parent, string asset, int x, int y, int width, int height)
    {
        var image = new ImageView { Position2D = new Position2D(x, y), Size2D = new Size2D(width, height), DesiredWidth = width * 2, DesiredHeight = height * 2, FittingMode = FittingModeType.ShrinkToFit, SamplingMode = SamplingModeType.BoxThenLanczos };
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
                        int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19], height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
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
        bool cover = app.Fit == "cover", full = cover || app.Fit == "contain-full";
        int iw = full ? w : Math.Min(w - 54, 240), ih = full ? h : Math.Min(h - 40, h > 300 ? 116 : 86);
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
            iw = Math.Min(w - 50, h > 300 ? 230 : 175);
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
            CornerRadius = new Vector4(18, 18, 18, 18)
        };
        if (crop != null)
            image.PixelArea = new RelativeVector4(crop[0], crop[1], crop[2], crop[3]);
        cached = new CachedArtwork { Image = image, Parent = artworkPreloadRoot };
        artworkCache.Add(key, cached);
        artworkViewsCreated++;
        image.ResourceReady += (s, e) => WriteState("artwork_ready");
        artworkPreloadRoot.Add(image);
        image.ResourceUrl = Root + app.Asset;
        return cached;
    }
    void ParkArtwork()
    {
        foreach (var cached in artworkCache.Values)
            if (cached.Parent != artworkPreloadRoot)
            {
                cached.Parent.Remove(cached.Image);
                artworkPreloadRoot.Add(cached.Image);
                cached.Parent = artworkPreloadRoot;
            }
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
    void SettingsTile(string name, string action, string description, string icon, int column, int row)
    {
        int x = Margin + column * 440, y = 300 + row * 330, w = 408, h = 286;
        var card = Panel(x + w / 2, y + h / 2, w, h, new Color(0, 0, 0, 0), 24);
        card.PivotPoint = new Position(.5f, .5f, .5f);
        card.PositionUsesPivotPoint = true;
        card.Add(new ImageView { ResourceUrl = Root + "quick-" + icon + ".svg", Size2D = new Size2D(w, h) });
        card.Add(Label(name, 26, 25, 348, 42, 29, white, "Semibold"));
        var value = Label("", 26, 151, 358, 56, 38, white, "Display");
        card.Add(value);
        card.Add(Label(description, 26, 226, 370, 34, 20, new Color(.95f, .96f, 1, 1)));
        slots.Add(new Slot { Card = card, Label = value, Name = name, Action = action, Description = description, Row = row, X = x, Y = y, W = w, H = h });
    }
    List<int> Row(int row)
    {
        var r = new List<int>();
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].Row == row)
                r.Add(i);
        return r;
    }
    void UpdateFocus(bool animate = true)
    {
        if (focusAnimation != null)
        {
            focusAnimation.Stop();
            focusAnimation.Dispose();
            focusAnimation = null;
        }
        if (animate)
            focusAnimation = new Animation(200);
        for (int i = 0; i < 3; i++)
        {
            bool current = i == page;
            // Current page: solid white pill while the menu has focus, soft glass otherwise.
            tabs[i].BackgroundColor = current ? (area == 0 ? white : new Color(1, 1, 1, .20f)) : new Color(0, 0, 0, 0);
            tabs[i].TextColor = current && area == 0 ? onLight : current ? ink : new Color(1, 1, 1, .72f);
            tabs[i].FontFamily = "Quiet Inter " + (current ? "Semibold" : "Medium");
        }
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            bool f = area != 0 && selected == i;
            float scale = f ? (page == 0 ? 1.14f : page == 1 ? 1.06f : 1.04f) : 1;
            s.Card.BorderlineWidth = f && page != 2 ? 4 : 0;
            s.Card.BorderlineColor = white;
            if (page == 0)
                s.Card.BoxShadow = f ? new Shadow(44, new Color(0, 0, 0, .7f), new Vector2(0, 18), new Vector2(0, 0)) : new Shadow(28, new Color(0, 0, 0, .55f), new Vector2(0, 12), new Vector2(0, 0));
            var pos = new Position(s.X + s.W / 2f, s.Y + s.H / 2f - (f && page == 0 ? 8 : f && page == 1 ? 5 : 0), 0);
            if (animate)
            {
                focusAnimation.AnimateTo(s.Card, "Scale", new Vector3(scale, scale, 1));
                focusAnimation.AnimateTo(s.Card, "Position", pos);
            }
            else
            {
                s.Card.Scale = new Vector3(scale, scale, 1);
                s.Card.Position = pos;
            }
            if (s.Shadow != null)
                s.Shadow.Opacity = f ? 1 : .55f;
            if (s.FocusRing != null)
                s.FocusRing.Opacity = f ? 1 : 0;
            if (s.Label != null && page != 2)
            {
                s.Label.FontFamily = "Quiet Inter " + (f ? "Semibold" : "Medium");
                s.Label.TextColor = f ? ink : muted;
                if (page == 0)
                    s.Label.Position = new Position(s.Label.Position.X, TileTop + TileHeight + (f ? 30 : 20), 0);
            }
            if (f)
                s.Card.RaiseToTop();
        }
        if (focusAnimation != null)
            focusAnimation.Play();
        bool onTile = area != 0 && selected >= 0 && selected < slots.Count;
        detail.Text = onTile && page != 2 ? slots[selected].Description : "";
        if (page == 2)
        {
            slots[0].Label.Text = currentVolume < 0 ? "Ikke tilgjengelig" : currentVolume.ToString();
            slots[1].Label.Text = SettingName("brightness");
            slots[2].Label.Text = SettingName("game-mode");
            slots[3].Label.Text = SettingName("sleeptimer");
            slots[4].Label.Text = currentMute < 0 ? "Ikke tilgjengelig" : currentMute == 1 ? "Lyd av" : "Lyd på";
            slots[5].Label.Text = "Koble til";
            slots[6].Label.Text = "Tilkoblinger";
            slots[7].Label.Text = "Flere valg";
            detail.Text = "Dine daglige kontroller";
        }
        if (editing != "")
            detail.Text = "Venstre/høyre justerer " + (editing == "volume" ? "volum" : "lysstyrke") + " · OK eller Tilbake for å fullføre";
        WriteState("focus");
    }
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
                CancelHold();
                movingFavorite = false;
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
                        {
                            area = 1;
                            selected = 0;
                            UpdateFocus();
                        }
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
        if (k == lastKey && now - lastKeyAt < 180)
            return;
        lastKey = k;
        lastKeyAt = now;
        try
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
            if (page == 1 && HandleLibraryKey(k))
                return;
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
                else if (k == "Return" || k == "KP_Enter" || k == "XF86Back" || k == "Back" || k == "Escape")
                {
                    editing = "";
                    UpdateFocus();
                }
                return;
            }
            if (k == "Up")
            {
                if (area == 2)
                {
                    int col = Row(1).IndexOf(selected);
                    area = 1;
                    selected = Row(0)[page == 2 ? col : 0];
                }
                else if (area == 1)
                    area = 0;
                UpdateFocus();
            }
            else if (k == "Down")
            {
                if (area == 0 && Row(0).Count > 0)
                {
                    area = 1;
                    selected = page == 0 ? Row(0)[Math.Min(SourceIndex(), Row(0).Count - 1)] : Row(0)[0];
                }
                else if (area == 1 && Row(1).Count > 0)
                {
                    int col = Row(0).IndexOf(selected);
                    area = 2;
                    selected = Row(1)[page == 2 ? Math.Max(0, Math.Min(col, Row(1).Count - 1)) : 0];
                }
                UpdateFocus();
            }
            else if (k == "Left" || k == "Right")
            {
                int d = k == "Left" ? -1 : 1;
                if (area == 0)
                {
                    int next = page + d;
                    if (next >= 0 && next <= 2)
                    {
                        page = next;
                        selected = page == 0 ? SourceIndex() : 0;
                        BuildPage();
                    }
                }
                else
                {
                    // Stop at the row ends instead of wrapping around.
                    var r = Row(area - 1);
                    int n = r.IndexOf(selected) + d;
                    if (n >= 0 && n < r.Count)
                    {
                        selected = r[n];
                        UpdateFocus();
                    }
                }
            }
            else if (k == "Return" || k == "KP_Enter")
            {
                if (area == 0)
                {
                    area = 1;
                    selected = 0;
                    UpdateFocus();
                }
                else
                    Activate();
            }
            else if (k == "XF86Back" || k == "Back" || k == "Escape" || k == "XF86Exit")
                SelectSource(lastSource);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }
    bool HandleLibraryKey(string key)
    {
        if (key == "XF86Back" || key == "Back" || key == "Escape" || key == "XF86Exit")
        {
            Home("apps_back");
            return true;
        }
        if (library.Count == 0)
            return key == "Up" || key == "Down";
        if (area == 0 && key == "Down")
        {
            area = 1;
            selected = 0;
            UpdateFocus();
            return true;
        }
        if (area != 1)
            return false;
        if (key == "Left" || key == "Right" || key == "Up" || key == "Down")
        {
            int next = AppLibrary.Move(library.Count, libraryPage * AppLibrary.PageSize + selected, key);
            if (next < 0)
            {
                area = 0;
                UpdateFocus();
                return true;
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
            return true;
        }
        return false;
    }
    void Activate()
    {
        string a = slots[selected].Action;
        notice.Text = "";
        if (a.StartsWith("hdmi:"))
        {
            SelectSource(int.Parse(a.Substring(5)));
            return;
        }
        if (a.StartsWith("page:"))
        {
            page = int.Parse(a.Substring(5));
            selected = page == 0 ? SourceIndex() : 0;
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
                SetSetting(a, ((n + 1) % 5).ToString());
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
            catch { settingValues.Remove(id); settingNames.Remove(id); settingEnabled[id] = false; }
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
    string SettingValue(string id)
    {
        return settingValues.TryGetValue(id, out var v) ? v : "";
    }
    string SettingName(string id)
    {
        return settingNames.TryGetValue(id, out var v) ? v : "Ikke tilgjengelig";
    }
    bool CanEdit(string id)
    {
        return settingEnabled.TryGetValue(id, out var enabled) && enabled && settingValues.ContainsKey(id);
    }
    void SetSetting(string id, string value)
    {
        if (!CanEdit(id))
        {
            ShowError("Innstillingen er ikke tilgjengelig for denne inngangen.");
            return;
        }
        bool ok = false;
        try
        {
            ok = CSharpSetItemValue(id, value);
        }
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
            }
            watcher?.ExternalLaunchCompleted(id, r == 0);
            return r == 0;
        }
        finally { app_control_destroy(c); }
    }
    void ShowError(string text)
    {
        notice.Text = text;
    }
    void WriteState(string activity)
    {
        if (!CoalescedActivities.Contains(activity))
        {
            FlushState(activity);
            return;
        }
        pendingStateActivity = activity;
        if (stateTimer == null)
        {
            stateTimer = new Tizen.NUI.Timer(StateCoalesceMilliseconds);
            stateTimer.Tick += (sender, args) =>
            {
                if (pendingStateActivity != null)
                    FlushState(pendingStateActivity);
                return false;
            };
        }
        if (!stateTimer.IsRunning())
            stateTimer.Start();
    }
    void FlushState(string activity)
    {
        pendingStateActivity = null;
        stateTimer?.Stop();
        try
        {
            File.WriteAllText(StateFile, DateTime.UtcNow.ToString("o") + "\npage=" + page + "\nselected=" + selected + "\narea=" + area + "\nactivity=" + activity + "\nkey=" + lastKey + "\nfont_loaded=" + fontLoaded + "\nstyle=cinema\nbuild_ms=" + buildMilliseconds + "\nlibrary_page=" + libraryPage + "\nlibrary_count=" + library.Count + "\nlibrary_error=" + libraryError + "\nselected_name=" + (selected >= 0 && selected < slots.Count ? slots[selected].Name : "") + "\nartwork_cached=" + artworkCache.Count + "\nartwork_ready=" + ArtworkReadyCount() + "\nartwork_pending=" + ArtworkPending() + "\nartwork_views_created=" + artworkViewsCreated + "\npage_artwork_cold=" + pageArtworkCold + "\nprocess_id=" + ProcessId + "\nediting=" + editing + "\nvolume=" + currentVolume + "\nmute=" + currentMute + "\nbrightness=" + SettingValue("brightness") + "\ngame-mode=" + SettingValue("game-mode") + "\nsleeptimer=" + SettingValue("sleeptimer") + "\ndata_error=" + StateValue(data?.LastError) + "\nsources=" + StateValue(data == null ? "" : string.Join("|", data.Sources.Select(source => source.Action + ":" + source.Name + ":" + (source.Connected ? "connected" : "idle")))) + "\nrecent_keys=" + StateValue(data == null ? "" : string.Join("|", data.RecentKeys.Take(2))) + "\nright_cards=" + StateValue(data == null ? "" : string.Join("|", HomeTiles().Select(card => card.Name + ":" + card.Action))) + "\nweather=" + StateValue(data?.WeatherText) + "\nambient=" + StateValue(ambientStatus) + "\n");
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
                    RefreshData();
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
            _ = System.Threading.Tasks.Task.Run(async () => { var setup = await NativeStartup.ConfigureAsync(ownId, ownData); await NativeDiagnostics.SendStartupAsync(setup); });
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
            qaCapture = BetterTizen.Diagnostics.OwnWindowCapture.Start(Window.Default, Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "diagnostics", name), (png, error) => { qaCaptureFinished = true; _ = NativeDiagnostics.SendCaptureAsync(name, png, error); });
        }
        catch (Exception error) { _ = NativeDiagnostics.SendCaptureAsync(name, null, error.GetType().Name + ": " + error.Message); return AdvancePrivateQa(); }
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
            _ = NativeDiagnostics.SendAsync("qa_complete", File.Exists(StateFile) ? File.ReadAllText(StateFile) : "");
            return false;
        }
        page = qaPage;
        area = 0;
        selected = 0;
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
        catch (Exception error) { NativeDiagnostics.SendAsync("fatal", error.ToString()).GetAwaiter().GetResult(); throw; }
    }
}
