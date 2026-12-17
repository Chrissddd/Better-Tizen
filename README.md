# Better-Tizen

A standalone native **.NET 8 / Tizen.NUI** Home launcher for Samsung Tizen 10 TVs (`org.bettertizen.home`, version **3.2.0 — Google Material 3 Expressive Glass**), adapted from [Quiet Tizen](https://github.com/jss8649/quiet-tizen).

It runs as a normal signed user application in [`quiet-native/tizen10/`](quiet-native/tizen10/) with its own package resources, Google Material 3 Expressive typography/icons/animations, and durable local preferences, leaving Samsung's system packages and Bixby Promotion untouched.

![Quiet Home 3.2.0 Google Material 3 Expressive stacked frosted-glass HDMI bars, floating Favorites dock, Snoopy living backdrop and Meteocons Lottie weather pill](docs/screenshots/m3-home-snoopy.png)

> *1920 × 1080 UI previews rendered from the 3.2.0 Google Material 3 Expressive layout using bundled Google Outfit fonts, Google Material Symbols Rounded icons and Meteocons artwork. Local Snoopy ambient posters and installed app logos are shown for illustration; public builds without `--media-dir` display the live 3D glTF 2.0 glass prism sculpture (`Tizen.NUI.Scene3D`).*

## Design (3.2.0 — Google Material 3 Expressive Glass)

Built around Google's **Material 3 Expressive** language (`#D3E3FD` / `#A8C7FA` tonal pills, layered optical frosted glass, rounded icons, rich GPU animations and live 3D depth):

- **Home (`Hjem`)**:
  - Full-screen `1920 × 1080` Snoopy living backdrop (OS-foreground-locked so background playback can never appear over TV/HDMI) paired with a **cross-fading, gently breathing Material You Dynamic Color aurora** that adapts smoothly to whichever HDMI input or favorite app you focus.
  - **Stacked wide frosted-glass Inputs bars (`Innganger`)**: Sleek horizontal translucent glass bars (`900 × 160 px`, `44 px` stadium corners, `BackgroundBlurEffect` + multi-stop optical specular sheen + brand refraction gradient) stacked cleanly over each other for the TV's HDMI inputs (`Apple TV`, `PlayStation 5`, etc.) — never duplicated below. Includes Google tonal `HDMI` & animated pulsing `● Tilkoblet` chips, spring-popping frosted emblem tile and `#D3E3FD` `Bytt hit` stadium CTA pill.
  - **Floating Google Material 3 top bar**: Ultra-glassy navigation capsule with **Google Material Symbols Rounded icons** inside every tab (`Hjem / Apper / Innstillinger`) and a **spring-sliding `#D3E3FD` active pill indicator**, paired with a live **`LottieAnimationView` Meteocons** animated weather pill and expressive **Outfit** clock/date pill right.
  - **Floating frosted-glass Favorites dock (`Favoritter`)**: Translucent glass shelf cradling **only** apps you explicitly pinned via `Hold OK → Fest til favoritter` (zero HDMI duplicates, zero automatic usage backfill), ending in a circular Google tonal `Alle apper` button. Unpinning (`Hold OK → Fjern fra favoritter`) removes an app immediately.
  - **Layered GPU animations (paused immediately on `OnPause`)**: Native `AlphaFunctionSpringData` overshoot springs on cards, emblems and CTAs, clipped **optical glass light-shimmer sweeps** on focus, `420 ms` cross-fading + breathing Material You aurora, pulsing `● Tilkoblet` status halos, sliding top-bar indicator, staggered page entrance cascade, spring pop-in options sheet, live Meteocons Lottie weather and rotating 3D glTF 2.0 glass prism.
- **Apps (`Apper`) & Quick Settings (`Innstillinger`)**: Shared frosted-glass Material 3 top bar, ambient Google blue backdrop glow, 5 × 3 app grid with `#D3E3FD` `Favoritt` pills on pinned apps, and 4 × 2 translucent frosted-glass Quick Settings tiles with optical glass sheen, Material Symbols Rounded icons and thick `#A8C7FA` / `#D3E3FD` sliders.

### Ambient rotation, 3D fallback & Quick Settings

| Snoopy Stargazing living backdrop | Public build without Snoopy (3D Prism + Dynamic Color) |
| --- | --- |
| ![Material 3 Expressive Prism Stage with Snoopy Stargazing backdrop](docs/screenshots/m3-home-stargazing.png) | ![Material 3 Expressive Prism Stage with 3D glass prism backdrop](docs/screenshots/m3-home-prism.png) |

![Quiet Home 3.2.0 Quick Settings with layered frosted glass, Google Material Symbols Rounded and M3 tonal sliders](docs/screenshots/m3-settings.png)

## Bundled Google & open-source packages

- **Typography**: **Outfit** (`Medium`, `SemiBold`, `Bold` — SIL OFL 1.1) alongside `Quiet Inter`.
- **Icons**: Official **Google Material Symbols Rounded** (`@material-symbols/svg-500` / `google/material-design-icons`, Apache 2.0).
- **Animated weather**: **Meteocons Lottie** (`basmilius/weather-icons`, MIT) rendered natively via `Tizen.NUI.BaseComponents.LottieAnimationView`.
- **3D PBR sculpture**: Binary glTF 2.0 model (`m3-prism.glb`, MIT) rendered natively via `Tizen.NUI.Scene3D` (`SceneView`, `Model`, dynamic `Light`).
- **Motion & glass**: Hardware `AlphaFunctionSpringData` spring physics, `RenderEffect.CreateBackgroundBlurEffect` frosted glass, and `MaterialDynamicColor.cs` tonal palette generation (all with graceful runtime fallbacks).

## Performance & Home return

- **Fast Home re-entry (`NativeHomeWatcher`)**: Subscribes directly to `vconf_notify_key_changed("memory/appfw/current_fullscreen_appid")` with a `100 ms` paused fallback (`750 ms` while visible). Active app → Samsung Home transitions confirm 3 spaced samples over `220 ms` (`450 ms` on cold/uncertain transitions), always gated by a fresh loopback `PowerState == "on"` check (`http://127.0.0.1:8001/api/v2/`) so transient system blips and standby states never interrupt playback or wake the TV.
- **Foreground-locked ambient video**: Local Snoopy clips are strictly gated on `OnResume`, window focus/visibility, the Home page (`page == 0`), and live OS `current_fullscreen_appid == org.bettertizen.home`. Leaving Home (including cold boot into TV/HDMI or HDMI-CEC switches) immediately stops and disposes `VideoView` so background playback can never appear over TV or apps.
- **Cached pages & smooth motion**: Pages (`Hjem`, `Apper`, `Innstillinger`) are built once, prebuilt while visibly idle, and switched cleanly by visibility instead of tearing down views. Installed-app discovery runs off the UI thread (`RefreshAsync()`), focus restyles only outgoing/incoming tiles (`170 ms` EaseOutSine, `50 ms` key repeat guard), and state writes are coalesced.
- **Rotating ambient clips**: Local Snoopy clips start on a random clip, loop three times and rotate in a shuffled order that never repeats the clip just played.
- **Durable local preferences**: Saved atomically (`Flush(true)` + rename) with corrupt-file quarantine so power cuts never wipe favorites or history. Weather uses Open-Meteo for **Oslo** (configurable in [`quiet-native/src/NativeData.cs`](quiet-native/src/NativeData.cs)).

## Hardware compatibility & boundaries

Developed and verified on **Samsung TQ65QN85FAUXXC** (Tizen **10.0**, ARMv7, **.NET 8.0.11**). Device-specific private APIs and HDMI enum mappings (`source-ports.json`) may require adjustment on other models.

- Samsung denies `app_control_set_defapp` (`-13`) on Tizen 10 for user apps, so `com.samsung.tv.csfs` still receives the physical Home button briefly before `NativeHomeWatcher` brings `org.bettertizen.home` back to the foreground.
- Opt-in startup configuration updates only `db/appfw/home_appid` and `db/appfw/startup_appid` with an atomic rollback journal (`NativeStartup.cs`). Home-key return and automatic return after normal power/restart are confirmed on device; a full mains-disconnected cold boot remains separately untested.

## Build, sign & install

Requires **Python 3** and the **.NET 8 SDK** (no separate Tizen workload needed — checksum-pinned `Tizen.NET.API13` `13.0.0.19198` and `Tizen.NET.Sdk` `1.1.9` references are downloaded automatically into ignored local storage).

```sh
git clone --recurse-submodules https://github.com/Chrissddd/Better-Tizen.git
cd Better-Tizen

# Unsigned review package (no TV connection)
python3 quiet-native/tizen10/build.py --dotnet /path/to/dotnet --unsigned
```

To build a signed TPK with your own Samsung TV certificate profile and optional local Snoopy media / publisher artwork:

```sh
python3 quiet-native/tizen10/build.py --dotnet /path/to/dotnet \
  --profile YOUR_TV_PROFILE --profiles /private/path/profiles.xml \
  --password-file /private/path/certificate-password \
  --media-dir /private/path/ambient-media \
  --artwork-dir /private/path/publisher-artwork

tizen install -s TV_IP:26101 -n org.bettertizen.home-3.2.0.tpk -- quiet-native/tizen10/.local/packages-out
tizen run -s TV_IP:26101 -p org.bettertizen.home
```

See [`quiet-native/tizen10/README.md`](quiet-native/tizen10/README.md) for complete build, signing, optional diagnostics and deployment details.

## Offline tests

All suites use synthetic fixtures and never contact a TV:

```sh
python3 -m unittest discover -s quiet-native/tizen10/tests -p 'test_build.py' -v
dotnet run --project quiet-native/tizen10/tests/DataTests.csproj -c Release
python3 quiet-native/tizen10/tests/run_startup_tests.py --dotnet /path/to/dotnet
```

## Historical screenshots

<details>
<summary>Earlier 1.0.2 light design &amp; Tizen 9 captures</summary>

These captures show the earlier **1.0.2** light layout on Tizen 10 (14 November 2026) and the previous Tizen 9 library/settings screens (8 November 2026). Version 2.1.0 replaces them with the dark Bento Kino layout.

![Earlier 1.0.2 light Home capture](docs/screenshots/home.png)
![Earlier Apps grid capture](docs/screenshots/apps.png)
![Earlier Quick Settings capture](docs/screenshots/settings.png)

</details>

## Private files & legacy code

- Snoopy videos/posters, publisher bitmaps, certificates, passwords, private diagnostics configs and local device snapshots are excluded from the public repository. Missing optional artwork falls back cleanly to crisp app labels.
- Legacy Tizen 9 (`com.samsung.tv.bixby-promotion`) and earlier web launcher (`launcher/`) sources remain archived in the repository; see [`quiet-native/README.md`](quiet-native/README.md) for historical notes.

## Credits & licenses

Built on [Quiet Tizen](https://github.com/jss8649/quiet-tizen) (`research/quiet-tizen` submodule). Upstream code, `Quiet Inter` fonts and third-party notices retain their original licenses; see [UPSTREAM-NOTICE.md](UPSTREAM-NOTICE.md). Product names and logos belong to their respective owners.
