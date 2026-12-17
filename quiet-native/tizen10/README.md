# Quiet Home for Tizen 10

The standalone .NET/NUI port installs as **`org.bettertizen.home`**, version
**3.2.0** (Google Material 3 Expressive Glass). It keeps its resources and preferences inside its own application
directories. It does not replace Bixby Promotion or write Samsung's main-operation
default-app assignment.

The source was adapted and tested on Samsung **TQ65QN85FAUXXC**, Tizen 10.0,
ARMv7 and .NET 8.0.11. Device-specific private APIs and source enum mappings need
verification on another model. The older Tizen 9 container implementation remains
in the parent directory.

`AppLibrary.cs`, `NativeData.cs` and `NativeAmbient.cs` are shared through project
links to the parent source. The Tizen 10 folder contains its adapted UI,
Home watcher, guarded startup setup and optional private diagnostics.

## Build an unsigned review package

Initialize the pinned Quiet submodule, install Python 3 and the .NET 8 SDK, then
run from the repository root:

```sh
git submodule update --init --recursive
python3 quiet-native/tizen10/build.py --dotnet /path/to/dotnet --unsigned
```

`--dotnet` also accepts `DOTNET` or the executable on `PATH`. The builder downloads
checksum-pinned official NuGet packages into ignored local storage:

- `Tizen.NET.API13` version `13.0.0.19198` supplies compile-time references.
- `Tizen.NET.Sdk` version `1.1.9` supplies Samsung's official signing task when
  signing is requested.

Reference assemblies are not bundled. The project targets `net8.0` and references
the API13 assemblies directly, so a separate Tizen workload is not required for
this build. NuGet stores API13 references under `ref/net6.0`; they still describe
Tizen API13. A full .NET 8 SDK is required, rather than only its runtime.

Output is under `quiet-native/tizen10/.local/`: `build/`, `stage/`, `packages/`,
`packages-out/` and `build.json`. An unsigned TPK is for inspection and cannot be
installed as a signed Samsung application. Building never contacts a TV.

## Sign with an existing SDK profile

Use certificates already issued for your own TV. This builder does not create a
certificate, register a device, sign into Samsung or change SDK configuration.

```sh
python3 quiet-native/tizen10/build.py \
  --dotnet /path/to/dotnet \
  --profile MyTV \
  --profiles /private/path/profiles.xml \
  --password-file /private/path/certificate-password.env
```

`--profiles` selects the SDK's profile list. Without it the builder checks
`TIZEN_PROFILES`, a `tizen` CLI on `PATH`, then the standard user SDK data folder.
The named profile supplies certificate paths; its encrypted SDK passwords are
not treated as plaintext by the independent .NET signing task.

The explicit password file accepts either a plaintext password or a line such
as `TIZEN_CERTIFICATE_PASSWORD='your password'`. Alternatively set the
`TIZEN_CERTIFICATE_PASSWORD` environment variable. Profiles with different author
and distributor passwords can use `TIZEN_AUTHOR_PASSWORD`,
`TIZEN_DISTRIBUTOR_PASSWORD` and optionally `TIZEN_DISTRIBUTOR2_PASSWORD`.
Passwords are passed in the signing process environment and redacted from
failure output; they are not written to the generated signing project.

The package is signed by Samsung's unmodified `Tizen.NET.Build.Tasks.Sign` task.
`--profile` and `--unsigned` are mutually exclusive. The build report's
`installed: false` refers to the generated artifact, not the live TV.

## Optional local inputs

Default builds omit private media, publisher bitmaps, diagnostics, settings seeds
and usage history. Missing optional artwork uses the app name. Without ambient
media the large card retains its neutral background.

Supply optional files explicitly:

```sh
python3 quiet-native/tizen10/build.py --dotnet /path/to/dotnet --unsigned \
  --media-dir /private/path/ambient-media \
  --artwork-dir /private/path/publisher-artwork
```

`--media-dir` accepts the matching `snoopy-NAME.mp4` and `snoopy-NAME.jpg` pairs
listed in the parent native README. Only complete known pairs are packaged.
`--artwork-dir` can be repeated; PNG/JPEG/SVG files with catalog filenames such as
`nuvio.png` or `disneyplus.png` override the optional artwork. The public SVGs,
fonts, UI icons and license notices are retained by the shared asset packager.

`--diagnostics-config /private/path/config.json` explicitly includes a private
resource configuration. Without it there are no diagnostic callbacks, QA page
captures or automatic startup-selector writes. The application still reads local
foreground/power state for Home re-entry and requests weather normally.

The private configuration's `configureStartup` flag opts into the guarded
startup setup. It also needs a valid local diagnostic callback configuration
(`host`, `port`, and a 32–256-character hexadecimal `token`); see
`src/NativeDiagnostics.cs`. Capture options are `capturePages` and
`captureHomeOnly`. No device-specific configuration is imported automatically.

## Design

Version **3.2.0 (Google Material 3 Expressive Glass)** combines Google's Material 3 Expressive design system (`#D3E3FD` / `#A8C7FA` tonal surfaces, layered optical glass) with native Tizen 10 GPU animations, 3D glTF prism, Lottie weather and the living Snoopy backdrop:

![Quiet Home 3.2.0 Google Material 3 Expressive Glass preview](../../docs/screenshots/m3-home-snoopy.png)

| Snoopy Stargazing backdrop | Quick Settings (Material Symbols & Glass) |
| --- | --- |
| ![Google Material 3 Glass Stargazing](../../docs/screenshots/m3-home-stargazing.png) | ![Material 3 Glass Quick Settings](../../docs/screenshots/m3-settings.png) |

> *1920 × 1080 UI previews rendered from the 3.2.0 Google Material 3 Expressive layout and bundled Google assets.*

- **Home (`Hjem`)**:
  - Full-screen `1920 × 1080` Snoopy living backdrop (OS-foreground-locked via `CanPlayAmbient()`) with a **cross-fading, gently breathing Material You Dynamic Color aurora** (`MaterialDynamicColor.cs`). Without Snoopy media, `Scene3DPrism.cs` renders a full-scale rotating 3D glTF 2.0 glass prism (`models/m3-prism.glb`) in `Tizen.NUI.Scene3D`.
  - Floating frosted-glass top bar (`RenderEffect.CreateBackgroundBlurEffect` + optical specular sheen) with **Google Material Symbols Rounded icons** in every tab, a **spring-sliding `#D3E3FD` active pill**, live **`LottieAnimationView` Meteocons** animated weather pill (`lottie/weather-*.json`), and clock/date pill.
  - **Stacked wide frosted-glass Inputs bars (`Innganger`)**: Sleek horizontal translucent glass bars (`900 × 160 px`) stacked cleanly for HDMI inputs (`Apple TV`, `PlayStation 5`, etc.) with optical light-shimmer sweeps, Google tonal `HDMI` & pulsing `● Tilkoblet` chips, spring-popping frosted emblem tile and `#D3E3FD` `Bytt hit` CTA pill — never duplicated below.
  - **Floating frosted-glass Favorites dock (`Favoritter`)**: Translucent glass tray holding strictly user-pinned apps (`PinnedAppKeys`, managed via `Hold OK → Fest til favoritter / Fjern fra favoritter`) with native `AlphaFunctionSpringData` spring focus, light-shimmer sweeps, colored underglow, `#D3E3FD` outer focus ring and a trailing circular `Alle apper` button.
- **Apps (`Apper`) & Settings (`Innstillinger`)**: Shared frosted-glass top bar, staggered page entrance cascade, 5 × 3 app grid with `#D3E3FD` `Favoritt` pills on pinned apps, and 4 × 2 translucent frosted-glass tiles using Material Symbols Rounded icons and thick `#A8C7FA` / `#D3E3FD` sliders.

Ambient clips start on a random clip, loop three times and rotate in a shuffled order. `NativeAmbient`, `LottieAnimationView`, `Scene3DPrism`, aurora breathing and connection pulses all pause immediately whenever Quiet Home loses foreground or focus.

## Rendering and navigation

Pages (`Home`, `Apps` pages and `Settings`) are built once and kept cached on
the scene hidden until needed. Switching views or returning Home toggles
visibility instead of tearing down and recreating views or re-decoding artwork.
`Apps` and `Settings` are prebuilt while visibly idle after startup; background
timers and ambient video stop completely whenever Quiet is paused, unfocused, or
no longer the OS `current_fullscreen_appid`. Installed-app enumeration runs off
the UI thread via `RefreshAsync()`, focus updates restyle only the outgoing and
incoming tiles, high-frequency state-file writes are coalesced (300 ms),
preferences are saved atomically with `Flush(true)` and corrupt-file quarantine,
and repeated arrow keys are accepted every 50 ms.

## Home and startup behavior

The owner-local Home watcher observes `memory/appfw/current_fullscreen_appid`
via both `vconf_notify_key_changed` (instant callback when available) and an
adaptive fallback timer (`100 ms` while paused, `750 ms` while Quiet is visible).
Active app → Samsung Home transitions confirm three spaced samples over `220 ms`
(`450 ms` on cold or uncertain states), always followed by a fresh keep-alive
loopback `PowerState == "on"` check and a final foreground re-read immediately
before requesting focus. External app/input launch grace periods prevent
interrupting normal launches, and Samsung's main-operation default handler is
never written. Whenever `current_fullscreen_appid` leaves `org.bettertizen.home`,
the watcher immediately signals the UI to release any active ambient `VideoView`.

Explicit startup configuration changes only `db/appfw/home_appid` and
`db/appfw/startup_appid`, targeting its own installed app. It requires the
recorded Bixby Promotion baseline and auto-start already equal to 1. Auto-start
is never written. A durable journal records the original values before either
string changes; readback must stabilize, and failures roll back only known owned
destinations. Unknown states are refused. This is a guarded recipe for the
tested TV's state, not a universal replacement for another device's settings.

Review and verify the UI before opting into startup setup. Home return,
standby/wake and cold startup are distinct live checks; a successful build or
SDK launch does not establish all of them.

After reviewing the package and preparing your own Developer Mode connection,
standard SDK deployment is:

```sh
tizen install -s TV_IP:26101 -n org.bettertizen.home-3.2.0.tpk -- quiet-native/tizen10/.local/packages-out
tizen run -s TV_IP:26101 -p org.bettertizen.home
```

The builder performs neither command. Do not remove an installed Home target
before restoring its recorded selectors to a valid installed destination.

## Offline checks

These checks do not contact a TV:

```sh
python3 -m unittest discover -s quiet-native/tizen10/tests -p 'test_build.py' -v
dotnet run --project quiet-native/tizen10/tests/DataTests.csproj -c Release
python3 quiet-native/tizen10/tests/run_startup_tests.py --dotnet /path/to/dotnet
```

The startup suite compiles a fake local vconf library with `cc` and supports
macOS/Linux. It exercises clean setup, interrupted states, rollback, concurrent
changes, invalid journals and unexpected auto-start values. The data suite uses
the parent's synthetic fixtures. Packaging checks cover explicit private inputs,
fallback artwork, archive paths and password/profile handling.

Code and asset attribution is preserved in the root `UPSTREAM-NOTICE.md` and in
the packaged Quiet/third-party notices. This folder's source contains no SDK,
certificates, framework binaries, private reports or ambient media.
