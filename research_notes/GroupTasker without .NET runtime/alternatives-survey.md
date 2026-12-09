# Alternative desktop stacks for GroupTasker (Windows-only tray utility) — 2026 survey

Scope: Windows 10 1809+/11, solo developer coming from C#/Avalonia. Hard requirements assumed throughout: tray icon, global hotkey, shell `.lnk`/AUMI COM interop (`IShellLinkW`, `IPropertyStore` AppUserModelID, ideally `IApplicationActivationManager` and `IDispatch` automation), icon extraction, modern multi-window UI with drag-and-drop and keyboard navigation, single exe/folder with no manual runtime/framework install on a stock machine.

## 1. Flutter Windows desktop (Dart) — win32 FFI, tray_manager/hotkey_manager/super_native_extensions, fluent_ui

### Takeaway
Viable and the easiest of the "new language" options for shell COM (the generated Dart `win32` package has a complete `IShellLink` class), but distribution is a folder/zip (exe + engine DLLs + `data/` + 3 VC++ redistributable DLLs copied application-local), not a single exe, and the tray/hotkey/drag-drop layer is third-party, recently rebuilt on a new C++ core (`nativeapi`), with visible churn.

### Cited Findings
- Flutter's official Windows guide says Win32/COM/WinRT all provide a C ABI callable via `dart:ffi`, and recommends the `win32` package because it "provides a library for accessing thousands of common Windows APIs" including examples of "shell integration" — [Source](https://docs.flutter.dev/platform-integration/windows/building)
- The Dart `win32` package (v6.4.0 at fetch time) has a documented `IShellLink` class exposing create/modify/resolve of shell links, with `getPath`/`setPath`, `getArguments`/`setArguments`, `getIconLocation`/`setIconLocation`, `getHotkey`/`setHotkey`, `getDescription`, `getWorkingDirectory`, `getShowCmd`, `getIDList`, `resolve`, inheriting `IUnknown.queryInterface` — [Source](https://pub.dev/documentation/win32/latest/win32/IShellLink-class.html)
- The `win32` package's stated goal is Win32 + COM bindings via FFI "without requiring a C compiler or the Windows SDK" — [Source](https://github.com/halildurmus/win32)
- Official zip distribution requires the exe plus all DLLs from the Release folder, the `data` directory, **and** the Visual C++ redistributables copied application-local (`msvcp140.dll`, `vcruntime140.dll`, `vcruntime140_1.dll`) next to the exe — [Source](https://docs.flutter.dev/platform-integration/windows/building)
- The same guide offers MSIX packaging (via the `msix` pub package) as the alternative to a hand-built zip; self-hosted MSIX needs a CA-signed `.pfx`, Store distribution handles signing — [Source](https://docs.flutter.dev/platform-integration/windows/building)
- `fluent_ui` is a Flutter Favorite providing Fluent visuals/controls "including navigation views, content dialogs, flyouts, date pickers, and tree view widgets"; Microsoft also publishes `fluentui_system_icons`, and `bitsdojo_window` provides owner-draw title bars — [Source](https://docs.flutter.dev/platform-integration/windows/building); the package is at 4.18.0 in search results — [Source](https://pub.dev/packages/fluent_ui/versions/4.18.0)
- Current `tray_manager` is "a Flutter binding of one C++ core library (libnativeapi/nativeapi) shared by macOS, Windows and Linux", and its changelog records fixes for "tray icon disappears after explorer restart" and "switching between tray icons keeps working when the app runs elevated" — [Source](https://pub.dev/packages/tray_manager); [Source](https://pub.dev/packages/tray_manager/changelog)
- Current `hotkey_manager` (0.4.1) is likewise built on `nativeapi` C++ FFI, requiring Dart 3.14+/Flutter 3.50+, whereas the older leanflutter line (0.2.3) was "Published 2 years ago" and its `hotkey_manager_windows` package is marked discontinued — [Source](https://pub.dev/packages/hotkey_manager); [Source](https://pub.dev/packages/hotkey_manager_windows)
- `super_native_extensions` describes itself as a "Low level interface [to] native APIs such as clipboard and Drag and Drop. Not meant to be used directly", i.e. cross-app drag-and-drop is via this layer (`super_drag_and_drop` builds on it) — [Source](https://pub.dev/packages/super_native_extensions); a fork of the repo was archived by its owner on 17 Jul 2026 — [Source](https://github.com/kagisearch/super_native_extensions/blob/main/super_clipboard)
- Secondary size reports (not official): a Flutter-vs-Electron comparison blog puts a Flutter hello-world bundle at ~25–30 MB vs ~150–165 MB for Electron — [Source](https://chenguangliang.com/en/posts/blog172_flutter-vs-electron-desktop); a developer's real-world report puts a Flutter Windows bundle at 46.3 MB (vs 4.9 MB for their Wails app) with ~51.6 MB runtime memory — [Source](https://www.reddit.com/r/FlutterDev/comments/1p6m31g/i_feel_deceived_flutter_desktops_bundle_size_and)
- Flutter documents a dedicated accessibility section (assistive technologies, accessibility testing) in its UI docs navigation — [Source](https://docs.flutter.dev/ui/accessibility)

### Inferences
- Zero-install: **yes, as a folder/zip**, provided the 3 VC++ DLLs are bundled application-local — no manual install, but it is *not* a single exe and the folder must stay intact (engine DLL + `data/app.so` + `icudtl.dat`); moving only the exe breaks it. MSIX is the single-artifact path but adds cert/Store friction for a solo dev.
- Shell COM: **strongest verified story of any non-native stack for `.lnk` specifically** — `IShellLink` (incl. `IPersistFile` save pattern still to be spiked) is a first-class generated binding; icon extraction (`SHGetFileInfo`/`ExtractIconEx`) should be in the same generated `win32` surface but was not individually verified.
- Tray+hotkey: functional via `nativeapi`-based `tray_manager`/`hotkey_manager`, but the 2026 rebuild (old leanflutter packages discontinued/stale, new major lines) means pin versions and expect API churn; the changelog fixes (Explorer restart, elevated apps) are exactly the tray edge cases GroupTasker hits.
- UI: `fluent_ui` gives genuine Win11 Fluent fidelity (NavigationView, flyouts, Acrylic-style surfaces are its purpose); internal drag-reorder is pure Flutter widgets and needs no native package — only *cross-app* drag (dragging a shortcut out to the taskbar/Desktop) depends on the shakier `super_drag_and_drop` layer.
- Porting from C#/Avalonia: Dart widget trees are declarative like XAML but the language, layout model (constraints vs Avalonia panels), and state management are all new; effort is medium — less than Rust/C++, more than staying in C#.

### Gaps
- No Dart `win32` documentation page for `IApplicationActivationManager` or `IDispatch` was found in searches; whether both are in the generated 6.4.0 surface (and usable for UWP activation / `WScript.Shell` automation) must be verified directly in the package metadata or by spike.
- Multi-window support in 2026 Flutter (multiple top-level windows vs one window per process/isolate workarounds) was not verified from primary sources.
- No official Flutter Windows bundle-size figure exists; the 25–46 MB numbers above are blog/Reddit anecdotes and disagree with each other on idle RAM (~52 MB vs ~90 MB); contradicted by [Source](https://chenguangliang.com/en/posts/blog172_flutter-vs-electron-desktop); [Source](https://www.reddit.com/r/FlutterDev/comments/1p6m31g/i_feel_deceived_flutter_desktops_bundle_size_and)
- Windows screen-reader (Narrator/UI Automation) fidelity of `fluent_ui` widgets was not verified.

## 2. Tauri 2 (Rust + WebView2) — WebView2 guarantee, bootstrapper sizes, COM via Rust backend, tray/hotkey plugins

### Takeaway
The best size/UI balance *if* Windows 10 edge cases are handled in the installer: WebView2 Evergreen is inbox on all Windows 11 and was pushed to all eligible Windows 10 devices, and Tauri's default installer only *downloads* the bootstrapper when missing (0 MB added; ~1.8 MB embedded bootstrapper still needs internet; fully-offline costs ~127 MB). Tray is core, global-shortcut is an official plugin, and COM is done properly in the Rust backend via the generated `windows` crate — at the price of learning Rust.

### Cited Findings
- Microsoft: "The Evergreen Runtime is preinstalled onto all Windows 11 devices as a part of the Windows 11 operating system. Microsoft installed the WebView2 Runtime to all eligible Windows 10 devices" — but Microsoft still recommends distributing the runtime "to cover edge cases where the Runtime wasn't already installed" — [Source](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/evergreen-vs-fixed-version)
- Tauri docs: WebView2 "comes preinstalled on Windows 11. On versions older than Windows 11 the installer generated by Tauri takes care of ensuring WebView2 is installed" — [Source](https://v2.tauri.app/reference/webview-versions/)
- Tauri installer WebView2 modes: `downloadBootstrapper` (default, 0 MB extra, needs internet), `embedBootstrapper` (~1.8 MB extra, still needs internet), `offlineInstaller` (~127 MB extra, no internet), `fixedVersion` (~180 MB extra), `skip` (0 MB, "WILL NOT work if the user does not have the runtime installed"); also: "On Windows 10 (April 2018 release or later) and Windows 11, the WebView2 runtime is distributed as part of the operating system" — [Source](https://v2.tauri.app/distribute/windows-installer/)
- The same installer doc shows NSIS hooks for *installing other dependencies* such as the Visual C++ Redistributable, i.e. MSVC-target binaries may still need a VC++ redistributable check — [Source](https://v2.tauri.app/distribute/windows-installer/)
- Tray is a core Tauri feature (`tray-icon` Cargo feature, `TrayIconBuilder` in Rust / `TrayIcon.new` in JS, tray-click events to show/focus windows), not a plugin — [Source](https://v2.tauri.app/learn/system-tray/)
- Global hotkeys are an official plugin, `tauri-plugin-global-shortcut`, usable from both JavaScript (`register('CommandOrControl+Shift+C', …)`) and Rust — [Source](https://github.com/tauri-apps/tauri-docs/blob/v2/src/content/docs/plugin/global-shortcut.mdx)
- Rust COM: the `windows` crate generates bindings for "any Windows API past, present, and future" from Microsoft metadata, with per-API Cargo features — [Source](https://lib.rs/crates/windows); the `winsafe` crate exposes a COM `IShellLink` under its `shell` feature — [Source](https://docs.rs/winsafe/latest/i686-pc-windows-msvc/struct.IShellLink.html); the `lnks` crate "wraps the COM-based Shell APIs `IShellLinkW` and `IPersistFile`" for reading/writing `.lnk` files — [Source](https://docs.rs/lnks/latest/lnks)
- Secondary size comparisons report Tauri binaries at ~2.5–3 MB and installers under ~10–12 MB (vs 100+ MB Electron) — [Source](https://applicationize.me/tauri-vs-electron-2025-which-desktop-app-framework-wins-on-speed-security-and-features); [Source](https://docufiy.com/blog/tauri-vs-electron-desktop-apps-2025)

### Inferences
- Zero-install verdict splits by definition: on a *stock, updated* Windows 11 machine, a portable Tauri exe truly needs nothing manual — WebView2 is an OS component that self-updates. On an arbitrary Windows 10 1809+ machine there is a small residual chance WebView2 is missing; the Tauri installer covers it but then *something* is downloaded/installed (bootstrapper → runtime, needs internet) unless you pay +127 MB offline or +180 MB fixed. "No manual install by the user" ≠ "nothing ever installs" on that edge case.
- Shell COM: strong — do it in Rust with `windows`/`winsafe`/`lnks` in a `#[cfg(windows)]` backend module, expose narrow commands to the frontend; `IApplicationActivationManager` should be reachable the same generated-binding way (same caveat as Flutter: spike it).
- Tray+hotkey: **best first-party story of all candidates** — core tray with click events and an official shortcut plugin; no third-party plugin risk.
- UI: full web stack freedom (any HTML/CSS/JS framework) inside evergreen Chromium — drag-and-drop, keyboard navigation and DOM accessibility come free from the web platform; the cost is designing Fluent look yourself (or hand-metrising Win11 styling in CSS).
- Porting from C#/Avalonia: highest learning curve of the web options — Rust ownership/async/backends plus TypeScript frontend; a C# solo dev should budget the Rust backend as the long pole, but the actual COM surface needed (a handful of interfaces) is small.

### Gaps
- Whether a Tauri MSVC binary needs the VC++ 2015–2022 redistributable on a clean Windows 11 VM (and whether to bundle `vc_redist` via the documented installer hook) was not verified with a primary "guaranteed present" statement; the installer doc's own hook example implies it cannot be assumed.
- A portable (installer-less) Tauri exe's behaviour when WebView2 is missing was not documented in the fetched pages (the `skip`/installer logic is installer-centric).
- Size figures are from marketing/comparison blogs, not Tauri's own benchmarks.
- `IApplicationActivationManager` availability in the current `windows` crate feature set was not directly verified.

## 3. Electron — size, zero-install, COM via FFI vs native module

### Takeaway
The only candidate that is unconditionally zero-install (it bundles Chromium + Node), with the strongest built-in tray/hotkey APIs and the weakest/most expensive story for the one thing GroupTasker cannot lose: shell COM. You pay 100+ MB (reports range widely) and a native-addon/FFI spike for `IShellLinkW`.

### Cited Findings
- Electron bundles its own Chromium and Node.js in every app, which is why "even simple Electron apps are 100–200 MB" in one 2025 comparison, while a Tauri build of the same class of app was under 12 MB installed — [Source](https://docufiy.com/blog/tauri-vs-electron-desktop-apps-2025)
- Size reports conflict substantially: ~40 MB minimum binary in one comparison table — [Source](https://applicationize.me/tauri-vs-electron-2025-which-desktop-app-framework-wins-on-speed-security-and-features); ~150–165 MB hello-world in another — [Source](https://chenguangliang.com/en/posts/blog172_flutter-vs-electron-desktop); ~384 MB empty-app Windows installer in a benchmark cited by DEV — [Source](https://dev.to/aitecharchive/wails-vs-electron-wails-wins-size-electron-wins-ecosystem-1foc)
- Tray is a built-in main-process class (`new Tray(image)`, `setContextMenu`, tooltip), gated on the `ready` event — [Source](https://electronjs.org/docs/latest/api/tray)
- Global hotkeys are built in (`globalShortcut.register(...)` works without app focus; registration "silently fail[s]" if another app owns the accelerator; unregister on `will-quit`) — [Source](https://www.electronjs.org/docs/latest/api/global-shortcut)
- For COM/Win32 there is no official Electron API; the practical FFI route is Koffi, a Node FFI module with prebuilt binaries (no C++ compiler needed for install), MIT-licensed, actively released through 2026 (3.4.0 on 2026-11-30) — [Source](https://koffi.dev/); [Source](https://koffi.dev/changelog)
- Koffi under Electron's embedded Node has a documented ABI pitfall: prebuilds for standard Node "fail to load" under Electron's different `NODE_MODULE_VERSION`, requiring the embedder to inject a matching `koffi.node` prebuild via `extraResources` — [Source](https://github.com/deepseek-ai/deepseek-harness/discussions/6461)

### Inferences
- Zero-install: **yes, unconditionally** — nothing to pre-install on any Windows 10/11 machine; the cost is entirely footprint.
- COM: the expensive path. Options are (a) Koffi FFI with hand-declared COM vtables for `IShellLinkW`/`IPersistFile`/`IPropertyStore` (no ready-made Electron-friendly shell-link binding was found; Koffi examples cover plain Win32 functions like `MessageBoxW`), or (b) a custom native Node-API addon in C++ rebuilt against each Electron version. Either way this is the single largest technical risk in the Electron column, and the Electron-upgrade treadmill (Chromium/Node majors) recurs yearly.
- Tray+hotkey: strongest of all candidates — first-party, documented, main-process singletons.
- UI: excellent web UI freedom identical to Tauri's, with a pinned Chromium version (consistent rendering, but you own security updates via Electron upgrades).
- Porting: JavaScript/TypeScript frontend is a moderate lift from C#; the main-process/native side is where effort concentrates.

### Gaps
- No maintained, Electron-ready `IShellLink` binding (Koffi or otherwise) was found; the Koffi COM-vtable effort for `IShellLinkW` + `IPersistFile` + AppUserModelID property store is unestimated.
- The conflicting size reports (40 MB vs 150 MB vs 384 MB) were not reconciled — packaging choices (asar, compression, installer vs installed size, debug vs release) explain part of the spread; contradicted by [Source](https://applicationize.me/tauri-vs-electron-2025-which-desktop-app-framework-wins-on-speed-security-and-features); [Source](https://dev.to/aitecharchive/wails-vs-electron-wails-wins-size-electron-wins-ecosystem-1foc)

## 4. Go options — Fyne (CGo/OpenGL), Wails (WebView2), govcl/LCL, go-ole for shell automation

### Takeaway
Go splits into two realities: Fyne is a self-drawn OpenGL toolkit (no end-user setup, built-in tray, but a non-native, game-engine-style UI and no verified COM/hotkey story), while Wails v3 (stable only since Oct 2026) is "Tauri with a Go backend" and inherits both the WebView2 economics *and* the unverified Go-side COM question. govcl/LCL is a niche native-controls binding that needs a DLL beside the exe.

### Cited Findings
- Fyne requires Go + a C compiler + system graphics driver **for development** (MSYS2/MinGW recommended on Windows), and states explicitly: "your Fyne applications will not require any setup or dependency installation for end users" — [Source](https://docs.fyne.io/started/quick/)
- Fyne renders through OpenGL via go-gl/go-glfw bindings (`pkg.go.dev/fyne.io/desktop` describes "We use OpenGL (through the go-gl and go-glfw…)") — [Source](https://pkg.go.dev/fyne.io/desktop)
- Fyne has built-in system-tray support on Windows/macOS/Linux since v2.2.0 (`SetSystemTrayMenu`, `SetSystemTrayIcon`), wrapping the Fyne-maintained `systray` library, a GTK-free fork of getlantern/systray supporting Windows explicitly — [Source](https://docs.fyne.io/explore/systray.html); [Source](https://github.com/fyne-io/systray)
- A January 2025 Fyne issue shows tray-icon conversion errors on Windows 11 in v2.5.3 (icon set as PNG sometimes falls back to the app icon) — [Source](https://github.com/fyne-io/fyne/issues/5389)
- Wails v2's Windows guide offers `-webview2` strategies: `download` (prompt + run official bootstrapper), `embed` (bootstrapper embedded in the binary, "~150k" extra), `browser` (open download page, app exits), `error` — [Source](https://wails.io/ja/docs/guides/windows)
- Wails v3.0.0 was released 26 October 2026 with multiple windows, system tray, native menus and generated bindings; its tray docs specify Windows icons of 16×16 or 32×32 PNG/ICO — [Source](https://wails.io/blog/wails-v3-released); [Source](https://wails.io/features/menus/systray/); [Source](https://wails.io/features/windows/multiple/)
- An independent empty-app benchmark cited in 2026 puts Wails at ~11 MB Windows installer vs ~384 MB for Electron — [Source](https://dev.to/aitecharchive/wails-vs-electron-wails-wins-size-electron-wins-ecosystem-1foc)
- GoVCL binds Lazarus LCL via `liblcl` ("Cross-platform Golang GUI library, The core binding is liblcl… created by Lazarus") — [Source](https://pkg.go.dev/github.com/ying32/govcl); usage requires copying `libvcl.dll`/`libvclx64.dll` (or `liblcl.dll`) next to the executable — [Source](https://github.com/lexesv/govcl-1)

### Inferences
- Fyne zero-install: yes for end users (single native exe, OpenGL driver is inbox on Windows); but its UI is fully custom-drawn widgets, so achieving a modern Win11 Fluent multi-window launcher with drag-and-drop and strong keyboard navigation means fighting the toolkit, and accessibility is custom-drawn-canvas risk (untested here).
- Wails zero-install: same WebView2 analysis as Tauri (section 2) — the v2 `embed` strategy (~150 kB, per Wails docs) vs Tauri's ~1.8 MB embedded bootstrapper are *different accounting* (Tauri's figure is installer-size delta; Wails' is binary delta) and should be re-measured for v3 before quoting either.
- Shell COM in Go: neither Fyne nor Wails ships shell APIs; the realistic routes are `go-ole` (generic COM automation) or `golang.org/x/sys/windows` syscalls. No primary-source example of `IShellLink` via go-ole was found in this survey — this is the load-bearing unknown for both Go options.
- Tray+hotkey: Fyne tray is built in (with the icon-format caveat above); Wails v3 tray is first-party; an official Wails global-hotkey feature was not found (v2-era apps used third-party systray packages as workarounds).
- Porting from C#: Go is the gentlest new language here (simple syntax, fast compile), but Fyne's widget model and Wails' generated-bindings model are both foreign; govcl's Delphi-style component model is the closest to WinForms thinking yet carries the extra-DLL artifact and a small, fork-fragmented ecosystem (multiple `pkg.go.dev` mirrors of govcl).

### Gaps
- No verified `go-ole` (or syscall) recipe for `IShellLinkW`/`IPersistFile` .lnk creation, AppUserModelID property store, or `IApplicationActivationManager` was found — a spike is mandatory before costing Wails/Fyne.
- No reliable Fyne or govcl Windows binary-size figure was found.
- Wails v3's WebView2 handling specifics (embed vs download defaults, offline story) were not re-verified against the v3 docs beyond the v2 guide; v3 is also only ~6 weeks past its first stable release at the survey date (Dec 2026), so production soak is thin.
- Fyne/govcl keyboard-navigation and screen-reader accessibility were not verified from primary sources.

## 5. C++ native — wxWidgets vs Dear ImGui (DX11) vs Slint C++ vs raw Win32 + WebView2

### Takeaway
C++ is the only column where shell COM is *native* (the `.lnk` APIs are COM by design, and C++ `com_ptr` smart pointers are the reference usage), and where a single small exe with no runtime question is achievable — but every UI path except raw Win32+WebView2 trades away either modern look (wxWidgets' classic native controls), accessibility (Dear ImGui), or maturity (Slint), and raw Win32+WebView2 concentrates all window/host plumbing on the solo dev.

### Cited Findings
- Microsoft documents shell links as COM-based: "applications create a Shell Link object by using the IShellLink interface" and persist it via `IPersistFile`/`IPersistStream` — the exact interfaces a C++ backend would use natively — [Source](https://learn.microsoft.com/zh-cn/windows/win32/shell/links)
- wxWidgets "uses native widgets wherever possible, providing the correct look, feel and behavior to GUI applications on Windows, macOS and Linux/GTK" — [Source](https://wxwidgets.org/)
- wxWidgets remains actively released in 2026: 3.2.11 and 3.3.3 were released in July 2026 — [Source](https://wxwidgets.org/news/2026/07/wxwidgets-3.2.11-and-3.3.3-released/); the releases page also lists a 3.2.12 — [Source](https://github.com/wxwidgets/wxwidgets/releases)
- Dear ImGui's maintainer states it "was designed to easily create debug tools and internal development tools" and that "screen readers… currently won't work with GUI created with dear imgui" (Jan 2024, still the cited position) — [Source](https://github.com/ocornut/imgui/issues/4122); a May 2026 accessibility feature-request thread reaches the same conclusion (the app presents as a blank canvas to a screen reader without an accessibility layer such as AccessKit) — [Source](https://github.com/ocornut/imgui/issues/8022)
- Slint is a declarative GUI toolkit for Rust, C++, JavaScript and Python; its README states it "supports keyboard based navigation of many widgets" and that "basic infrastructure for assistive technology like screen readers is in place" — [Source](https://github.com/bjorn/slint)
- One documented Electron→C++/WebView2 migration reports shrinking an app bundle "from 1GB to 10MB" by using the system WebView2 (already present on Windows 10 2004+/11) instead of shipping Chromium, with the C++ side handling window management, tray and process safety — [Source](https://medium.com/@alberto.cerea84/from-electron-to-c-webview2-how-we-shrunk-our-bundle-from-1gb-to-10mb-7bf7ddcdc3e6)

### Inferences
- wxWidgets: fastest route to a *native-controls*, accessible, single-exe C++ app with native COM; the look is classic Windows controls rather than Win11 Fluent/Acrylic, there is no modern designer story, and multi-window drag-and-drop is hand-built against sizers/events. For a C# dev this is a big velocity drop (C++ memory/ownership, CMake, event tables) for a dated-looking UI.
- Dear ImGui (DX11): tiny, fast to throw together for internal tools, and the C++ backend gives native COM — but by its author's own statement it has no screen-reader accessibility, which conflicts directly with GroupTasker's keyboard-navigation requirement; retained-mode behaviours (focus order, semantics) would all be hand-rolled. Not recommended despite the small footprint.
- Slint (C++): the modern-looking declarative option (own `.slint` DSL, live-preview tooling) with keyboard navigation and basic assistive-tech infrastructure; still the least battle-tested of the four, tray/hotkey would be hand-written Win32 around the toolkit, and a C# dev must learn both C++ and a new UI language.
- Raw Win32 + WebView2: best long-term shape — web frontend gives modern UI/drag-and-drop/DOM accessibility for free, C++ backend gives reference-grade COM, and the artifact is a small exe + (optionally) a tiny bootstrapper when WebView2 is missing. The cost is all upfront: message pump, DPI awareness, tray (`NOTIFYICONDATA`), `RegisterHotKey`, WebView2 host lifecycle/error handling, and installer/bootstrapper plumbing are yours.
- Across all C++ paths, static CRT linking (`/MT`) can in principle remove the VC++ redistributable question entirely; this survey did not verify current binary-size impact.

### Gaps
- No primary-source binary-size figures for wxWidgets/static-CRT, Slint, or ImGui builds were collected; the ~10 MB figure is a single blog migration anecdote.
- Qt (the usual fifth C++ option) was out of the assigned scope and is not assessed here; its licensing/size trade-offs would need a separate look.
- Slint's Windows tray/hotkey story and the completeness of its assistive-technology support beyond the README claim were not verified.
- Whether wxWidgets 3.2/3.3 renders convincingly "Windows 11-like" (dark mode, Mica-adjacent surfaces) with native controls was not verified; forum reports of old-style appearance persist.

## 6. Also-rans briefly — JUCE, Sciter, Ultralight, Avalonia (control case)

### Takeaway
JUCE and Ultralight are paid-license ecosystems aimed at audio/games rather than tray launchers; Sciter is a niche HTML-UI DLL with workable licensing but a tiny ecosystem; Avalonia (the incumbent) is the control case: zero *manual* install via self-contained/NativeAOT publishing, but it still *ships* a .NET runtime — which is precisely what the parent investigation is trying to escape.

### Cited Findings
- JUCE is dual-licensed (GPL/community vs commercial JUCE licence) — [Source](https://github.com/juce-framework/JUCE/blob/master/LICENSE.md); [Source](https://juce.com/get-juce/)
- Sciter distributes its engine as native libraries (`sciter.dll` on Windows) under published-SDK terms described on its pricing page — [Source](https://sciter.com/prices); the product itself is an HTML/CSS/JS desktop engine — [Source](https://sciter.com/)
- Ultralight pricing (2026): Free tier limited by revenue, Indie $395/title (+$99/yr renewals), Pro $4,500/title (+$1,000/yr) — [Source](https://ultralig.ht/pricing); its public GitHub repo contains only licensing/third-party notices, the engine source being proprietary — [Source](https://github.com/ultralight-ux/ultralight)
- Avalonia documents NativeAOT publishing as "Self-contained deployment without requiring .NET runtime installation" with smaller size when combined with trimming — [Source](https://docs.avaloniaui.net/docs/deployment/native-aot); its `TrayIcon` control "is supported on Windows, macOS, and some Linux distributions" — [Source](https://docs.avaloniaui.net/controls/navigation/trayicon); Avalonia's Windows page advertises single-file/NativeAOT publishing with "no runtime for the user to install" — [Source](https://avaloniaui.net/avalonia/windows)

### Inferences
- JUCE: capable C++ framework, but it is audio-plugin-centric, commercially licensed for closed-source use above indie thresholds, and its UI model buys nothing a launcher needs.
- Sciter: genuinely tiny footprint and a real HTML/CSS UI (including drag-and-drop), with a C++ backend for native COM; the risk is ecosystem size (single-vendor, niche) and licensing fine print for distribution.
- Ultralight: HTML rendering without a browser's JS ecosystem depth, paid tiers before scale, and a public repo that shows little recent activity — highest vendor risk of the four for a solo dev.
- Avalonia control: if the constraint is literally "no .NET runtime *shipped*", Avalonia self-contained/NativeAOT fails the letter of it (the runtime is in the artifact) while passing "no runtime *installed by the user*"; trimming/NativeAOT also constrains reflection-heavy COM interop patterns that a C# port would otherwise reuse.

### Gaps
- No Sciter/Ultralight tray, hotkey, or accessibility documentation was verified; all three C++ also-rans would need hand-written Win32 for tray/hotkey regardless.
- No current Avalonia self-contained/NativeAOT size figure was collected in this survey.

## 7. .NET Framework 4.8 (WPF/WinForms) — the "inbox runtime" option

### Takeaway
On Windows 11 and Windows 10 1903+ this is a truly zero-install option (4.8/4.8.1 is preinstalled and in-place serviced), with the simplest COM interop of any candidate for a C# developer — but the assigned floor is Windows 10 **1809**, which ships only with 4.7.2 preinstalled, so a 4.8-targeted app needs either a 4.7.2 target or a bundled 4.8 installer on exactly that version.

### Cited Findings
- Microsoft's system-requirements table: Windows 11 (original) ships .NET Framework 4.8, Windows 11 22H2+ ships 4.8.1; Windows 10 1903 through 22H2 ship 4.8; **Windows 10 1809 (Oct 2018 Update) ships 4.7.2 preinstalled with 4.8 listed as "Installable separately"** — [Source](https://github.com/dotnet/docs/blob/main/docs/framework/get-started/system-requirements.md)
- The same table footnotes that Windows 10 versions are out of support except 21H2 and 22H2 (i.e. in 2026 the supported Windows 10 floor is effectively 21H2/22H2, both 4.8-inbox) — [Source](https://github.com/dotnet/docs/blob/main/docs/framework/get-started/system-requirements.md)
- Shell links are COM-based (`IShellLink` + `IPersistFile`), which in .NET Framework means COM-reference/interop-assembly calls from C# with no FFI layer — [Source](https://learn.microsoft.com/zh-cn/windows/win32/shell/links)

### Inferences
- Zero-install: **yes on Win11 and Win10 1903+** for a 4.8-targeted app; on a pristine 1809 machine a 4.8-targeted app will not start until 4.8 is installed (4.7.2 cannot run it). Targeting 4.7.2 instead maximises inbox compatibility (1809 included, forward-compatible on 4.8/4.8.1 due to .NET Framework's in-place servicing model) at the cost of ~4.8-era APIs — this trade-off is the single decision point for this option.
- COM/tray/hotkey: the lowest-effort combination for this developer — C# COM interop for `IShellLinkW`/`IPropertyStore`, WinForms `NotifyIcon` or WPF tray plumbing, and `RegisterHotKey` P/Invoke are all first-hand patterns for a C# dev; no new language, no FFI marshalling by hand.
- UI: WPF/WinForms give native Windows controls and full keyboard/UI-Automation accessibility, but a modern Win11-Fluent multi-window drag-and-drop UI is a custom-rendering effort on WPF (or WebView2-hosted HTML on top of Framework, which reintroduces the WebView2 question); Avalonia XAML does not carry over to WPF unchanged.
- Ecosystem: .NET Framework is a servicing-only, Windows-component runtime (4.8.1 is the current inbox version on newer OS builds); no new feature development should be assumed in 2026, but security servicing is tied to the OS.

### Gaps
- In-place upgrade specifics (exact behaviour of a 4.7.2-targeted app on 4.8.1, and of a 4.8-targeted app on a merely-4.7.2 machine) are stated as inference from the table, not verified against a servicing document in this survey.
- No shipped-size figure was collected (the runtime is inbox, so artifact size is app-only); no source was fetched on WPF-vs-WinForms Fluent fidelity or on tray behaviour after Explorer restart.

## 8. Cross-stack scoring against GroupTasker criteria

### Takeaway
There is no candidate that is simultaneously single-exe, zero-install on *every* Win10 1809+ machine, first-party tray+hotkey, reference-grade shell COM, and cheap for a C# solo dev. The realistic shortlist is Tauri 2 (best balance, Rust learning cost, WebView2 edge case handled by the installer), Flutter (verified `IShellLink`, easiest new language, folder-not-exe + plugin churn), .NET Framework 4.7.2/4.8 (lowest porting cost, fails the "no .NET runtime" premise and the pristine-1809 case), and Wails v3 (Tauri-like shape with a gentler backend language, but days-old stable release and unverified COM/hotkey). Electron buys tray/hotkey certainty with 100+ MB and a COM spike; C++ paths are correct but slow for one developer.

### Cited Findings
- Flutter folder distribution (exe + DLLs + `data/` + 3 application-local VC++ DLLs) and its `win32`/`fluent_ui` guidance — [Source](https://docs.flutter.dev/platform-integration/windows/building); Dart `IShellLink` surface — [Source](https://pub.dev/documentation/win32/latest/win32/IShellLink-class.html)
- WebView2 inbox status (all Win11, all eligible Win10, rare edge cases remain) — [Source](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/evergreen-vs-fixed-version); Tauri bootstrapper size ladder 0 / ~1.8 MB / ~127 MB / ~180 MB — [Source](https://v2.tauri.app/distribute/windows-installer/)
- Electron built-in tray/hotkey — [Source](https://electronjs.org/docs/latest/api/tray); [Source](https://www.electronjs.org/docs/latest/api/global-shortcut); Koffi-under-Electron ABI workaround — [Source](https://github.com/deepseek-ai/deepseek-harness/discussions/6461)
- Fyne end-user no-setup + OpenGL/CGo dev prerequisites — [Source](https://docs.fyne.io/started/quick/); Wails v3.0 stable 26 Oct 2026 with tray/multi-window — [Source](https://wails.io/blog/wails-v3-released)
- ImGui screen-reader limitation (maintainer statement) — [Source](https://github.com/ocornut/imgui/issues/4122); wxWidgets native-widgets positioning and 2026 releases — [Source](https://wxwidgets.org/); [Source](https://wxwidgets.org/news/2026/07/wxwidgets-3.2.11-and-3.3.3-released/)
- .NET Framework preinstalled versions by OS (1809 = 4.7.2 only; 1903+/Win11 = 4.8+) — [Source](https://github.com/dotnet/docs/blob/main/docs/framework/get-started/system-requirements.md)

### Inferences

Scoring key: ● strong / ◐ workable with caveats / ○ weak or unverified. Judgements synthesise sections 1–7.

| Stack | Zero-install single artifact | Shell COM (.lnk/AUMI) | Tray + hotkey | Modern UI + a11y | Typical size | Ecosystem health 2026 | Port effort from C#/Avalonia |
|---|---|---|---|---|---|---|---|
| Flutter (Dart) | ◐ folder/zip, VC DLLs bundled local; MSIX single-artifact w/ cert friction | ● `IShellLink` verified in `win32`; `IApplicationActivationManager`/`IDispatch` unverified | ◐ third-party `nativeapi` packages, rebuilt 2026, churn | ◐ `fluent_ui` Fluent fidelity; Windows a11y unverified | ~25–46 MB (anecdotal) | ● framework stable; desktop plugins ◐ | ◐ new Dart language, declarative UI |
| Tauri 2 (Rust+WebView2) | ◐ Win11 truly nothing; Win10 edge case → bootstrapper download (0 MB) or +127 MB offline | ● `windows` crate / `winsafe` / `lnks` in Rust backend | ● core tray + official shortcut plugin | ● any web stack, DOM a11y/drag-drop | ~3–12 MB + bootstrapper (secondary reports) | ● active 2.x line | ○ Rust + TS, steepest web option |
| Electron | ● bundles Chromium+Node, nothing to install | ○ Koffi/native-addon spike, ABI rebuilds per Electron major | ● both built-in official | ● web UI, pinned Chromium | 100–384 MB (reports conflict) | ● most mature | ◐ JS/TS moderate; native side costly |
| Go — Fyne | ● single exe, no end-user setup | ○ go-ole/syscall recipe unverified | ◐ tray built-in (icon caveats); hotkey unverified | ○ custom-drawn OpenGL widgets, non-native look | not found | ◐ active v2.x | ◐ Go easy, GUI model foreign |
| Go — Wails v3 | ◐ single exe + WebView2 bootstrapper strategy like Tauri | ○ same go-ole unknown as Fyne | ◐ tray first-party in v3; official hotkey not found | ● web UI | ~11 MB empty-app benchmark | ◐ v3.0 stable only since Oct 2026 | ◐ Go backend gentler than Rust |
| C++ — wxWidgets | ● single exe (static link/Runtime caveats) | ● native COM reference path | ◐ hand-written Win32 tray/hotkey | ◐ native controls/a11y, classic (non-Fluent) look | small (no sourced figure) | ● mature, 2026 releases | ○ C++ velocity drop |
| C++ — Dear ImGui | ● single tiny exe | ● native COM in same process | ◐ hand-written | ○ no screen-reader a11y per maintainer | tiny (no sourced figure) | ● very active | ○ + a11y debt vs keyboard-nav requirement |
| C++ — Slint | ● single native exe | ● native COM in C++ backend | ◐ hand-written around toolkit | ◐ modern declarative; assistive tech "basic infrastructure" | not found | ◐ active but younger | ◐ new DSL + C++ |
| C++ — raw Win32+WebView2 | ◐ small installer/exe; WebView2 inbox on Win11, bootstrapper needed for pristine Win10 | ● native COM, web frontend | ◐ all hand-written (`RegisterHotKey`, `NOTIFYICONDATA`) | ● web UI + native backend | ~10 MB (single anecdote) | ● WebView2 is a supported OS component | ○ highest upfront host-code effort |
| JUCE / Sciter / Ultralight | ◐ single exe + engine DLL (Sciter/Ultralight) | ◐ C++ backend COM possible | ○ hand-written | ◐ HTML UI (Sciter/Ultralight); JUCE audio-centric | not found | ○ paid licences / niche / stale signals | ○ new C++ framework each |
| Avalonia self-contained/NativeAOT (control, excluded by premise) | ◐ zero *manual* install, but runtime ships in artifact | ● C# COM interop | ● `TrayIcon` documented on Windows | ◐ incumbent XAML UI | not collected | ● active | ● lowest (existing codebase) |
| .NET Framework 4.8 WPF/WinForms | ◐ zero-install Win11/Win10 1903+; pristine 1809 needs 4.7.2 target or 4.8 install | ● C# COM interop, no FFI | ● standard WinForms/WPF patterns | ◐ native a11y; Fluent look is custom work | app-only (runtime inbox) | ◐ servicing-only component | ● lowest (same language) |

Recommended decision order for the report writer to test:
1. **Tauri 2** if "no runtime shipped/installed by the user" is the hard line and Rust is acceptable — spike `IShellLinkW` + AUMI `IPropertyStore` + `IApplicationActivationManager` via `windows` crate, and a clean-VM test for missing WebView2 *and* missing VC++ redistributable.
2. **Flutter** if Dart is acceptable and a distributable *folder* (or MSIX) satisfies "single artifact" — spike `win32` `IShellLink` save path, `tray_manager` after Explorer restart/elevation, and one cross-app drag of a `.lnk`.
3. **.NET Framework (target 4.7.2 or 4.8)** as the low-risk engineering fallback, explicitly recording that it violates the "without .NET runtime" premise in spirit (inbox Framework dependency) and needs the 1809 caveat decided.
4. **Wails v3** only after a go-ole COM spike and a hotkey answer; treat its Oct-2026 stable release as new.
5. **Electron** only if size is irrelevant and the team accepts a native-addon COM spike plus yearly Electron-major rebuilds.
6. **C++ (raw Win32+WebView2, or wxWidgets if native controls suffice)** as the long-term minimal-footprint path if solo-dev velocity can absorb the upfront cost; avoid Dear ImGui for this product given the accessibility finding.

### Gaps
- `IApplicationActivationManager` and `IDispatch` (WScript.Shell-style) automation were not verified in *any* candidate's generated bindings (Dart `win32`, Rust `windows`, go-ole, Koffi); every stack's AUMI/UWP-activation story therefore rests on a spike, not on this survey's sources.
- Icon extraction (`SHGetFileInfo`/`ExtractIconEx`/`ExtractIconExW` + `HICON`→image) was not verified per-stack from primary sources.
- Windows 11 taskbar behaviour for *pinned* launcher shortcuts (what the OS permits a third-party app to pin programmatically) is an OS-policy question outside all sources gathered here and may constrain GroupTasker features regardless of stack.
- No candidate was sized by building a hello-world in this survey; all size numbers are secondary reports with the conflicts noted in sections 1–3.
- Clean-VM verification (stock Win11; stock Win10 1809/22H2 with WebView2 and VC++ redistributable removed) remains undone for every stack.
