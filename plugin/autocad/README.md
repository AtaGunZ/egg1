# BIMCheck for AutoCAD

Check the **open drawing** against the building regulation without leaving AutoCAD. Type `BIMCHECK`: the drawing is read from AutoCAD, checked
on your own PC, and the findings appear in a panel docked next to the drawing. **Click a finding and AutoCAD zooms to the offending
objects and selects them.** Nothing is uploaded anywhere; the engine listens on `127.0.0.1` only.

> **Status: first build, not yet run inside AutoCAD.** It compiles for both AutoCAD generations and the engine side is covered by tests, but
> there is no AutoCAD in the development environment, so the first run on a real Windows machine is the next milestone (see *First run checklist*).

## Commands

| Command | What it does |
|---|---|
| `BIMCHECK` | Read the drawing, check it, show the findings in the panel. The first check in a session starts the engine (a few seconds). |
| `BIMCHECKPANEL` | Open the panel without re-checking. |
| `BIMCHECKAUTO` | Turn "re-check on every save" on or off (default on, once a drawing has been checked). |
| `BIMCHECKEXPORT` | Write what the engine receives to `<drawing>.bimcheck.json` next to the drawing, for support and for collecting test drawings. |

## How it works

```
AutoCAD drawing --(plugin reads model space + blocks, with object handles)--> JSON
   --> local engine (Python, 127.0.0.1) --> findings with element_handles
   --> panel (WebView2) shows them --click--> plugin zooms AutoCAD to those handles
```

* `src/DrawingExporter.cs` writes the **CAD export** (docs/CONTRACT_CHANGES.md): lines, polylines, circles, arcs, ellipses, text, hatches, blocks with
  attributes, dimensions, solids, splines, leaders, all with the AutoCAD handle. Block content is addressed by the insert's handle.
* `src/EngineHost.cs` starts `python -m bimcheck.server` on a free port, waits for `/api/health`, and stops it with AutoCAD. The engine is also
  told AutoCAD's process id, so a crash never leaves it running.
* `src/CheckService.cs` keeps AutoCAD responsive: only the drawing read runs on the main thread, the engine work runs in the background.
* `src/ReviewPalette.cs` is the docked panel (the existing review UI in WebView2). `web/js/app.js` detects the panel and, instead of a 3D view,
  posts `{type:"zoom", handles:[...]}` when a finding is selected.
* `src/Zoomer.cs` resolves handles to objects, zooms the view (switching to the Model tab if needed) and selects them.
* `src/ProjectBinding.cs` stores the engine project id in the DWG (named objects dictionary), so a drawing keeps its project and decisions.

## Install (developer / pilot)

Needs the .NET 8 SDK to build, and on the PC that runs AutoCAD: Python 3.10+, and the Microsoft Edge WebView2 Runtime (already present on Windows 11).

```bash
plugin/autocad/build-bundle.sh                   # builds dist/BimCheck.bundle
pip install -r plugin/autocad/dist/BimCheck.bundle/Contents/engine/engine-requirements.txt
```

Copy `BimCheck.bundle` to `%ProgramData%\Autodesk\ApplicationPlugins\` (all users) or `%APPDATA%\Autodesk\ApplicationPlugins\` (one user) and restart
AutoCAD. It loads on startup; there is nothing to `NETLOAD`.

Supported: AutoCAD 2021-2024 (`net48`, AutoCAD.NET 24.3) and AutoCAD 2025-2026 (`net8.0-windows`, AutoCAD.NET 25.1). Not supported: AutoCAD LT and AutoCAD
for Mac (they cannot load .NET plugins). AutoCAD 2027 needs a `net10.0-windows` target.

Settings (optional) live in `%APPDATA%\BimCheck\settings.json`: `AutoCheckOnSave`, `EngineUrl` (use an engine you started yourself, e.g.
`http://127.0.0.1:8765`), `PythonPath`. Environment: `BIMCHECK_ENGINE_ROOT`, `BIMCHECK_PYTHON`.

## First run checklist (needs AutoCAD on Windows)

1. Bundle loads at startup; the command line says "BIMCheck loaded".
2. `BIMCHECK` on a real approval drawing: panel opens, engine starts, findings appear. Compare the parcel and footprint areas with the web app on the same DWG.
3. Click a finding with handles (setbacks, TAKS, a room): the view zooms and the objects are selected. Click one without (whole-drawing finding): a hint appears.
4. Edit, save: the panel refreshes by itself.
5. Large drawing (100k+ objects): time `BIMCHECK`; the read happens on the main thread.
6. Open a second drawing: the panel switches to that drawing's project.

## Known risks and gaps

* **System.Text.Json on `net48`.** The plugin ships its own copy; if AutoCAD or another plugin loads a different version in the same process, binding can
  fail. If that happens the fix is to replace it with a small hand-written JSON writer (only the exporter and settings use it).
* **Python is a prerequisite.** Architects should not have to install it: the next step is an installer with an embedded runtime.
* **No ribbon button yet**; commands only.
* The reader covers 2D drafting objects. AutoCAD Architecture objects (walls, doors, spaces), 3D solids and xrefs are not read yet.
* Findings that are only about the drawing as a whole (no handles) cannot be zoomed to.
