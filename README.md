# Better-Tizen

A standalone native **.NET 8 / Tizen.NUI** Home launcher for Samsung Tizen 10 TVs (`org.bettertizen.home`, version **2.1.1 — Bento Kino**), adapted from [Quiet Tizen](https://github.com/jss8649/quiet-tizen).

It runs as a normal signed user application in [`quiet-native/tizen10/`](quiet-native/tizen10/) with its own package resources and durable local preferences, leaving Samsung's system packages and Bixby Promotion untouched.

![Quiet Home 2.1.0 Bento Kino home screen with Snoopy backdrop, clock and Oslo weather, top-right status pills, HDMI inputs, favorite apps mosaic, All Apps and Quick Controls](docs/screenshots/bento-home.png)

> *1920 × 1080 UI previews rendered directly from the 2.1.0 Bento Kino layout, geometry and design tokens. Local Snoopy ambient artwork and installed app logos are shown for illustration; public builds without `--media-dir` use the twilight glow fallback shown below.*

## Design (2.1.0 — Bento Kino)

The interface is built from scratch in Norwegian for a calm 10-foot living-room experience without corner brand wordmarks or boxed top toolbars:

- **Home (`Hjem`)**:
  - Full-screen `1920 × 1080` ambient Snoopy video canvas (exact 16:9, zero reliance on DALi `ClipChildren`) with seamless radial/linear scrims; falls back to a deep twilight gradient with a subtle brand-tinted glow when packaged without local media.
  - Large living-room clock (`104 px`), date and cached Oslo weather top-left; interactive live **Volum**, **Lys** and **Innstillinger** shortcut pills top-right.
  - **3-zone Bento stage** at the bottom — all reachable with predictable 2D D-pad navigation:
    - **Left**: Two wide HDMI source cards (e.g. Apple TV, PlayStation 5) with live connection indicators and device artwork.
    - **Center**: 3 × 2 favorite apps mosaic (pin, unpin or reorder with **Hold OK**).
    - **Right**: **Alle apper** (with a dynamic 4-app mini preview of additional installed apps) and **Hurtigkontroller** (showing live Volume, Brightness, Game Mode and a live volume bar).
- **Apps (`Apper`)**: Frameless Google TV-style top navigation (`Hjem / Apper / Innstillinger`), 5 × 3 grid of 16:9 app cards with page indicator pills and outer white focus rings.
- **Quick Settings (`Innstillinger`)**: 4 × 2 dark architectural glass tiles for Volume and Brightness (live level bars), Game Mode, Sleep Timer and Mute (live status indicators), Bluetooth controllers, Network and Samsung Advanced Settings.

### Ambient rotation & media-free fallback

| Rotating Snoopy backdrop (Stargazing) | Default build without local media (PS5 focus glow) |
| --- | --- |
| ![Bento Kino with Snoopy Stargazing backdrop and Apple TV focused](docs/screenshots/bento-home-stargazing.png) | ![Bento Kino default twilight fallback with PlayStation 5 brand-tinted radial glow](docs/screenshots/bento-home-fallback.png) |

### Apps (`Apper`)

![Quiet Home 2.1.0 Apps 5x3 grid with frameless top tabs and Viaplay focused](docs/screenshots/bento-apps.png)

### Quick Settings (`Innstillinger`)

![Quiet Home 2.1.0 Quick Settings 4x2 glass tiles with live volume and brightness bars](docs/screenshots/bento-settings.png)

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

tizen install -s TV_IP:26101 -n org.bettertizen.home-2.1.1.tpk -- quiet-native/tizen10/.local/packages-out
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
