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
public sealed class NativeAmbient : IDisposable
{
    // The movie must stay inside the hero: the TV's hardware video plane ignores
    // DALi clipping, so a larger VideoView spills over the tabs and captions
    // (seen on the QN85F with 1.0.4). Keep the 16:9 movie and its still at full
    // hero height, centred, and fill the sides with an "ambient" backdrop: the
    // same still decoded tiny and scaled up (a cheap GPU blur), then dimmed.
    // Nothing may rely on the root's clipping: on the QN85F it clipped neither
    // the video nor ordinary images (1.0.5). Every layer is therefore sized to
    // the hero exactly. The backdrop is cropped while decoding (ScaleToFill to a
    // tiny buffer with the hero's aspect ratio) and carries its own corners.
    // At 16:9 (the full-screen home background) the movie fills the area and no
    // backdrop is created.
    readonly int Width, Height, VideoWidth, VideoHeight, VideoLeft, VideoTop;
    readonly int BackdropDecodeWidth, BackdropDecodeHeight;
    readonly float HeroCornerRadius;
    readonly List<ImageView> backdrops = new List<ImageView>();
    readonly View backdropLayer, videoLayer, posterLayer;
    readonly Action<string> log;
    readonly List<string> videos = new List<string>();
    readonly List<ImageView> posters = new List<ImageView>();
    readonly View root;
    readonly Tizen.NUI.Timer timer;
    readonly Stopwatch clock = new Stopwatch();
    View parent;
    VideoView video;
    int current = -1, requested = -1, shownPoster = -1;
    bool active, disposed, uncovered, finished, nativeUnavailable;
    long clipStarted;

    [DllImport("libcapi-media-player.so.0", CallingConvention = CallingConvention.Cdecl)]
    static extern int player_get_play_position(IntPtr player, out int milliseconds);

    public NativeAmbient(string mediaRoot, Action<string> log = null, int width = 1040, int height = 442, float cornerRadius = 20)
    {
        this.log = log;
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
        root = new View
        {
            Size2D = new Size2D(Width, Height),
            BackgroundColor = new Color(.035f, .055f, .095f, 1),
            ClippingMode = ClippingModeType.ClipChildren,
            CornerRadius = new Vector4(HeroCornerRadius, HeroCornerRadius, HeroCornerRadius, HeroCornerRadius)
        };
        // Bottom to top: blurred backdrop, dimming, movie, matching still.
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
                DesiredWidth = VideoWidth,
                DesiredHeight = VideoHeight,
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
        if (posters.Count > 0) { ShowPoster(0); }
        Write("ambient ready: " + videos.Count + " local variants");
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
        if (active) { Start(); }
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
        active = value;
        if (active && parent != null) { Start(); }
        else { timer.Stop(); ReleaseVideo(); }
    }

    void Start()
    {
        if (videos.Count == 0 || parent == null) { return; }
        if (!clock.IsRunning) { clock.Start(); }
        if (video == null && requested < 0) { Request(current < 0 ? 0 : current); }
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
        clipStarted = clock.ElapsedMilliseconds;
    }

    void BeginRequested()
    {
        var index = requested;
        if (index < 0 || posters[index].LoadingStatus != ImageView.LoadingStatusType.Ready) { return; }
        ShowPoster(index);
        ReleaseVideo();
        current = index; requested = -1;
        if (!active || parent == null) { return; }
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
        if (!active || parent == null) { ReleaseVideo(); return false; }
        try
        {
            if (requested >= 0)
            {
                BeginRequested();
                // A bad still is skipped without uncovering an empty decoder.
                if (requested >= 0 && clock.ElapsedMilliseconds - clipStarted > 8000) { Request(requested + 1); }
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
            if (finished || elapsed >= 45000) { Request(current + 1); }
        }
        catch (Exception error) { Write("ambient fallback: " + error.GetType().Name); ReleaseVideo(); }
        return true;
    }

    bool PositionAdvanced()
    {
        if (nativeUnavailable || video == null) { return false; }
        try
        {
            using (var handle = video.NativeHandle)
            {
                if (handle == null || handle.IsInvalid) { return false; }
                int position;
                return player_get_play_position(handle.DangerousGetHandle(), out position) == 0 && position >= 150;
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

    void OnFinished(object sender, VideoView.FinishedEventArgs args) { finished = true; }

    void ReleaseVideo()
    {
        if (shownPoster >= 0) { posters[shownPoster].Opacity = 1; }
        uncovered = false;
        if (video == null) { return; }
        var previous = video; video = null;
        previous.Finished -= OnFinished;
        try { previous.Stop(); } catch (Exception) { }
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
