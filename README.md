# Whiteboard Pro for Windows (native)

The teacher's whiteboard as a native Windows app: C# / WinUI 3 / Win2D on .NET 8. No Electron, Tauri,
WebView2 or embedded browser. It talks to the same website API and Supabase Realtime channels as the
web board, so pupils see exactly what they see today. See [PLAN.md](PLAN.md) for the design.

## Layout

| Folder | What |
| --- | --- |
| `src/WhiteboardPro.Core` | Plain `net8.0` library: API client, durable outbox, board model, perfect-freehand and pattern pens, realtime, class controls, worksheets, calculator engine host, PDF writer. Builds and tests on any OS. |
| `src/WhiteboardPro.App` | The WinUI 3 app (UI built in code, no XAML). |
| `tests/WhiteboardPro.Tests` | xUnit tests for Core (includes the website's own calculator tests, run in Jint). |
| `installer/` | Inno Setup script. |
| `tools/calc-engine` | Re-bundles the website's `engine.ts` into `Core/Calculator/engine.js`. |

## Build

```bash
dotnet test tests/WhiteboardPro.Tests
```

On Windows, `./build.ps1` runs the tests, publishes self-contained x64 and ARM64 builds and makes the
installers (needs Inno Setup 6). `./build.ps1 -Arch arm64 -SkipTests` for one architecture.

## Releasing

Push a tag such as `v1.0.0`. GitHub Actions builds both architectures and attaches
`WhiteboardPro-1.0.0-x64-setup.exe`, `…-arm64-setup.exe` and portable zips to a GitHub Release. Installed
copies check `releases/latest` each time they open and ask whether to update; the download is checked
against the SHA-256 digest GitHub publishes before it runs.

## Calculator engine

The on-screen Casio runs the website's own `src/lib/calculator/engine.ts`, bundled to JavaScript and run
in Jint, so it behaves identically. When the website's engine changes, run
`node tools/calc-engine/build.mjs <path to the website's src folder>` (needs Node and `npm i esbuild`) to
regenerate `engine.js` and the test fixture, then run the tests.

## Security

The `ghwb_` device key is stored in Windows Credential Manager only. It is never written to logs or
settings files. Every request identifies itself with
`User-Agent: GHTWhiteboardPro/1.0 (Windows; Surface Pen) WhiteboardProApp` and
`X-GHT-Client: whiteboard-pro-windows`; the device key is the only real proof of identity.

## Third-party

Win2D, Windows App SDK (MIT), Jint (BSD-2-Clause), PDFium (BSD-3-Clause, via bblanchon.PDFium),
Figtree font (SIL Open Font License, `src/WhiteboardPro.App/Assets/Fonts/OFL.txt`).
