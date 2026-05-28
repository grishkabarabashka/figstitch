# Figstitch

Unity Editor package that imports Figma frames into uGUI hierarchies via a local bridge server and Figma plugin. Supports reverse sync (Unity → Figma).

---

## Features

- **Figma → Unity** — exports PNGs and a layout manifest from Figma, then builds or updates a uGUI `RectTransform` hierarchy non-destructively
- **Unity → Figma** — exports a selected scene hierarchy back to Figma as frames
- **9-slice auto-detection** — scans alpha edges to set `spriteBorder` automatically
- **Sprite import settings** — enforces Point filter, no mipmaps, uncompressed, sRGB on all imported PNGs
- **Prefab generation** — saves each root node as a `.prefab` asset
- **Non-destructive updates** — re-running import on an existing hierarchy renames stale nodes to `_DELETED_` instead of destroying them

---

## Components

| File | Role |
|---|---|
| `FigmaImporterWindow` | Main EditorWindow (`Tools > Figstitch > Open Importer`) |
| `FigmaImporterSettings` | EditorPrefs-backed settings window (bridge URL, scale, folders) |
| `FigmaBridgeProcess` | Manages the Node.js bridge process; resolves `server.js` via `PackageInfo` |
| `LocalManifestReader` | Reads `manifest.json` written by the plugin into `NodeManifest` |
| `FigmaTextureImporter` | Applies sprite import settings; detects 9-slice borders |
| `FigmaHierarchyBuilder` | Builds/updates the uGUI `GameObject` hierarchy from `NodeManifest` |
| `FigmaHierarchyExporter` | Reverse sync: parses a scene hierarchy and POSTs it to the bridge |
| `FigmaImporterModels` | Shared data types (`NodeManifest`, `NodeInfo`, `FigmaRect`, etc.) |
| `tools/figma-bridge/server.js` | Node.js HTTP server mediating between Unity and the Figma plugin |
| `tools/figma-plugin/` | Figma plugin (code.js + ui.html) that exports PNGs and the manifest |

---

## Node naming keywords

Figma layer names drive how each node is imported. Keywords are **trailing words** (case-insensitive):

| Keyword | Result |
|---|---|
| `render` | `Image` component, simple sprite |
| `9S` | `Image` component, Sliced type, auto-detected border |
| `button` | `Image` + `Button` components |
| *(none)* | `RectTransform` only — used for FRAME / GROUP / COMPONENT containers |
| TEXT node | `TextMeshProUGUI` with font size, color, and alignment |

Examples: `PanelBG render` · `PopupBox 9S` · `ConfirmBtn button`

---

## Installation

### Unity Package Manager

**Option A — local path** (development):
```json
// Packages/manifest.json
"com.grishkabarabashka.figstitch": "file:../../figstitch"
```

**Option B — git URL** (production):
```json
"com.grishkabarabashka.figstitch": "https://github.com/grishkabarabashka/figstitch.git"
```

### Dependencies

- `com.unity.ugui` ≥ 2.0.0
- `com.unity.nuget.newtonsoft-json` ≥ 3.2.1
- Node.js in `PATH` (for the bridge server)

### Figma plugin

In Figma: **Plugins › Development › Import plugin from manifest** → select the path shown in the Settings window (`⚙ Settings… › Figma Plugin` section), which resolves to `<package-root>/tools/figma-plugin/manifest.json`.

---

## Workflow: Figma → Unity

1. Open `Tools › Figstitch › Open Importer`
2. Click **Settings…** — set Bridge URL (default `http://localhost:7788`), export scale, and output folders
3. Open Figma and run the **Figstitch** plugin (keep the plugin panel open)
4. Click **▶ Run Import** in Unity — the bridge starts automatically
5. The plugin exports PNGs and `manifest.json` to the sprites folder; Unity reads them and builds the hierarchy
6. Each Figma root frame becomes a prefab in the prefabs folder

**Bridge lifecycle**: Unity starts `server.js` on demand and kills it on domain reload or Editor quit. If Node.js is already running externally on the same port, the existing process is reused.

---

## Workflow: Unity → Figma

1. Start the bridge server (`Open Importer › Start`)
2. Open the Figstitch plugin in Figma
3. Right-click any `GameObject` in the Unity Hierarchy → **Figstitch › Export to Figma**
4. The hierarchy is sent to the bridge and reconstructed as Figma frames on the current page

---

## Settings reference

| Setting | Key | Default |
|---|---|---|
| Bridge URL | `Figstitch.BridgeUrl` | `http://localhost:7788` |
| Export Scale | `Figstitch.Scale` | `2.0` |
| Sprites Folder | `Figstitch.OutputFolder` | `Assets/_FigmaImport/Sprites` |
| Prefabs Folder | `Figstitch.PrefabsFolder` | `Assets/_FigmaImport/Prefabs` |

All settings are stored in `EditorPrefs` (OS-local, not committed to source control).
