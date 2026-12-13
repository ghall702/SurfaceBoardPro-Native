# Whiteboard Pro (native) — plan

A fully native Windows version of George Hall Tuition's teacher whiteboard ("Whiteboard Pro"), in
C# / WinUI 3 / Win2D on .NET 8 and the Windows App SDK. No Electron, Tauri, WebView2 or embedded
browser. It replaces the Tauri + WebView2 app in `ghall702/SurfaceBoardPro`
(branch `claude/serene-carson-rq8c2a`) and must look, behave and talk to the website the same way.

## Sources used as the spec

| Source | Used for |
|---|---|
| `SurfaceBoardPro` `README.md`, `src-tauri/src/lib.rs` | Reliability rules (durable outbox, 401/409/400 handling, 1→8 s backoff), Credential Manager key, keep-awake, close guard, identification markers |
| `SurfaceBoardPro` `src/components/whiteboard/pro-board.tsx`, `board-page.tsx`, `src/lib/whiteboard/pen.ts`, `api.ts`, `App.tsx`, `settings-dialog.tsx` | Teacher board behaviour, the device-key adaptations (heartbeat, resync merge, outbox pill), pen/touch routing, first run |
| **Website snapshot** (`whiteboard-files_3.zip`, newer than the Tauri copy) | `core.ts` (pattern pens now continue their colour cycle between strokes: `pattern:<id>@<start>`; rainbow stop order changed), `api.server.ts` (`POST /split`, `/screen-events`, worksheet edit/delete now exist), calculator (`engine.ts`, `casio.tsx`, `calc-panel.tsx`), `worksheet-panel.tsx` (edit/delete), `schemas.ts` |
| `NativeWrite` (`claude/nativewrite-initial-dev-k8mp9y`) | Input router, Win2D canvas pattern, code-only WinUI shell, updater, Inno installer, CI |
| `perfect-freehand@1.2.3` (the exact version in the Tauri app's lockfile) | Ported line by line; tests compare against the real package's output |

Where the Tauri copy and the website snapshot differ, **the website snapshot wins**, because pupils
are on the website and must see identical ink.

## Project layout

```
WhiteboardPro.sln
Directory.Build.props / Directory.Packages.props   central versions (as NativeWrite)
src/WhiteboardPro.Core      net8.0 — everything that isn't UI; builds and tests on Linux
  Model/        Obj (byte-compatible board objects), Page, Participant, BoardState, Split, Hangman
  Geometry/     PerfectFreehand, StrokeOutline (core.ts strokePath), Geometry (bbox, hitTest, lasso,
                translate, scale), ShapeRecognizer, Straighten, PatternPens, Ids
  Api/          WhiteboardApi (REST client), ClientIdentity (User-Agent, X-GHT-Client), ApiResult
  Outbox/       Outbox (durable, sequential), OutboxStore (atomic JSON file), OutboxPolicy (status rules)
  Realtime/     PhoenixSocket (Supabase Realtime protocol), RealtimeChannel (self-healing), Messages
  Sync/         Resync (server state + pending ops merge), Heartbeat (30 s, wake/resume/network)
  Input/        InputRouter, InputSettings, PointerInput (from NativeWrite)
  Calculator/   CalcEngine: the website's own engine.ts (transpiled to JS) run by Jint
  Worksheets/   question crop/stack maths, text-item model for upload
  Pdf/          PdfWriter (JPEG pages → A4 landscape PDF, as export.ts/jsPDF)
  Updates/      ReleaseInfo (from NativeWrite: parse latest release, compare versions, verify SHA-256)
  Settings/     AppSettings (JSON, never holds the key), Log redaction
src/WhiteboardPro.App       net8.0-windows10.0.22621.0 — code-only WinUI 3 (no .xaml), Win2D
  Platform/     CredentialStore (CredRead/CredWrite), KeepAwake (SetThreadExecutionState), Pdfium text
  Shell/        Program, App, MainWindow (setup → idle → board), close guard
  Board/        BoardCanvas (one swap chain: dry pages + wet ink), BoardRenderer, BoardController
  Panels/       Toolbar, Students, Worksheets, Calculator (Casio), Hangman, Settings + Test your pen, overlays
  Services/     Updater, Pickers, Log
tests/WhiteboardPro.Tests   xUnit, net8.0 (Linux and Windows)
installer/WhiteboardPro.iss  Inno Setup (per-user, /RELAUNCH for in-app updates)
build.ps1                    test + publish x64/arm64 + installers
.github/workflows/windows.yml
```

## Reused from NativeWrite

* `Core/Input/InputRouter.cs`, `InputSettings.cs`, `PointerInput.cs` — almost verbatim. Pen beats
  touch, palm rules (pen inking, pen in range in the last 1 s, < 250 ms after pen-up, contact > 50 DIP,
  low touch confidence), one-finger pan, two-finger pinch, eraser end, barrel button mapping. Changes:
  mouse left draws / middle pans (this app's rule), no inertia by default.
* `App/Editor/InkCanvasHost.cs` — the single opaque `CanvasSwapChainPanel` with a dry layer (cached
  pages, redrawn at most once per frame) and a wet layer (live ink) presented straight from the
  pointer handler; `GetIntermediatePoints` for every digitiser sample; device-lost recovery.
* Code-only WinUI bootstrap (`Program.cs`, `App.cs` with `XamlControlsXamlMetaDataProvider`),
  `Theme`, `ToolButton`, `FloatingPanel`, `Pickers`.
* `Core/Updates/ReleaseInfo.cs` + `App/Services/Updater.cs` — check GitHub `releases/latest` on every
  start, ask *Update now / Later / Skip this version*, download this machine's setup .exe, verify its
  published SHA-256, run it silently with `/RELAUNCH=1`, exit. Portable copies open the release page.
* `installer/NativeWrite.iss`, `build.ps1`, `.github/workflows/windows.yml` — same shape.

## Libraries (kept to the minimum)

| Package | Why |
|---|---|
| Microsoft.WindowsAppSDK 1.8, Microsoft.Windows.SDK.BuildTools, Microsoft.Graphics.Win2D 1.3 | WinUI 3 + GPU 2D drawing (same versions as NativeWrite) |
| Jint | Runs the website's calculator engine unchanged, so presses compute exactly what pupils' browsers compute (a 1,100-line hand port would drift) |
| bblanchon.PDFium.Win32 | Only for the worksheet upload's text layer (positions of each text run). `Windows.Data.Pdf` renders pages but can't give text |
| xunit, Microsoft.NET.Test.Sdk | Tests |

Deliberately **not** used: `supabase-csharp` (pulls Newtonsoft and a dozen packages, and can't set the
app's User-Agent / `X-GHT-Client` on the websocket). Supabase Realtime is the Phoenix channel protocol
over one websocket; a small client (`Realtime/PhoenixSocket.cs`) does join, broadcast, heartbeat and
rejoin. JSON is `System.Text.Json`. HTTP is `HttpClient`. Credential Manager is `CredReadW`/`CredWriteW`.

## Key decisions

* **Byte-compatible objects.** `Obj` keeps every field it doesn't know (`JsonExtensionData`) and
  writes fields in the website's order, omitting absent ones; points are rounded to 0.1 and pressure
  to 0.01 as the API asks. Round-trip tests use samples shaped exactly like `core.ts` objects.
* **Same stroke outline.** `strokePath` options from `core.ts` (`size = width × 1.6`, thinning 0.55,
  smoothing 0.55, streamline 0.4, simulated pressure only when the stroke has none, highlighter:
  size × 1, no thinning) → perfect-freehand port → quadratic-curve path, non-zero fill. Pattern pens:
  clip to the outline, colour segment by segment along the stroke, deterministic sparkles, `@start`
  continuation. Highlighter: canvas uses 35 % `multiply`; Win2D has no multiply blend for plain
  drawing, so it draws the equivalent colour (`1 − 0.35·(1 − c)`) with `Min` blending — identical on
  paper, very slightly lighter where highlighter crosses dark ink.
* **Reliability = the Tauri rules.** Every write goes to the on-disk outbox before sending; sends are
  sequential; 2xx done; 401 pauses and asks for the key; 409 drops the op and checks in (the board has
  gone); 400/404/413/422 dropped; network errors, 5xx (and other statuses) retry forever, 1 s → 8 s.
  Survives crashes and restarts. Resync = `GET /state` with pending outbox ops replayed on top.
* **Realtime frames** match supabase-js: `realtime:<name>` topics, `phx_join` with
  `broadcast: { self: false, ack: false }`, `broadcast` events named `m`, 25 s heartbeats, rejoin with
  1 s → 8 s backoff after error/close/timeout, on network return and on wake.
* **Identification** on every HTTP request and on the websocket handshake: User-Agent
  `GHTWhiteboardPro/1.0 (Windows; Surface Pen) WhiteboardProApp` and `X-GHT-Client:
  whiteboard-pro-windows`. Only the `ghwb_` key is proof. The key lives only in Credential Manager
  (target compatible with the Tauri app's, so an existing key is picked up); logs redact `ghwb_…`.
* **Linux development.** Core + tests build and run here; the App project compile-checks here (no
  XAML files, PRI generation off on non-Windows, as NativeWrite). Windows CI builds, tests and packages.

## Milestones (commit + push after each)

1. **Shell, key setup, Credential Manager** — solution, props, code-only WinUI app, first-run key
   screen (key + optional server address, verified with `GET /whoami`), offline auto-retry every 5 s,
   idle "Start whiteboard" screen, Credential Manager store, settings file, update check on start.
2. **API client + durable outbox** — REST client with identification headers, outbox rules, atomic
   store, crash recovery; unit tests for every status rule, ordering, backoff and restart.
3. **Canvas, input, perfect-freehand** — `Obj` model + JSON round-trip tests, perfect-freehand port
   with fixtures generated from the real npm package, pattern pens, geometry, input router tests,
   Win2D board canvas with low-latency wet ink, pen/eraser/barrel/touch/mouse routing.
4. **Realtime** — Phoenix client, self-healing channels per accepted pupil, live `ink` both ways,
   `obj`/`del`/`erase`/`page`/`resync`/`ping`; frame tests against supabase-js's own frames.
5. **Heartbeat, resync, status UI** — 30 s check-in + resume/network/wake, resync merge, "Saving N…" /
   "Offline · N waiting" pill, heart check-in indicator, close guard, keep-awake.
6. **Remaining tools and panels** — highlighter, shapes + straightening, line, lasso select/move/scale,
   resize/rotate handles, text, images (file + paste), blinder, laser, undo/redo, copy/paste, pages
   (add/duplicate/delete/background/colour), PDF import (`Windows.Data.Pdf`), PDF export (save dialog;
   cancelling never ends the lesson), students panel (accept/decline, colours, width, drawing/eraser,
   remove, quality), allow-all, eyes-on-me, split + hangman + student tools, worksheets (list, upload,
   insert, edit boxes, delete, Feed to Copilot), calculator synced to pupils, ruler/protractor,
   net-quality bar, resize pages to fit (+ `/screen-events`), settings + Test your pen.
7. **Packaging** — GitHub Actions on `windows-latest`: test, publish self-contained x64 + ARM64,
   Inno Setup installers + portable zips, SHA-256 digests, release on `v*` tags (installers are what
   the in-app updater installs).
