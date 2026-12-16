using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Path = System.IO.Path;

// A single composited decoder sits behind a matching, preloaded Snoopy still.
// The still is only uncovered after the native player's position advances.
// Do not replace DALi's decoded-frame callback: it owns texture presentation.
// Each clip loops three times, then rotates to the next clip in a shuffled order.
public sealed class NativeAmbient : IDisposable
{
    // The movie must stay inside its bounds: the TV's hardware video plane ignores
    // DALi clipping, so an oversized VideoView spills over the UI (seen on QN85F).
    // At 16:9 (the full-screen 1920x1080 home wallpaper) the movie fills the exact
    // frame and no letterbox backdrop is created.
    const int LoopsPerClip = 3;
    // Upper bounds when a loop cannot be observed (position API missing).
    const long MaxClipMs = 10 * 60 * 1000, BlindClipMs = 90 * 1000;
    readonly int Width, Height, VideoWidth, VideoHeight, VideoLeft, VideoTop;
    readonly int BackdropDecodeWidth, BackdropDecodeHeight;
    readonly float HeroCornerRadius;
    readonly List<ImageView> backdrops = new List<ImageView>();
    readonly View backdropLayer, videoLayer, posterLayer;
    readonly Action<string> log;
    readonly Func<bool> canPlay;
    readonly Random random = new Random();
    readonly List<int> order = new List<int>();
    readonly List<string> videos = new List<string>();
    readonly List<ImageView> posters = new List<ImageView>();
    readonly View root;
    readonly Tizen.NUI.Timer timer;
    readonly Stopwatch clock = new Stopwatch();
    View parent;
    VideoView video;
    int current = -1, requested = -1, shownPoster = -1;
    int loops, lastPosition;
    long lastLoopAt, clipStarted;
    bool active, disposed, uncovered, finished, finishedPending, nativeUnavailable;

    [DllImport("libcapi-media-player.so.0", CallingConvention = CallingConvention.Cdecl)]
    static extern int player_get_play_position(IntPtr player, out int milliseconds);

    public NativeAmbient(string mediaRoot, Action<string> log = null, int width = 1040, int height = 442, float cornerRadius = 20, Func<bool> canPlay = null)
    {
        this.log = log;
        this.canPlay = canPlay;
        Width = width;
        Height = height;
        HeroCornerRadius = cornerRadius;
        // Contain the 16:9 movie: full height when the area is wider, full width otherwise.
        if (width * 9 >= height * 16)
        {
            VideoHeight = height;
            VideoWidth = (int)Math.Round(height * 16 / 9.0);
        }
        else
        {
            VideoWidth = width;
            VideoHeight = (int)Math.Round(width * 9 / 16.0);
        }
        VideoLeft = (width - VideoWidth) / 2;
        VideoTop = (height - VideoHeight) / 2;
        BackdropDecodeWidth = 48;
        BackdropDecodeHeight = Math.Max(1, (int)Math.Round(48.0 * height / width));
        bool letterboxed = VideoLeft > 0 || VideoTop > 0;
        int posterDecodeWidth = Math.Min(VideoWidth, 1280);
        int posterDecodeHeight = Math.Min(VideoHeight, 720);
        root = new View
        {
            Size2D = new Size2D(Width, Height),
            BackgroundColor = new Color(.027f, .035f, .059f, 1),
            ClippingMode = ClippingModeType.ClipChildren,
            CornerRadius = new Vector4(HeroCornerRadius, HeroCornerRadius, HeroCornerRadius, HeroCornerRadius)
        };
        // Bottom to top: optional blurred backdrop, dimming, movie, matching still.
        backdropLayer = new View { Size2D = new Size2D(Width, Height) };
        videoLayer = new View { Size2D = new Size2D(Width, Height) };
        posterLayer = new View { Size2D = new Size2D(Width, Height) };
        root.Add(backdropLayer);
        if (letterboxed)
            root.Add(new View { Size2D = new Size2D(Width, Height), BackgroundColor = new Color(.02f, .03f, .06f, .45f), CornerRadius = new Vector4(HeroCornerRadius, HeroCornerRadius, HeroCornerRadius, HeroCornerRadius) });
        root.Add(videoLayer);
        root.Add(posterLayer);
        foreach (var name in new[] { "cards", "sleep", "cinema", "space", "football", "records", "cardtower", "painting", "stargazing", "stage" })
        {
            var movie = Path.Combine(mediaRoot, "snoopy-" + name + ".mp4");
            var still = Path.Combine(mediaRoot, "snoopy-" + name + ".jpg");
            if (!File.Exists(movie) || !File.Exists(still)) { continue; }
            videos.Add(movie);
            if (letterboxed)
            {
                var backdrop = new ImageView
                {
                    Position2D = new Position2D(0, 0),
                    Size2D = new Size2D(Width, Height),
                    CornerRadius = new Vector4(HeroCornerRadius, HeroCornerRadius, HeroCornerRadius, HeroCornerRadius),
                    WidthResizePolicy = ResizePolicyType.Fixed,
                    HeightResizePolicy = ResizePolicyType.Fixed,
                    DesiredWidth = BackdropDecodeWidth,
                    DesiredHeight = BackdropDecodeHeight,
                    FittingMode = FittingModeType.ScaleToFill,
                    SamplingMode = SamplingModeType.Box,
                    ReleasePolicy = ReleasePolicyType.Never,
                    Opacity = 0
                };
                backdropLayer.Add(backdrop);
                backdrop.ResourceUrl = still;
                backdrops.Add(backdrop);
            }
            var poster = new ImageView
            {
                Position2D = new Position2D(VideoLeft, VideoTop),
                Size2D = new Size2D(VideoWidth, VideoHeight),
                WidthResizePolicy = ResizePolicyType.Fixed,
                HeightResizePolicy = ResizePolicyType.Fixed,
                DesiredWidth = posterDecodeWidth,
                DesiredHeight = posterDecodeHeight,
                FittingMode = FittingModeType.ShrinkToFit,
                ReleasePolicy = ReleasePolicyType.Never,
                Opacity = 0
            };
            posterLayer.Add(poster);
            poster.ResourceUrl = still;
            posters.Add(poster);
        }
        timer = new Tizen.NUI.Timer(100);
        timer.Tick += (sender, args) => Tick();
        if (posters.Count > 0)
        {
            current = random.Next(posters.Count);
            ShowPoster(current);
        }
        Write("ambient ready: " + videos.Count + " local variants");
    }

    public bool HasMedia => videos.Count > 0;

    // Shuffled rotation that never repeats the clip that just played.
    int NextClip()
    {
        if (videos.Count <= 1) { return 0; }
        if (order.Count == 0)
        {
            for (var i = 0; i < videos.Count; i++) { if (i != current) { order.Add(i); } }
            for (var i = order.Count - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (order[i], order[j]) = (order[j], order[i]);
            }
        }
        var next = order[0];
        order.RemoveAt(0);
        return next;
    }

    bool SafeCanPlay()
    {
        try { return canPlay == null || canPlay(); }
        catch { return false; }
    }

    public void Attach(View hero)
    {
        if (disposed || hero == null) { return; }
        if (!ReferenceEquals(parent, hero))
        {
            if (parent != null) { parent.Remove(root); }
            parent = hero;
            parent.Add(root);
            root.LowerToBottom();
        }
        if (active && SafeCanPlay()) { Start(); }
        else if (active) { active = false; timer.Stop(); ReleaseVideo(); }
    }

    // Call before disposing a page's hero. Cached stills and the same decoder
    // survive a home-page rebuild rather than becoming children of a dead view.
    public void Detach()
    {
        if (disposed) { return; }
        if (parent != null) { parent.Remove(root); parent = null; }
    }

    public void SetActive(bool value)
    {
        if (disposed) { return; }
        active = value && SafeCanPlay();
        if (active && parent != null) { Start(); }
        else { timer.Stop(); ReleaseVideo(); }
    }

    void Start()
    {
        if (videos.Count == 0 || parent == null || !SafeCanPlay())
        {
            active = false;
            timer.Stop();
            ReleaseVideo();
            return;
        }
        if (!clock.IsRunning) { clock.Start(); }
        if (video == null && requested < 0) { Request(current < 0 ? random.Next(videos.Count) : current); }
        timer.Start();
    }

    void Request(int index)
    {
        if (videos.Count == 0) { return; }
        requested = (index + videos.Count) % videos.Count;
        // Keep an existing Snoopy image covering the old player while another
        // poster loads. There is no mountain/background layer in this component.
        if (shownPoster >= 0) { posters[shownPoster].Opacity = 1; }
        uncovered = false;
        finished = false;
        finishedPending = false;
        loops = 0;
        lastPosition = 0;
        lastLoopAt = 0;
        clipStarted = clock.ElapsedMilliseconds;
    }

    void BeginRequested()
    {
        var index = requested;
        if (index < 0 || posters[index].LoadingStatus != ImageView.LoadingStatusType.Ready) { return; }
        ShowPoster(index);
        ReleaseVideo();
        current = index;
        requested = -1;
        loops = 0;
        lastPosition = 0;
        lastLoopAt = 0;
        finished = false;
        finishedPending = false;
        if (!active || parent == null || !SafeCanPlay())
        {
            active = false;
            timer.Stop();
            ReleaseVideo();
            return;
        }
        try
        {
            video = new VideoView
            {
                Position2D = new Position2D(VideoLeft, VideoTop),
                Size2D = new Size2D(VideoWidth, VideoHeight),
                WidthResizePolicy = ResizePolicyType.Fixed,
                HeightResizePolicy = ResizePolicyType.Fixed,
                SizeScalePolicy = SizeScalePolicyType.FitWithAspectRatio,
                Underlay = false,
                Muted = true,
                Looping = true
            };
            // The movie remains fully visible underneath the opaque still so
            // DALi can prepare its texture before we uncover it.
            videoLayer.Add(video);
            video.Finished += OnFinished;
            video.ResourceUrl = videos[current];
            video.Muted = true;
            video.Looping = true;
            video.Play();
            clipStarted = clock.ElapsedMilliseconds;
            Write("ambient playing: " + Path.GetFileName(videos[current]));
        }
        catch (Exception error) { Write("ambient poster fallback: " + error.GetType().Name); ReleaseVideo(); }
    }

    bool Tick()
    {
        if (disposed) { return false; }
        if (!active || parent == null || !SafeCanPlay())
        {
            active = false;
            timer.Stop();
            ReleaseVideo();
            return false;
        }
        try
        {
            if (requested >= 0)
            {
                BeginRequested();
                // A bad still is skipped without uncovering an empty decoder.
                if (requested >= 0 && clock.ElapsedMilliseconds - clipStarted > 8000) { Request(NextClip()); }
                return true;
            }
            var elapsed = clock.ElapsedMilliseconds - clipStarted;
            if (video != null && !uncovered && elapsed >= 300 && PositionAdvanced())
            {
                posters[shownPoster].Opacity = 0;
                uncovered = true;
                Write("ambient poster uncovered after native playback advanced");
            }
            if (video != null && !uncovered && elapsed > 8000)
            {
                Write("ambient still retained: native playback did not confirm readiness");
                ReleaseVideo();
            }
            CountLoops(elapsed);
            bool observable = !nativeUnavailable;
            if (loops >= LoopsPerClip || elapsed >= (observable ? MaxClipMs : BlindClipMs) || finished && !observable)
            {
                Write("ambient rotating after " + loops + " loops");
                Request(NextClip());
            }
        }
        catch (Exception error) { Write("ambient fallback: " + error.GetType().Name); ReleaseVideo(); }
        return true;
    }

    // A loop is a jump back in playback position, or a Finished event; the two
    // are merged when they arrive within a second of each other.
    void CountLoops(long elapsed)
    {
        if (video == null || !uncovered) { return; }
        bool wrapped = false;
        if (TryPosition(out var position))
        {
            wrapped = lastPosition > 1000 && position + 500 < lastPosition;
            lastPosition = position;
        }
        if (finishedPending)
        {
            finishedPending = false;
            wrapped = true;
            // If the decoder stopped instead of looping, start the clip again.
            if (active && SafeCanPlay())
                try { video.Play(); } catch (Exception) { }
        }
        if (wrapped && elapsed - lastLoopAt > 1000)
        {
            loops++;
            lastLoopAt = elapsed;
        }
    }

    bool PositionAdvanced() => TryPosition(out var position) && position >= 150;

    bool TryPosition(out int position)
    {
        position = 0;
        if (nativeUnavailable || video == null) { return false; }
        try
        {
            using (var handle = video.NativeHandle)
            {
                if (handle == null || handle.IsInvalid) { return false; }
                return player_get_play_position(handle.DangerousGetHandle(), out position) == 0;
            }
        }
        catch (DllNotFoundException) { nativeUnavailable = true; Write("ambient native position API unavailable; still fallback kept"); }
        catch (EntryPointNotFoundException) { nativeUnavailable = true; Write("ambient native position symbol unavailable; still fallback kept"); }
        catch (Exception) { }
        return false;
    }

    void ShowPoster(int index)
    {
        for (var i = 0; i < posters.Count; i++) { posters[i].Opacity = i == index ? 1 : 0; }
        // The backdrop follows the selected clip and stays visible while it plays.
        for (var i = 0; i < backdrops.Count; i++) { backdrops[i].Opacity = i == index ? 1 : 0; }
        shownPoster = index;
    }

    void OnFinished(object sender, VideoView.FinishedEventArgs args)
    {
        finished = true;
        finishedPending = true;
    }

    void ReleaseVideo()
    {
        if (shownPoster >= 0) { posters[shownPoster].Opacity = 1; }
        uncovered = false;
        if (video == null) { return; }
        var previous = video;
        video = null;
        previous.Finished -= OnFinished;
        try { previous.Stop(); } catch (Exception) { }
        try { previous.Hide(); } catch (Exception) { }
        try { previous.ResourceUrl = ""; } catch (Exception) { }
        videoLayer.Remove(previous);
        previous.Dispose();
    }

    void Write(string message) { try { if (log != null) { log(message); } } catch (Exception) { } }

    public void Dispose()
    {
        if (disposed) { return; }
        SetActive(false);
        Detach();
        disposed = true;
        timer.Dispose();
        foreach (var poster in posters) { posterLayer.Remove(poster); poster.Dispose(); }
        foreach (var backdrop in backdrops) { backdropLayer.Remove(backdrop); backdrop.Dispose(); }
        root.Dispose();
    }
}
