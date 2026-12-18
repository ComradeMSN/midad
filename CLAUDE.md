# CLAUDE.md — Midad (Cartography & Historical Mapping Studio)

## 1. Project Identity & Core Vision
**Midad** (from Arabic *مِداد* — ink / vast expanse; written in Latin characters to bridge Arabic and English naturally) is a specialized native desktop cartography and historical mapping studio. It is a purpose-built readaptation of **Paint.NET’s speed, pixel-exactness, compact density, and keyboard shortcuts**, combined with **GIMP’s rich layer tree**, engineered specifically for multi-era, bilingual (`ENG` & `AR`) historical maps at resolutions from **1080p routinely up to 12K–16K, and max 24K (`24,000 × 12,000` px)**.

### Target Cartographic Style & Workflow
- **Visual Style:** Historical/political mapping—muted warm brownish-tan landmass (`#ABA194`), slate blue oceans (`#34587C`), crisp `1px–9px` black (`#000000`) borders and coastlines, pure red (`#FF0000`) frontlines/borders, subtle multiplied grayscale hillshade/topography, faint `0,0`-distance border/coastline glow, customizable striped occupation tints, multi-color dashed disputed borders, crisp placed flags (NO shadows on flags), bilingual (`ENG`/`AR`) straight and curved state/city/region/sea labels, and timestamp year labels (e.g., `1945` bold italic with outline stroke and drop shadow).
- **UI Theme:** Dark Mode by default (`#202020` / `#282828` panels, `1px` `#3D3D3D` borders, `#2B2B2B` workspace backdrop). Dense, compact, Paint.NET-like near-duplicate layout with zero wasted padding.
- **Zero Photo-Editor Bloat:** Do NOT build artistic photo filters (oil painting, pencil sketch, sepia, frosted glass, clouds, fractals, red-eye removal, curves/levels), do NOT include a color wheel, and NEVER destructively rasterize text.
- **Zero Unicode Emojis in UI:** NEVER use Unicode emojis (`👁`, `🔒`, `📁`, `🗑`, `⇄`, `🚩`, etc.) anywhere in the UI. All icons must be crisp `16×16` SVG vector `<Path Data="..." />` / `PathIcon` geometries in `Models/Icons.cs`, styled cleanly like Paint.NET and GIMP.
- **Pixel-Exact Cartography:** Hard-edge (non-anti-aliased) border drawing and border-preserving fills by default.

---

## 2. Tech Stack & Mandatory Engineering Rules
- **Language / Runtime:** C# / `.NET 11.0` (`TargetFramework: net11.0`, `Nullable: enable`, `CommunityToolkit.Mvvm 8.4.2`)
- **UI Framework:** Avalonia UI `12.2.0` (MVVM pattern, `x:CompileBindings="False"` on `MainWindow`)
  - **CRITICAL THEME RULE:** Uses `Avalonia.Themes.Fluent2` (`<Fluent2Theme />` in `App.axaml`). NEVER replace `<Fluent2Theme />` with `<FluentTheme />`.
  - **CRITICAL XAML RULE:** NEVER put `--` anywhere inside XML comments `<!-- ... -->` in `.axaml` files (throws `AVLN1001`).
  - **CRITICAL FLUENT2 SIZING RULE:** Compact `TextBox` (`TextBox.num`) and `ComboBox` (`ComboBox.compact`) styles MUST explicitly set `MinWidth="0"` and `MinHeight="0"` so Fluent2Theme defaults do not overflow narrow grid columns or overlap `NumericStepper` arrows. `Slider.thin` MUST have `Height="24"` so slider thumbs are never clipped.
  - **CRITICAL DATA CONTEXT & TREEVIEW RULE:** `App.axaml.cs` explicitly wires `DataContext = new MainWindowViewModel()`. `MainWindow.Loaded` and `[Eras | Global Stack]` tab switching must re-assert `SelectedLayer` when needed so `TreeView` initialization never leaves the top `Mode` & `Opacity` controls blank.
- **2D Rendering:** `SkiaSharp` (bundled transitively via `Avalonia.Desktop 12.2.0`), rendered inside `Controls/MapCanvasControl.cs` using `ICustomDrawOperation` and `ISkiaSharpApiLeaseFeature`.
  - **CRITICAL SKIASHARP 3.119 RULE:** `SKSamplingOptions` is passed to `SKCanvas.DrawImage(SKImage, SKRect src, SKRect dst, SKSamplingOptions)`, NOT `DrawBitmap`. After mutating `SKBitmap.GetPixelSpan()`, ALWAYS call `tile.NotifyPixelsChanged()`.
- **Arabic Text Shaping:** `HarfBuzzSharp` + `SkiaSharp`.
- **Geo-Projection Math:** `Proj4Net` + 3/4-point Affine/Homography/TPS landmark calibration.
- **Project Archive Format:** `.midad` (ZIP archive containing `manifest.json`, lossless PNGs of non-empty tiles, vector/label/era metadata, projection calibration, and embedded flag/reference assets).

### 2.1 Sparse 512×512 Tiled Raster Engine (12K–24K Requirement)
A single uncompressed 24K RGBA layer requires ~1.15 GB RAM and exceeds standard GPU texture limits. Therefore:
- Every raster layer is backed by `Engine/TileBuffer.cs`: a sparse `Dictionary<(int tx, int ty), SKBitmap>` of **`512 × 512`** (`SKColorType.Bgra8888`, `SKAlphaType.Premul`) tiles. Transparent/unpainted regions allocate **0 bytes**.
- Viewport rendering composites **only tiles intersecting the visible screen** (`SKFilterMode.Nearest` at `>= 100%` zoom; `SKFilterMode.Linear` + cached overview/mipmap pyramid when zoomed far out `< 25%`).
- Subtle `1px` Pixel Grid renders automatically over the canvas at `>= 400%` zoom.
- **Undo/Redo (`Engine/UndoHistory.cs`):** Command pattern (`TileEditSession` -> `TileDiffCommand`) snapshotting ONLY modified `512 × 512` tile byte arrays per stroke/fill (max 50 steps).
- **24K PNG Import/Export:** Large imported PNGs (12K–24K) are sliced into sparse `512×512` tiles (skipping fully transparent tiles). PNG export composites and streams `512px`-tall horizontal strips directly to the PNG encoder so 24K exports never exceed RAM.

---

## 3. Workspace Layout & UI Design

### 3.1 Top Area (3 Compact Rows)
1. **Row 1 (24px — Menu & Language Switcher):**
   - Menu: `File | Edit | View | Layers | Projection | Export`
   - `View` includes `Fit to Screen (Ctrl+0)` and `Actual Size 100% (Ctrl+1)`.
   - `Edit` includes `Undo (Ctrl+Z)` and `Redo (Ctrl+Y)`.
   - Right side: Global **`[ ENG | AR ]`** segmented bilingual toggle.
2. **Row 2 (34px — Quick Actions & Dynamic Tool Options Bar):**
   - Quick vector-icon strip: `New`, `Open`, `Save`, `Undo`, `Redo`, `Cut`, `Copy`, `Paste`, `Deselect`.
   - Active tool icon + name, followed by **Dynamic Tool Options** showing ONLY the parameters relevant to the active tool.
   - Uses custom reusable controls:
     - `Controls/NumericStepper.cs`: numeric `TextBox` (`MinWidth = 0`) + `▲ / ▼` `RepeatButton`s + **MouseWheel** stepping + `Enter`/focus-loss commit.
     - `Controls/PercentBar.cs`: Paint.NET-style clickable/draggable `0–100%` horizontal progress bar + **MouseWheel** stepping.
3. **Row 3 (28px — Document Tab Strip):**
   - Document tabs with mini map preview thumbnail and close button (e.g., `Europe_1945.midad`).

### 3.2 Left Dock (~215px Wide — Stacked Vertically)
1. **Top: `Tools` Box (`5-column × 2-row` Grid of `30×30px` Vector-Icon Buttons):**
   - `B` Hard Brush / Pencil
   - `E` Eraser
   - `F` Paint Bucket
   - `W` Magic Wand
   - `S` Lasso Select
   - `K` Color Picker / Eyedropper
   - `L` 4-Control-Point Line / Bezier Curve
   - `M` Move / Transform
   - `T` Text & Curved Labels
   - `G` Personal Flag & Symbol Library
2. **Bottom: `Colors` Panel (Directly Under `Tools` — NO Color Wheel):**
   - Overlapping filled Primary (`#000000`) and Secondary (`#ABA194`) squares + crisp vector `Swap (X)` button.
   - **Default Swatches (`18×18px` squares):** Pure Black (`#000000`), Frontline Red (`#FF0000`), Base Land/Background (`#ABA194`), Ocean Slate (`#34587C`), White (`#FFFFFF`), Forest Green (`#4A6B4E`), Imperial Gold (`#D4AF37`). No pre-loaded country palette!
   - **Nation colours (replaces Auto-Learned Nation Swatches, per the user 2026-12-18: no chips in Colors, they clutter):** every placed flag remembers the territory colour under it; the Nations tab of the layer dock shows them. See Round 16.
   - Compact `R / G / B / A` gradient channel bars (`Controls/ChannelSlider.cs`, 20px tall, drawn inside their own bounds; the user rejected Fluent2 `Slider` here because its thumbs overlapped the rows and number boxes) + `42px` `0–255` numeric boxes + `Hex` box (supports 6-digit RGB & 8-digit ARGB).

### 3.3 Center Canvas & Bottom Status Bar
- `#2B2B2B` workspace backdrop framing the map sheet with a subtle drop shadow and transparency checkerboard underneath (`MapCanvasControl`).
- Viewport navigation (exactly like Paint.NET, per the user): `MouseWheel` scrolls up/down, `Shift+MouseWheel` scrolls left/right, `Ctrl+MouseWheel` zooms `5%–1600%` centered on the cursor; `Space + LeftDrag` or `MiddleMouseDrag` pans; a map smaller than the window stays centered, a larger one scrolls only to its edge (+40px); `Ctrl+0` fits to screen; `Ctrl+1` jumps to `100%`.
- Bottom Status Bar (`26px` tall): `StatusMessage | Width × Height | X: ..., Y: ... | Era: ... | ENG/AR` on the left + Zoom Out (`-`), `5–1600` slider, Zoom In (`+`), and `%` readout on the right.

### 3.4 Right Dock (~250px Wide — GIMP-Style Dual-View Layer Panel)
- Top View Switcher: **`[ Eras | Global Stack ]`**
- Shared top controls: `Mode` ComboBox (`Normal`, `Multiply`, `Overlay`) + `Opacity` slider (`0–100%`) synced to `SelectedLayer`.
- Layer rows (`30px` tall):
  - Vector Eye visibility toggle (`IsVisible`), `26×18` checkerboard+color thumbnail (`ThumbBrush`), layer-type vector icon, Name (double-click or context-menu `Rename` toggles inline `TextBox`), Blend Mode tag (`Multiply`, `Overlay`), vector Padlock toggle (`IsLocked`).
  - **`18px` child indentation** inside Era folders (`ItemsPresenter Margin="18,0,0,0"`).
  - Subtle `#5B9BD5` `3px` left accent bar + `#27313F` tint on the Active Era.
  - **Right-Click Context Menu** on every layer and folder: `Mode (Normal / Multiply / Overlay)`, `Opacity (25% / 50% / 75% / 100%)`, `Rename`, `Duplicate`, `Convert Role`, `Delete`.
- Bottom vector-icon bar with styled tooltips (`New Layer`, `New Era`, `Add Glow FX`, `Duplicate`, `Move Up`, `Move Down`, `Delete`).
- **`Eras` View (Timeline):**
  - Chronological Era folders (`1945`, `1939`, `1920`). Selecting an Era makes it the Active Era and solos it (hides sibling eras); supports `Clone Era` to copy borders forward and edit only changes.
  - Contains Era Political Fills & Borders, Occupation Stripes, Placed Flags, Labels, and **References (`.ref`)**.
  - **Smart `Ctrl+V` Paste:** Pastes clipboard images directly into the active Era as a `.ref` layer (default `50%` opacity, excluded from final PNG export, supports `2/3-Point Pin Georeference` alignment, and Overlay/Underlay preview toggle). Right-click menu allows instant role switching: `Reference <-> Era Map Layer <-> Promote to Global Base`.
- **`Global Stack` View (Shared Across All Eras):**
  - `Cities & GeoJSON (.geo)`
  - `Border Glow (.fx)`
  - `Topography (.topo)` *(defaults to `Multiply`)*
  - `Base Ocean / Base Land`

---

## 4. Complete Tool Parameters & Paint.NET Shortcuts

### Global Keyboard & Mouse Shortcuts
- Tool selection: `B` Brush, `E` Eraser, `F` Bucket, `W` Magic Wand, `S` Lasso, `K` Color Picker, `L` Line/Curve, `M` Move, `T` Text, `G` Flag Library *(shortcuts ignore keystrokes when a `TextBox` has focus)*.
- `[` / `]` or `Alt+Wheel` : change the active tool's main setting: Brush / Eraser / Line size, Wand / Lasso mode, Bucket tolerance (5% steps), Picker Layer/Merged. Releasing Alt after Alt+Wheel or Alt+click never opens the menu bar.
- `X` : Swap Primary and Secondary colors.
- `Right-Click Drag` (Brush): Paint using Secondary Color.
- `Ctrl + Left/Right Click` (Brush): Quick Eyedropper into Primary/Secondary color.
- `Left-Click` / `Right-Click` (Picker `K`): Pick into Primary / Secondary color.
- `Shift + Left-Click` (Bucket `F` / Wand `W`): Temporary Global flood fill / selection across the entire layer (replaces colors globally without needing a separate Swap Color button).
- `Ctrl + Z` : Undo | `Ctrl + Y` or `Ctrl + Shift + Z` : Redo | `Ctrl + D` : Deselect.
- `Ctrl + V` : Paste image as `.ref` layer in Active Era.
- `Space + LeftDrag` / `MiddleDrag` : Pan | `Wheel` : Scroll up/down | `Shift+Wheel` : Scroll left/right | `Ctrl+Wheel` : Zoom | `Ctrl+0` : Fit | `Ctrl+1` : 100%.

### Dynamic Tool-Specific Options
| Tool | Key | Options Shown in Top Bar |
| :--- | :-: | :--- |
| **Hard Brush** | `B` | `Size (1–200, stepper+wheel)`, `Shape (Circle/Square)`, `Opacity %`, `Hard Edge`, `Border-Lock`, `Pattern (Solid/Stripes)` |
| **Eraser** | `E` | `Size (1–200, stepper+wheel)`, `Shape (Circle/Square)`, `Opacity %`, `Hard Edge`, `Border-Lock` |
| **Paint Bucket** | `F` | `Opacity %`, `Tolerance % (0–100, bar+wheel)`, `Contiguous`, **`Gap Jump (0–20px, default 1px)`**, `Border-Lock`, `Fill (Solid/Stripes)` |
| **Magic Wand** | `W` | `Mode (Replace/Add/Subtract/Intersect, 4 visible buttons)`, `Tolerance %`, `Contiguous`, **`Gap Jump (0–20px, default 1px)`**, *(Phase 4: `Auto-Label HOI4`)* |
| **Lasso Select** | `S` | `Mode (Replace/Add/Subtract/Intersect)`, `Type (Freehand/Polygon)` |
| **Color Picker** | `K` | `Sample (Active Layer/Merged)`, `Switch Back After Pick` |
| **Line / Curve** | `L` | `Size (1–50)`, `Opacity %`, `Joints (0–12, default 3)`, `Bends (Curvy/Sharp)`, `Style (Solid/Multi-Color Dashed)`, `Hard Edge` |
| **Move / Transform** | `M` | `Sampling (Crisp Nearest-Neighbor / Smooth Bilinear)`, `Lock Aspect`, *(on `.ref`: `2/3-Point Pin Align`)* |
| **Text / Labels** | `T` | `Path (Box/Curved)`, `Group (States/Regions/Cities/Seas/YearStamp)`, `Font/Size/Bold/Italic/Spacing`, `Outline`, `Shadow` |
| **Flag Library** | `G` | `Scale %`, `Auto-Learn Nation Swatch`, `Library Folder`, `Search / Open Library` |

---

## 5. Exact 6-Stage Compiled Render Pipeline (Bottom -> Top)
Every viewport frame and every exported PNG MUST composite in this deterministic order:
1. **Base Map:** Global Base Ocean/Land + Active Era Political Fills, Custom Occupation Stripes & Borders.
2. **Topography:** `.topo` layer(s) in `Multiply` blend mode.
3. **Glow:** `.fx` live color-extracted `0, 0`-distance border/coastline glow layer.
4. **Cities:** `.geo` coordinate-driven city dots, battle markers, and city labels.
5. **Flags:** All placed flags and symbols from the active Era *(no automatic drop shadows on flags)*.
6. **Labels:** State names, HOI4-style curved empire names, sea/region labels, and Era Year stamp.

*(Editing note: Active `.ref` layers render at 50% opacity during editing via an Overlay/Underlay toggle and are ALWAYS excluded during PNG export.)*

---

## 6. Key Cartography Engines (Detailed Specifications)

### 6.1 Bucket & Magic Wand `Gap Jump` (Island Reach)
- **Purpose:** Solves cut-off tiny coastal islets (e.g., `1×4px` or `2px` from the mainland) and 1px pinched corners without manually zooming in to color each pixel.
- **Behavior:** Standard flood fill/selection runs across contiguous target-color pixels within `Tolerance %`. Whenever the frontier hits a non-matching barrier, it checks pixels within circular radius **`Gap Jump` (`0–20px`, default `1px`)**:
  - `0px`: Strict 4-way contiguous fill (no jumping).
  - `1px` (default): Jumps across 1px diagonal pinches and 1px hairline gaps.
  - `2–20px`: Jumps across thin barriers up to `N` pixels wide (like `2px` coastlines) to fill matching target-color islets while still blocked by thicker borders (e.g., `9px` borders).
  - **Safety:** NEVER paints or selects the barrier/ocean pixels themselves—only pixels matching the original target color within tolerance. Respects `Border-Lock` (`#000000`, `#FF0000`, etc.).

### 6.2 Live Color-Extracted Border Glow (`.fx`)
- **Purpose:** Replaces the tedious Paint.NET workflow of duplicating borders, deleting land, and running Drop Shadow `(0, 0)` manually.
- **Behavior:** Non-destructive live effect layer linked to active Map/Base layers. User selects target border/coastline colors to extract (defaults: `#000000` black borders, `#FF0000` pure red borders, plus eyedropper-picked coastline colors) with tolerance. Extracts matching pixels and casts a **`0, 0`-position shadow / faint glow** (configurable Blur Radius, Opacity, Glow Color, and Land-Only vs Both toggle), updating live as borders change.

### 6.3 Custom Selectable Occupation Stripes & Multi-Color Dashed Lines
- **Occupation Stripes (Bucket & Brush Pattern Mode):** User controls **Stripe Width (px)**, **Gap Distance (px)**, **Angle (°)**, and **1–3 Colors** (supporting transparent gaps so underlying base land/country colors show through).
  - Stored as a flat internal Region Mask + Pattern Shader so Magic Wand selects an entire striped zone in **1 single click** and stripe thickness/gap/angle remain live-editable.
- **Multi-Color Dashed Lines (Line/Curve `L`):** Supports 1–3 repeating colors (e.g., Red/Green/Black disputed borders) with customizable dash length, gap length, and easy selection.

### 6.4 Personal Flag & Symbol Library (`G`)
- Lives in the Left Toolkit (`G`). Connects to a user-maintained local directory on disk (auto-reloaded when new PNGs/SVGs are added).
- Instant filename search -> click/drag onto canvas -> automatically inserts a new Flag/Symbol layer inside the active Era folder (movable/scalable/toggleable) and optionally registers an Auto-Learned Nation Swatch (`[Color + Flag + Name]`).

### 6.5 Bilingual `_ENG` / `_AR` Twin Engine & Curved Cursive Arabic (`HarfBuzzSharp` + `SkiaSharp`)
- Labels share layout geometry (`x, y, rotation, curvePoints, styleGroupId`) across `text_en` and `text_ar` (edits to position/curve in one language sync to the other, while supporting RTL alignment and Arabic font overrides).
- **Text Groups:** Grouping labels (`States`, `Regions`, `Cities`, `Seas`, `YearStamp`) applies font, size, letter spacing, outline stroke, and drop shadow changes across the entire group at once.
- **Mandatory Arabic Curve Rule:** NEVER position Arabic characters independently by string index (this breaks cursive ligatures). Shape the full Arabic string first using `HarfBuzzSharp` (`Direction.RightToLeft`, `Script.Arabic`, inverting HarfBuzz `+Y` up to Skia `+Y` down) to obtain connected glyph IDs and advances, then place shaped glyphs along `SKPathMeasure` tangents via `SKTextBlobBuilder` / `SKRSXform`.

### 6.6 HOI4-Style Semi-Automatic Curved State Labels
Triggered after Magic Wand selecting a territory and entering a state name:
1. Split selection mask into connected components; ignore small exclaves (`< 15%` of main landmass area).
2. Find interior visual center via Distance Transform (Polylabel).
3. Run PCA on mainland pixels to detect primary orientation angle; sample 5–7 perpendicular cross-sections to find widest midpoints and fit a cubic Bezier curve.
4. Auto-calculate font size & letter spacing to fill ~70% of curve length without hitting borders.
5. Leave **3 draggable Bezier handles** on the generated label for instant manual adjustment.

### 6.7 Projection Calibration, Point-JSON Importer (`.geo`), & Batch Export
- **Geo-Calibration:** User clicks 3–4 known landmarks on the canvas and enters `(lat, lon)` to compute and save the map's projection transform (`Proj4Net` / Affine / Homography) inside `.midad`.
- **Point-JSON Importer (Points & Labels ONLY — NO Raw Border Polygons):** Imports AI-generated or curated JSON arrays of `{ type: "capital" | "city" | "battle" | "sea" | "region", en, ar, lat, lon, year?, tier? }`, projecting each `(lat, lon)` directly onto exact canvas `(X, Y)` coordinates with bilingual labels and battle/capital icons.
- **Batch Exporter:** Export current view PNG or Batch Export any checked combination of `Eras × [ENG, AR]` (e.g., `1939_ENG.png`, `1939_AR.png`, `1945_ENG.png`, `1945_AR.png`) via 512px strip streaming.

---

## 7. Current Repository State & Phased Roadmap

### Existing Files in `Midad.App/` (Steps 1.1 to 1.6 built 2026-12-16)
- `Midad.App.csproj` (`.NET 11.0`, `Avalonia 12.2.0`, `Avalonia.Themes.Fluent2 12.2.0`, `CommunityToolkit.Mvvm 8.4.2`)
- `App.axaml` / `App.axaml.cs` (Dark mode + `<Fluent2Theme />` + explicit `DataContext`)
- `Controls/NumericStepper.cs`, `Controls/PercentBar.cs`, `Controls/ChannelSlider.cs`, `Controls/MapCanvasControl.cs`, `Controls/ToolCursors.cs` (Paint.NET-style crosshair + tool icon cursors), `Controls/SelectionTint.cs`, `Controls/IndexConverter.cs`
- `Engine/TileBuffer.cs`, `Engine/CanvasDocument.cs`, `Engine/UndoHistory.cs`, `Engine/PaintEngine.cs` (Stroke, FillMask, CurvePoints, Sample), `Engine/ICanvasToolHost.cs` (tool host + ToolOverlay), `Engine/SelectionMask.cs` (bit-packed sparse selection + marching-ants outline), `Engine/FloodFill.cs` (Tolerance / Contiguous / Gap Jump / Border-Lock region finder), `Engine/DocumentIO.cs` (streamed image import (PNG/JPG/WebP/BMP) / PNG export, `.midad` save / load), `Engine/PdnImport.cs` (Paint.NET .pdn reader, flattens visible layers), `Engine/SelectionOutlines.cs` (per-tile, multi-level marching ants), `Engine/LayerBlend.cs` (blend mode names / Skia mapping, `RenderLayer`), `Engine/LayerCommand.cs` (undoable layer-tree edits)
- `Models/Icons.cs`, `Models/ToolItem.cs`, `Models/SwatchItem.cs`, `Models/LayerNode.cs`
- `ViewModels/MainWindowViewModel.cs`, `ViewModels/MainWindowViewModel.Painting.cs` (brush / eraser / picker / undo), `ViewModels/MainWindowViewModel.Selection.cs` (wand, lasso, bucket, line/curve, select all / deselect / erase selection), `ViewModels/MainWindowViewModel.Files.cs` (open / save / export, runs off the UI thread), `ViewModels/MainWindowViewModel.Quick.cs` (quick settings, shape toggle, Enter leaves lasso), `ViewModels/MainWindowViewModel.LiveFill.cs` (live wand / bucket), `ViewModels/MainWindowViewModel.Layers.cs` (layer panel, undoable layer commands, drag and drop, thumbnails), `ViewModels/MainWindowViewModel.History.cs` (History panel, collapsible docks), `Controls/BoolToItalic.cs`, `Controls/NavigatorControl.cs`, `ViewModels/MainWindowViewModel.LayerUndo.cs`, `ViewModels/MainWindowViewModel.MapSettings.cs`, `Engine/BorderLock.cs`, `Engine/FlagObjects.cs` (placed flags: picture, box, tile render, undo step), `ViewModels/MainWindowViewModel.FlagPlace.cs` (Flag tool on the map), `ViewModels/MainWindowViewModel.FlagLook.cs` (flag frame / names, library drag), `Engine/TextShaper.cs` (HarfBuzz shaping, joined Arabic), `Engine/MapLabels.cs` (labels, group styles, straight / curved drawing), `ViewModels/MainWindowViewModel.Labels.cs` (Text tool), `Engine/NationColor.cs` (territory colour under a flag), `ViewModels/MainWindowViewModel.Nations.cs` (Nations list, flag menu, country / official names), `ViewModels/MainWindowViewModel.FlagUpdate.cs` (update a Flags layer to its era's year), `Engine/BatchExport.cs` (eras x ENG / AR PNGs), `ViewModels/BatchExportViewModel.cs`, `ViewModels/MainWindowViewModel.BatchExport.cs`, `Views/BatchExportWindow.cs` (dialog built in code), `Assets/midad.ico` (app icon), `ViewModels/ViewModelBase.cs`
- `Views/MainWindow.axaml`, `Views/MainWindow.axaml.cs`

### Development Roadmap (Build Strictly One Milestone at a Time)
- **Phase 1 — Core 24K Tiled Engine & Paint.NET Shell:**
  - [x] **Step 1.1:** Avalonia 12.2 Dark UI (`Tools` above `Colors`, Dynamic Tool Options, GIMP Layer Dock, `Fluent2Theme`, zero emojis, zero `--` in XML comments).
  - [x] **Step 1.2:** Sparse `512×512` `TileBuffer`, `MapCanvasControl` viewport zoom/pan, pixel grid (`>=400%`), Paint.NET shortcuts (`W`=Magic Wand, `S`=Lasso).
  - [x] **Step 1.3–1.4:** `UndoHistory` (`512×512` tile-diff Undo/Redo), Hard Brush (`B`), Eraser (`E`), Color Picker (`K` + `Ctrl+Click`), Border-Lock, brush cursor outline.
  - [x] **Step 1.5:** 4-Point Line/Bezier Curve (`L`), Magic Wand (`W`) & Lasso (`S`) with animated marching-ants Selection Mask, Border-Locked Bucket (`F`) with **`Gap Jump`** (`0–20px`, default `1px`) & `Shift+Click` Global replacement.
  - [x] **Step 1.6:** Open large 12K–24K PNGs into sparse `512×512` tiles, `.midad` ZIP save/load, 512px strip PNG export.
- **Phase 2 — Dual Right Dock, 6-Stage Render Pipeline & Smart References:**
  - [x] **Step 2.1:** Real per-layer `TileBuffer` backing, compositor (opacity + blend modes), working layer panel (add / delete / duplicate / move / Merge Down, all undoable; thumbnails), PDN layers kept, `.midad` v2 with the layer tree.
  - [x] **Step 2.2:** Eras: year layers in a PDN become eras automatically, Era Soloing, Clone Era (full copy, next year name, rename started).
  - [x] Unsaved-changes warning and autosave.
  Done: Move tool, Copy / Cut / Paste, Clone Era, Pin Alignment, Border Glow, Stripes, Dashed lines (round 11). Previously remaining: `Ctrl+V` `.ref` paste + 2/3-pt Pin Align + role conversion, `.topo` Multiply, Live `.fx` Color-Extracted Border Glow (`0,0`), Custom Selectable Stripes & Multi-Color Dashed Borders.
- **Phase 3 — Flag Library, Bilingual Text Groups & Curved Cursive Arabic:**
  `G` Personal Flag Browser pointing to local disk folder, Auto-Learned Nation Swatches, `[ENG | AR]` live object layer, Text Groups with Stroke/Shadow, `HarfBuzzSharp` + `SkiaSharp` curved Arabic.
- **Phase 4 — HOI4 Auto-Labeling, Point-JSON & Batch Export:**
  Magic-Wand-to-Curved-Label pipeline, 3/4-pt Geo-Calibration + `.geo` Point-JSON importer (`cities`, `capitals`, `battles`, `seas`, `regions`), Batch Era×Language PNG Exporter.

---

## 8. Working Protocol for Claude Code (Pro Session Rules)
1. Inspect existing files in `Midad.App/` before modifying them; preserve `Avalonia 12.2.0`, `<Fluent2Theme />`, `MinWidth="0"` compact styles, and existing shortcuts (`W`=Wand, `S`=Lasso).
2. Implement one small step at a time, run `dotnet build` / `dotnet run` to verify zero errors/warnings, and let the user test visually before moving to the next step.
3. Keep `git status` clean (`.gitignore` excludes `bin/` and `obj/`) and commit after every verified milestone.
## 9. Engine Notes (learned while building)
- Strokes compute each pixel from its ORIGINAL value (the undo snapshot) plus the highest coverage seen this stroke, so overlapping stamps never build up opacity.
- Border-Lock protects opaque `#000000` and `#FF0000` pixels, except when the brush colour itself is a locked colour (then you are drawing borders).
- `TileBuffer.GetImage` caches at most 256 tile snapshots; the far-zoom overview is updated per changed tile, never rebuilt whole while painting.
- Engine logic is tested headlessly (a scratch console project referencing `Midad.App.csproj`), so tests never need to drive the user's mouse.
- Tool cursors (per the user, like Paint.NET): every tool shows a crosshair with its own icon; Brush and Eraser show the size outline instead. `Switch Back After Pick` is ON by default.
- Selection: Wand / Lasso use the Mode box, or `Ctrl+click` = Add, `Alt+click` = Subtract. Lasso Polygon: click to add points, right-click or click the first point to close, `Enter` closes, `Esc` cancels. `Ctrl+A` select all, `Ctrl+D` deselect, `Delete` erases inside the selection. Brush, eraser, line and bucket are clipped to the selection.
- Line / Curve (per the user): 2 ends + `Joints` handles (default 3). Curvy = Catmull-Rom through every handle, Sharp = straight segments. The line is written to the layer on mouse-up as one undo step, so `Ctrl+Z` removes it at once; its handles stay: dragging one takes the line off, previews, and writes it again. No `Enter` needed (Enter just drops the handles, `Esc` removes the line).
- Selection changes are undo steps (`SelectionCommand` in `UndoHistory`), so `Ctrl+Z` undoes a lasso / wand selection. `Ctrl+Z` during a polygon lasso drops only that lasso.
- Selections get a light blue tint (`Controls/SelectionTint.cs`: alpha image per selected tile, 1/4 or 1/16 size when zoomed out) under the marching ants. Mode / Type options are segmented buttons (`Controls/IndexConverter.cs`), not dropdowns.
- Brush / eraser outline follows the mouse smoothly (not snapped to pixels); Brush and Eraser cursors also show their icon.
- Mouse Back button = Undo, Forward button = Redo (anywhere in the window).
- `Run Midad.cmd` runs the Release build: fills are about 4x faster than Debug (a 16-million-pixel continent selects in about 0.5 s).
- Files (Step 1.6): `Ctrl+O` opens `.midad` or `.png`, `Ctrl+S` saves `.midad` (asks for a name the first time), `Ctrl+Shift+S` Save As, `Ctrl+Shift+E` Export PNG. PNG import decodes 512 rows at a time (SKCodec scanline; interlaced PNGs fall back to a whole decode) and drops empty tiles. PNG export writes its own PNG stream (Sub filter, zlib Fastest, 1 MB IDAT chunks) from 512-row composited strips; RGB when the background is opaque, RGBA otherwise. `.midad` v1 = `manifest.json` (`format`, `version`, `width`, `height`, `background` #AARRGGBB, `layers[{name, folder}]`) + `layers/0/{tx}_{ty}.png`; it round-trips byte-exact. Saves and exports write `<file>.part` first, then replace. Only the raster layer is saved until Phase 2 gives every layer its own tiles. An opened PNG gets a transparent background and stays "Untitled" until saved.
- 16000 x 8000 demo: save 0.6 s (0.4 MB), load 0.1 s, PNG export 0.7 s (3.8 MB), PNG import 1 s.
- Tolerance uses Paint.NET's formula (`FloodFill.Limit` / `Near`): straight RGBA, colour channels weighted by the seed alpha, limit = (t*t*256)^2*4. 50% is much stricter than "half of every channel". On textured maps (hillshade baked in), 50% still spreads widely: that is the colour math, as in Paint.NET.
- Flood fill works on 64-pixel words: a lazily built per-tile "matches" bit plane, runs found with bit scans (16M-pixel continent: ~80 ms). Wand and bucket run in `Task.Run` with `IsBusy` set (painting and undo wait).
- Marching ants: `SelectionOutlines` keeps per-tile paths at full, 1/4 and 1/16 detail; only tiles on screen are drawn, coarser levels below 50% / 25% zoom. If a frame draws over 250k outline points, the ants stop animating until the view changes. Outlines are cached per mask (`ConditionalWeakTable`) so undo / redo of a big selection is instant.
- Shape is one toggle button (round / square icon). Mode, Lasso Type, Bends, Fill, Line Style and Sample are segmented buttons with Paint.NET-style icons (`Icons.Sel*`, `Path.iconfill` style for filled icon parts). Every option has a short hover description.
- Lasso: Enter closes a polygon; Enter again (nothing pending) returns to the tool used before the lasso.
- PDN import: header `PDN3` + 24-bit XML length + XML + `00 01` + NRBF graph (decoded as data with `System.Formats.Nrbf` 11.0.1, nothing executes) + one pixel block per layer in list order (byte 0 = gzip chunks: BE chunk size, then BE chunk number + BE size + gzip; 1 = raw). Pixels BGRA straight. Every PDN layer becomes a Midad layer (name, visibility, opacity, blend mode) in one era named after the file. Tested on the user's `Europa.pdn` (11239 x 6043, 17 layers, 2984 tiles): 6.4 s, about 3 GB (the same pixels Paint.NET holds). Note: the user keeps each year as a full-map layer in that file (1900, 1914, 1930, ...).
- Live wand / bucket (per the user, like Paint.NET 5): after a click the result stays live. Changing Tolerance, Contiguous, Gap Jump, Mode, Border-Lock, Opacity or the colour redoes it from the same spot; the handle at the clicked spot can be dragged. Enter, a click elsewhere, switching tools or another edit finishes it; Esc removes it. Each redo replaces the previous result in the history, so one Ctrl+Z removes it. Tolerance defaults to 0% (exact colour; the user's maps use flat colours).
- App icon (per the user: Arab identity + mapping, simple and flat like Spotify / OBS / Claude): `Assets/midad.ico`, one cream mark on a deep blue rounded square: the Arabic letter mim drawn as a map pin (round head with a hole, mim's slanted tail as the point); drawn with SkiaSharp at 16 to 256 px; set as `ApplicationIcon` and the window `Icon`.

## 10. Decisions from the user (before Phase 2, 2026-12-17)
- Hill shading lives on its own topography layer in Multiply mode over flat-colour country fills. Wand and bucket work on the flat layer.
- A new era copies the whole map, then borders are edited (Clone Era = full copy).
- Opening a .pdn keeps its layers as real Midad layers (names, visibility, opacity, blend mode).
- Occupation stripes: start with sensible defaults (8 px stripe, 8 px gap, 45 degrees, one colour over transparent gaps); the user will tune them later.
- Phase 2 order: real layers + layer panel + PDN layers + .midad v2 with layers; then eras / Clone Era, Move tool, Copy / Paste, unsaved-changes warning, autosave; then glow, stripes, dashes.
- Layers (Step 2.1): the tree lives in `CanvasDocument` (`Eras`, `Globals`); every non-folder `LayerNode` owns `Pixels` (a `TileBuffer`). `Document.Layer` = the selected layer's pixels (all tools use it); an era folder selected = painting refused with a hint. Draw order: background colour, Global layers with role Base, visible eras (bottom-up, era opacity multiplied in), other Global layers (topography, glow, ...). `Stack` (`RenderLayer[]`) is rebuilt on the UI thread when the tree or a layer's visibility / opacity / mode changes.
- Compositing: the canvas draws cached composite tiles (`GetComposite`, full size or half size below 50% zoom, 320 MB cap, invalidated per tile via `TileChanged`); hold `CompositeLock` while drawing them. The far-zoom overview and PNG export use the same `CompositeTile`. Shrinking uses mipmaps so 1px borders stay visible. Reflect / Glow / Negation / Xor draw as Normal for now.
- Layer commands (Paint.NET keys): Ctrl+Shift+N add, Ctrl+Shift+D duplicate, Ctrl+E merge down (Ctrl+M is the Move tool's outline mode, per the user), Ctrl+Shift+Delete delete; move up / down in the panel. Each is one undo step (`LayerCommand`, `CompositeCommand` for merge). Visibility / opacity / mode / rename / lock / group / active era are undo steps too (`MainWindowViewModel.LayerUndo.cs`, see below).
- `.midad` v2: `manifest.json` has `eras` and `globals` trees (name, role, visible, locked, opacity, blend, expanded, activeEra, folder); tiles in `layers/<id>/<tx>_<ty>.png`. v1 files open as one era with one layer.
- Thumbnails: 240 x 160 per layer (row shows 44 x 28, hover shows it big; an era shows its bottom layer's), redrawn by a 400 ms timer when `TileBuffer.Version` changed (max 3 per tick, skipped while painting).
- Layer panel feedback (per the user): double-click a layer's mode tag swaps Normal / Multiply (the "Normal" tag shows only on hover, to leave room for names); drag a row to move it (line = before / after, box = into an era; layers can go into another era or the Global Stack; eras move among eras), one undo step. Click the "Opacity" label or double-click any percent bar to type a number. Layer dock is 300 px; names have a tooltip.
- History (F6, button at the top right): Paint.NET-style list from "Open Map" / "New Map" to now, undone steps greyed and italic; clicking a step undoes / redoes to it. `UndoHistory.Changed`, `Done`, `Undone`.
- F5 hides / shows Tools and Colors, F7 the Layers dock (also the arrow buttons in the dock headers); F11 full screen. Tool icons are 26 px (Viewbox) in 38 px buttons; collapsed docks leave a full-height strip that restores them.
- Tooltips on flat buttons and segmented options open above the control (`ToolTip.Placement=Top`), never over neighbouring icons. Eye / lock tooltips follow their state; buttons for features not built yet say so.
- Eras (Step 2.2, per the user): opening a .pdn whose layers are named by year (`PdnImport.IsYear`: starts with 3-4 digits, e.g. "1914", "1938-sudetenland") makes each year layer its own era (its layer is renamed "Political Fills & Borders"); layers above the top year go to the Global Stack (Multiply = Topography role), layers below the bottom year become Global Base layers, other layers between years join the era of the year under them. The top year that was visible in Paint.NET becomes the active era (soloed). Europa.pdn: 9 eras + 7 global layers, looks identical; `.midad` save 12 s (89 MB), load 2.7 s.
- Clone Era (Ctrl+Shift+Y, panel button, right-click menu): deep copy of the era with all pixels, named the next unused year ("1945" gives "1946"), placed above, made active, and the name box opens for typing. One undo step. (Ctrl+Shift+C is left free for Paint.NET's Copy Merged.)
- Round 6 (per the user): History rows have an icon per step type. Colors has H / S / V bars under R G B A (`ChannelSlider` Maximum / Rainbow): V = darker / lighter shade, S = 0 = grey; greys keep the last hue. Swatches 24 px, primary / secondary 40 px.
- Layers: Shift+click an eye = show only that layer (its era becomes active); Shift+click it again restores the earlier visibility. The tree allows Ctrl+click multi-select; right-click "Show One at a Time" puts the selected layers in a group (`LayerNode.Group`, saved in `.midad`): showing one hides the others; a coloured dot by the eye and a coloured thumbnail frame mark each group. One undo step; "Leave Group" undoes it. Clicking an era's folder icon opens / folds it, and the expand arrow is a 26 x 34 target.
- Line tool style "Pin": a filled dot, diameter 25/9 x line width (`PinRatio`, the user's 9 px line / 25 px dot), at the START point, drawn in the same undo step ("Pin Line").
- Everything undoable (per the user: any change to the map or how it is shown goes in History): `LayerUndo.cs` records layer property changes (IsVisible, Opacity, BlendMode, Name, IsLocked, Group, IsActiveEra, Role) via `CanvasDocument.NodeChanging` / `NodeChanged`; changes made in one UI tick become one step ("Hide X", "Show Era 1936", "Show Only X", "Opacity X", ...), repeated opacity / name changes within 1.5 s merge into one step, changes made in the same tick as an explicit command (`UndoHistory.Pushing`) belong to that command, and undo / redo (`UndoHistory.IsApplying`) records nothing. Zoom and scrolling are not steps.
- "Show One at a Time" groups work for era folders too. Eras start folded when a map opens.
- Palette keys (per the user): 1 to 9 swap the primary colour with that swatch (the swatch takes the old primary); the same key again swaps back. Swatches show their key number; "Reset palette" restores the defaults. (Ctrl+0 / Ctrl+1 still fit / 100%.)
- Navigator (`Controls/NavigatorControl.cs`) at the bottom of the left dock: the overview image with a blue box for the visible area (`MapCanvasControl.VisibleDocRect`, `ViewChanged`, `CenterOn`); click / drag moves the view, wheel zooms.
- Border-Lock (`Engine/BorderLock.cs`, shared by brush, eraser, line, bucket and wand): opaque-ish pixels (alpha >= 200) within 24 per channel of black or red, or within 6 of a colour the user added, are locked. Even at 100% tolerance a fill stops at them; only Gap Jump crosses them (it never paints them). Gap Jump now defaults to 0 (per the user: borders hold unless Gap Jump is raised). The "+" next to Border-Lock adds the primary colour (e.g. the sea, picked with K); right-click a chip removes it.
- Per-map settings (`MapSettings` in `CanvasDocument.Settings`, `settings` in manifest.json): brush / eraser / line sizes and extra lock colours are saved in the .midad and restored on open. Brush and line default to 9 px.
- Ctrl+Alt+Wheel = second quick setting: Wand tolerance, Bucket Gap Jump, Brush / Eraser opacity, Line joints, Lasso type, Picker switch-back.
- Long jobs (open / save / export) show "Estimated time: N s left".
- Layers: Shift+click eye solos only within its own stack (the Global Stack, e.g. topography, stays). A layer that is on but inside a hidden folder gets a faded eye (GIMP). Group colour is drawn on the eye itself (thicker) and on the active-era bar; no extra dot. Thumbnail preview shows the name above the picture and opens 110 px further left so it never covers the eye / arrow. The fold arrow is 36 px wide with a 14 px chevron; right-click on it opens the row's menu.
- Launch: `Run Midad.cmd` builds quietly, starts `bin/Release/net11.0/Midad.exe` on its own and closes (no console left on the taskbar); `Midad.lnk` (not in git) starts the exe directly.
- Unsaved changes (`MainWindowViewModel.Unsaved.cs`): dirty = the history's last step / depth differ from the saved point (undoing back to it is clean). The window title and tab show "*". Closing Midad or opening another map asks Save / Don't Save / Cancel (a small dark dialog built in code, `Ask`).
- Autosave: every 30 s a timer checks; when unsaved, idle for 20 s and 5 min since the last autosave, the map is written to `%LOCALAPPDATA%\Midad\Autosave\recovery.midad` (+ `recovery.json` with the original path, title, time). A normal close deletes it; at start, a leftover copy is offered ("Recover" opens it as unsaved under its original name, "Discard" deletes it). `AutosaveDir` is settable so tests use a scratch folder.

- Round 9 (user feedback): Gap Jump up to 35 (disc scanned row by row); Border-Lock "+" opens the Color Picker, the clicked colour is locked, then the previous tool returns (Esc cancels); clicking anywhere in an era's fold area opens/closes it, right-click there gives the row menu; double-click on an eye no longer folds; a hidden eye is greyed (0.4); right-click "Layer Type" sets the role (Topography also sets Multiply, Reference 50%), one undo step; header eye toggle / View menu "List Only Shown Layers" (`LayerNode.OnlyShown`, `ListedInPanel`).
- App icon: the word Midad (مداد) in Aldhabi calligraphy, white on deep blue #1D4F7C rounded square; 16-24 px sizes show the mim only. Generator shapes Arabic with HarfBuzzSharp (icongen in the scratchpad).
- Move tool (`MainWindowViewModel.Move.cs`, `Engine/MoveOps.cs`): M = Move Selected Pixels (whole layer with no selection), M again or Ctrl+M = Move Selection (outline only). The lifted pixels float until Enter, another tool or another layer; dragging again updates the same undo step (`UndoHistory.ReplaceLast`). Copy Ctrl+C, Cut Ctrl+X (PNG on the Windows clipboard too), Paste Ctrl+V into the current layer at the same place and floating, Ctrl+Shift+V into a new layer; an image from another program becomes a 50% Reference layer in the active era, centred on the view.

- Round 10 (user feedback):
  - App icon: the word مداد as a compact calligraphic logo (thuluth-like), drawn by a broad-nib pen simulation in the scratch icongen (spec file logo.txt), white on #1D4F7C. Midad.lnk points its icon at Assets\midad.ico (a new path, so Windows' icon cache shows the new one).
  - Layer types: double-click the type icon left of a layer's name for the type list; Topography, Base and Glow move to the Global Stack automatically (one undo step). `LayerRole.Folder`: right-click "Group into Folder" puts the Ctrl+clicked layers in a folder (inside an era or the Global Stack), "Remove Folder" keeps the layers. Right-click anywhere left of a row (indent) opens the row menu for every node.
  - Paste from outside Midad (`Platform/WinClipboard.cs`, Win32): image files copied in Explorer (CF_HDROP), screenshots and browser images (PNG, DIB). Midad's own copy is recognised by the clipboard sequence number.
  - Move tool handles (Paint.NET style): a click shows the box with 8 square handles; drag inside moves, a handle resizes (Shift keeps the shape), outside the box rotates (Shift snaps to 15 degrees). Live preview while scaling / rotating, real pixels drawn on release (`MoveOps.Transform`, 2 px apron per tile so no seams). Sampling option: Nearest or Bilinear. Each drag updates the same undo step.
  - Pin Alignment (`MainWindowViewModel.PinAlign.cs`, `Engine/PinWarp.cs`; pin button in the layer panel, right-click, Layers menu, Ctrl+Shift+A): click a place on the reference, then where it belongs on the map. 1 pin moves, 2 also turn and resize (similarity), 3 also stretch (affine), 4+ bend with a thin-plate spline so every pin lands exactly (another projection). Live preview after each pin, right-click removes the last pin, drag a green pin to adjust, Enter applies (one undo step), Esc cancels.
  - Explorer thumbnails: every save writes thumbnail.png (512 px) into the .midad zip. `Midad.Thumbs` (COM IThumbnailProvider, .NET comhost) is built into `bin\...\thumbs\` by the app build; at start-up Midad copies it to %LOCALAPPDATA%\Midad\Thumbs\<stamp> and registers it for this Windows user (HKCU), plus the .midad icon and "open with Midad" (Midad opens a file given on the command line).

- Round 11 (user feedback + end of Phase 2):
  - Eye right-click: "Add to group N" for existing one-at-a-time groups, new group, leave, show only this. Flags, Labels and Cities layers always draw above the Global Stack (topography included): `CanvasDocument.IsOnTopRole`.
  - Move tool: every drag / resize / turn is its own undo step (`MoveStepCommand`); Ctrl+Z keeps the image picked up with its handles. Bar buttons: From Centre (Ctrl+Alt+C or hold Alt), Fit to Map (Ctrl+Alt+F), Stretch to Map (Ctrl+Alt+S). No blue tint over a floating image. Pin Alignment: Ctrl+Z takes back one pin, P starts it. Folder thumbnails = all their shown layers.
  - Border Glow (`Engine/GlowFx.cs`, `MainWindowViewModel.Glow.cs`): a Glow layer's pixels are made from the Base / Map / Occupation layers that are shown: pixels of its colours (default black, red; tolerance) blurred (Radius, Strength %, glow colour, Land Only = not over #34587C), the lines themselves left clear. Redrawn 250 ms after a change, only the tiles near it, in the background; whole map when the shown layers / era change. Settings under the layer list when a Glow layer is selected (undoable, saved as `Glow` in manifest.json). Defaults: radius 5, strength 100, black.
  - Occupation stripes (`Engine/Stripes.cs`, `MainWindowViewModel.Stripes.cs`): `LayerNode.Stripes` (`StripeStyle` width, gap, angle, colour 2 / 3). The layer keeps flat colours (wand = one click); `CanvasDocument.CompositeTile` draws stripes over them with repeat shaders in map space (gap = DstOut, colours 2/3 = SrcATop). Bucket / Brush with Fill: Stripes paint the paint colour into the striped layer right above the selected layer (made on first use, same undo step); the bucket finds the region on the selected (map) layer. Selecting a striped layer loads its settings into the bar; changing them restyles the layer (undoable). Defaults 8 px, 8 px gap, 45 degrees.
  - Multi-colour dashed lines (Line tool, Style: dashed): Dash length (18), Gap (0 = colours touch), 1-3 colours (line colour, colour 2 green #00A651, colour 3 black). Round brush ends are trimmed by half the width when there is a gap.

- Round 12 (user feedback):
  - Draw order by layer type, bottom to top (`CanvasDocument.RoleRank`): Base, Map (and folders), Occupation, Topography, Glow, Reference, Labels, Cities, Flags; panel order counts within a type. The user wrote "map < occupation < base < ..."; Base was kept at the bottom (an opaque sea / land base above the map would hide it) and they were told so.
  - `LayerNode.Id` (saved) and `LinkId`: occupation layers live in the Global Stack, each linked to one map layer and drawn only while that layer is shown. Bucket Fill: Stripes on a map layer edits its occupation layer ("1945 occupation", made on first use). Selecting either marks the other with an amber bar; right-click "Go to Linked Layer". Clone Era copies the era's occupation layers, linked to the new layers. Occupation type moves a layer to the Global Stack (linked to the map layer under it). New `.occ` icon.
  - Stripes: widths are counted along a row / column (pattern scaled by |cos|+|sin|), so 1 px stripes are connected staircases. Stripe colour 2 / 3 take the secondary colour.
  - Brush Fill: Occupation = dashed brush (`DashBrush`): Dash px of paint, then Gap px see-through or in the other colour, repeating; real pixels.
  - Glow: comes from map layers only: each era's main (bottom) map layer, or the map layers with a chosen name ("Layer" box); each border colour glows in its own colour (no separate glow colour).
  - Ctrl+click an eye in a one-at-a-time group: show only it; again: the next member that can be seen (hidden folders skipped), looping. Eras / Global Stack tabs remember their last selected layer. Tool options wrap onto a second row when the window is narrow. "From Centre" and the pin button light up when on. Pasting an outside image (new reference layer + picture) is one undo step.
- Round 12b fixes: the Border-Lock / Glow "+" pick reads the merged map (it read the empty selected layer, giving white). Glow default source is every shown map layer (Base + Map types, as drawn), not "each era's bottom map layer" (in Brittania that was a plain Background, so no glow). Tool options back to one line: a ScrollViewer the wheel scrolls sideways (the user did not want wrapping).

- Phase 3, step 1 (flag library + Flags workspace):
  - `Engine/FlagFinder.cs`: web lookup. Wikidata full-text search (`<name> haswbstatement:P41 haswbstatement:P571`) + wbsearchentities give seed states; one SPARQL query gets the seeds, their predecessors / successors (P1365 / P1366, two steps for the top 3) and every flag (P41) with its year qualifiers, filtered by the year; scored by name match, years, file-name years ("(1922-1958)"), minus sports teams / provinces. Names (labels, aliases, P1448, P1813, EN + AR) only for the best 8 (Wikidata rate-limits: 429 retried once). Name options: country name (the seed called exactly what was typed), official state names (the historical state with the same flag, e.g. Kingdom of Egypt, then official-sounding aliases), acronym only when it is the initials of a name (USSR). Pictures: Commons `Special:FilePath/<file>?width=1200` (SVG comes back as PNG).
  - `Engine/FlagLibrary.cs`: folder of `Name_Year.png` + `midad-flags.json` (FlagEntry: names EN/AR short / official / acronym, Preferred, Qid, Source); PNGs added by hand appear (name / year from the file name). Filter: words = names (EN or AR), numbers = years. TrimMargins (alpha > 15, + 2 px).
  - `Engine/AppSettings.cs`: %LOCALAPPDATA%\Midad\settings.json (FlagLibrary folder, PreferOfficialNames); default folder = `000_atlas\flags` (the parent of the `midad` folder). Tests set `AppSettings.Dir` to a scratch folder.
  - Flag tool (G): the library replaces the colour sliders in the left dock (search box, flag cards, "New flag", folder button); options bar shows the folder + Change... / New flag....
  - `Views/FlagWorkspaceWindow` + `FlagWorkspaceViewModel`: Country, Enter, Year, Enter; result cards with previews; name choices (EN + AR, editable); "Use official state names by default"; Save (Ctrl+S) downloads, trims, saves to the library.
  - Next: placing flags on the map as objects (size follows the previous flag), names above them, ENG / AR switch.
- Round 13 (user feedback on Phase 3.1):
  - Flag source (per the user, how they pick flags by hand): Wikipedia's "Flag of <country>" page (`Engine/WikiFlags.cs`): the page HTML (action=parse) read as headings + file links; each flag's caption gives its years ("1922–1958", file-name years, "Adopted ..." in the top box; today's flag = the first "Adopted" year after the previous flag ended: Germany 1949, Russia 1993). Kinds: National, Subdivision (governorates, provinces, oblasts, eyalets ... hidden by default), Other (ensigns, standards, president, photos; hidden by default). Same picture shown twice = one flag. Newest first. Arabic / acronyms from Wikidata (`NamesAsync`; acronym only when it is a name's initials, not a country code). `FlagFinder` (Wikidata SPARQL) is no longer used by the workspace.
  - Flags workspace: 1180 x 860; Enter in Country lists every flag; Year narrows to flags used that year; progress bar (page, names, pictures n of N); boxes: hide flags already in the library (`FlagLibrary.FromSource`), hide province / city flags, show other flags. Names: country name, the state that used the flag (from the page section, e.g. Kingdom of Egypt), acronym.
  - Library: default folder `midad\flags` (inside Midad's folder, so it ships with Midad; `flags/` is not in git). Files `Country_StartYear.png`; `FlagEntry.To` / `Current`; a flag's period ends at its own end year, else the year before the country's next flag, else now. Search: a country lists its flags newest first showing only the period; a year lists the flags in use that year showing only the country names. No placeholder text.
  - Colors folds away (header button); the library list grows when it is folded. Bucket has no Opacity option (fills at 100%; the layer opacity is there for that).
  - Bulk fill: a scratch tool downloaded every "Flag of ..." page for today's countries (Wikidata Q3624078) and historical states (Q3024240, ended 1815 or later) plus a hand list (USSR, Ottoman Empire, Austria-Hungary, ...): national flags with known years used after 1800, 960 px wide. Wikimedia allows 10 requests a minute to programs without contact details in the User-Agent, 200 with them (`WikiFlags.Contact`, from the optional "email or website" box in the Flags workspace, `AppSettings.WebContact`); requests are paced (`WikiFlags.MinInterval`) and 429 Retry-After is honoured. Pictures come straight from upload.wikimedia.org (md5 path) to save a request. Every request must carry an Accept header: without one, Wikimedia answers 429 to everything.
- Round 13b (user feedback):
  - Missing flags had two causes: flags shown only in a page's design / colour table (that part was skipped; Syria 1963-1972, 1972-1980) and flags not on the page at all (Iraq 1991-2004, 2004-2008). Now every section is read (design tables count less than history sections; a flag found only there gets the history section its years fall in, e.g. "Ba'athist Syria (1963–2024)"), and `WikiFlags.WikidataFlagsAsync` adds Wikidata's flags of the country and the states before / after it (P1365 / P1366, two steps, with P580 / P582 years; `VALUES ?s` for the country itself, never a BIND on an unbound variable). A picture shared by countries takes the years next to this country's name ("..., Flag of Syria (1980–2024)"). Another country's flag shown for comparison (no years in its file name or caption) is Other.
  - Library search: `FlagEntry.Tags` (state + page section) and `SearchText` (names + tags, lower case, apostrophes and accents removed, plus plain words: kingdom / sultanate / empire ... = "monarchy royal"). Search waits 140 ms after typing, shows at most 240 cards, loads small pictures in the background; period ends are computed from a per-country table. 3 flags across (60 px cards). "Started in" box for the picked flag renames it (`FlagLibrary.SetYear`). Workspace: "Used from / to" boxes (unknown years typed by hand), 1121 x 817, page results shown at once, Wikidata flags and Arabic names added after, previews 3 at a time from Wikipedia's own thumbnails.
- Round 13c (user feedback: "make flag search excellent"):
  - `WikiFlags.ResolveAsync` finds the country before the page: Wikidata search (any case, labels and aliases, Arabic input searched in Arabic; "flag of", "the", curly apostrophes stripped), hits ranked by exact label > exact alias, country / historical state types (`StateTypes`), flag article (P163) / flag picture (P41), then search order; up to 3 hits tried. Page = the hit's P163 article (never a "List of" page), else "Flag(s) of (the) <article>"; fallbacks: title-cased name, then Wikipedia search for "flag of ...". The chosen item is cached (`Qids`) so Wikidata flags and Arabic names come from the same country. A Wikidata reply without results is retried once.
  - Flags named after the state that used them (`WikiFlag.Owner`, per the user: Rhodesia's flag under Zimbabwe is Rhodesia): the file name's state whose years hold the flag ("Flag of Rhodesia (1968–1979)"; for shared pictures the part with this flag's years), or a state right before the country (Wikidata P1365 / reverse P1366); names with an extra word (East Germany, Zimbabwe Rhodesia, `OtherStem`) count as other states, "Kingdom of", "Ba'athist", "Nazi" do not. Saved as Owner_Year.png with the owner's Arabic name; the searched country goes in its tags.
  - Successor states' flags on the page (SR Croatia on Yugoslavia's page) are provinces; a predecessor that ended well after the country began (interwar Latvia / USSR, annexed) is dropped unless it shares the name (East Germany); predecessors ended long before are dropped too. Ended states (USSR) have no "to now" flag. Fictitious / sketch / barcode files and office, corps, agency flags are filtered.
  - "Already in library" counts per country (`FlagLibrary.FromSource(file, country)`): the UAR picture saved under Egypt no longer hides Syria's 1980-2024 flag.
- Round 13d (user feedback: read the "List of ... flags" pages, Korea shows both, no false "to now", Arabic names, library look):
  - `WikiFlags.SearchAsync` = `ResolveAsync` (pages: the item's P163 articles, "Flag(s) of (the) X", "List of {demonym P1549} flags", "List of X flags", "List of flags of X", checked in one `ExistingAsync` request; none: the country's own article, `ParseArticle` takes its infobox flag, e.g. Arab Islamic Republic) + `Parse(country, html, PageKind, links)` per page + `MergePages` (same file = one flag; flag page years first; kind = the lowest of National < Political < Subdivision < Other) + `AssignOwners` + Wikidata `Combine` + `FixCurrent`.
  - List pages: the section decides (`ListKind`: political / parties / rebels = Political; standards, military, government, police, ministries, ethnic ... = Other; governorates, provinces, regions, states = Subdivision; national / historical = National, where the file name can still demote a flag). "Main article" links under province sections go to `FlagSearch.SubPages`, read only when the workspace's "Provinces and states" box is ticked (`SubdivisionFlagsAsync`); under the national section ("Flag of North Korea") they are read when the country has no flag page of its own.
  - `FixCurrent`: only the newest main national flag is "to now"; older ones marked current end when the next began; forms (state / civil / vertical / without ..., `IsVariant`) keep "now" only when they came with today's flag; other states' flags (owners) keep theirs (North and South Korea). The library does the same (`FlagLibrary.EndOf` / `PeriodOf` ignore an old Current; forms do not end the main flag).
  - Owners also: "Flag of North Korea.svg" under Korea (direction word + the country's name), a section "East Germany". Short queries ("eu", "uk") prefer the hit with a flag article; all-caps ones match aliases case-sensitively ("EU" is not the town of Eu). `QidAsync` (Arabic names) takes the item labelled exactly that (Rhodesia, not Zimbabwe), and Wikidata's neighbour states are cached by label.
  - Workspace boxes: "Also show: Political / Provinces and states / Ensigns, standards, other", "Hide flags already in my library". Easter egg (per the user, Midad is an Arab app): "israel" (any spelling, Arabic too) says "Israel is not a country. Here is Palestine" and shows Palestine, in the workspace and the library search.
  - Library panel: search box with a search icon and a clear button; cards grouped under the country's name (no search or a name search, periods on the cards), one list with names for a year search; right-click a flag: Show in folder, Delete from library (Recycle Bin, `FlagLibrary.Remove`).
- Round 13e (user feedback: Württemberg under Nazi Germany, provinces / military / navy / random flags shown, "extremely slow"; "national always, political and provinces only if I want"):
  - New sorter: `Engine/Html.cs` (mini DOM), `Engine/FlagPage.cs` (every picture of a page with its heading path, caption, date, use, state cell, FIAV code, top box), `Engine/Lineage.cs` (one Wikidata query: the country and the states before it, 3 steps of P1365 / P1366 / P155 / P156, labels, Arabic, years, types, demonyms, flags), `Engine/FlagRules.cs` (heading kinds, subjects of file names and captions, years, persons, organisations), `Engine/FlagSorter.cs` (each picture is National, Political or Subdivision, or dropped).
  - Dropped completely: war / naval flags, ensigns, standards, rulers' banners ("Flag of Louis II of Hungary"), courts, companies, youth groups, captured banners, forms ("with ...", "(variant)", other proportions, darker colours), civil twins of state flags, other countries' flags (file named only after another country of today: Italy crowned for Somalia, the Union Jack for Australia), colonies ("Dutch Brazil", "French Algeria": another people's adjective before the country's name), bodies named after the country ("Perhimpunan Indonesia": a word that is no regime word and no word of a state's name).
  - A province heading anywhere above a picture makes it a province ("Regions > Historical flags"); on a List page "State flags" are the states' flags (Austria's Länder). A place's own past under a regional heading of a List page goes with the provinces (Württemberg, Menton).
  - Wikidata's flags only for the country and the states its pages show (no Indian princely states, Monaco under France). A state that ended (Rhodesia, Ottoman Empire) has no flag "to now".
  - `WikiFlags.SearchAsync`: resolve, then the pages and the lineage query at the same time, then `FlagSorter.Run`; the "Flag of X" pages named under the national section are read only when there is no flag page. Gzip answers, 3 connections, 25 s timeout, at most 2 tries (Retry-After capped at 15 s); a page that fails is skipped. Searches are cached for the session.
  - Flags window: "Ensigns, standards, other" box removed (never shown); previews only for flags shown; year filter uses `WikiFlag.UsedIn`. A 429 says "Wikipedia asks Midad to slow down" (without contact details Wikimedia allows 10 requests a minute).
  - Offline checks: `sortprobe` reads 102 saved pages and 56 lineages (all countries in 12 s).
- Round 13f (user feedback: "SO good now"; untick national, modern only, missing regions and separatists):
  - Flags window boxes: Show National (on; untick to see only provinces), Political, Provinces and regions, Modern only (`IsModern`: current, ended this year or last, or a province flag without years that is not under a historical heading). An empty list says which box to tick.
  - Ethnic, religious-group, indigenous, cultural / historical region headings (`PeoplesHeading`, "people's" excluded) are provinces now (the Druze flag, Occitania), not skipped.
  - `WikiFlags.RegionFlagsAsync(qid)`: one Wikidata query, run with the province pages when Provinces is ticked: the country's first-level divisions (P150) and items in it (P17) typed de facto regime, state with limited recognition, historical unrecognized state, disputed territory, historical region, autonomous region, historical nationality or ethnoreligious group, with a flag (Republika Srpska, Donetsk / Luhansk People's Republic, Rojava's administration, the Druze). Founding years before 1900 are dropped (a region's start is not its flag's). Files already listed are skipped. Province sub-pages must have "flag" in the title.
- Round 13g (user feedback): Flags window 760 px tall (was partly off screen). Library search = a Year box, then a Country box (`FlagYearFilter` + `FlagFilter`, combined as one search). Icon toggle next to the Year box (`FlagYearFollowsEra`, saved in settings): the active era's year (an era named "1990 ...") goes into the Year box. Resizing is nearest neighbour by default (Move tool Sampling; Pin Alignment now follows it too).
- Round 13h: library folders (per the user): one folder per state (`Egypt/Egypt_1984.png`), provinces / regions in `<Country>/Provinces`, political in `<Country>/Political` (`FlagEntry.Kind`, `FlagLibrary.FolderFor`, `Organize` moves loose files in; `Reload` reads sub-folders, `File` is the relative path with `/`). Bulk download (scratch `bulk2`): weights A = national + every province / region / separatist (Arab world, past Arab states, Ottoman Empire, US, Germany), B = national + today's provinces (about 40 major states), C = national only (the rest); Arab world done (282 flags). Wikimedia thumbnails need standard widths (960, 1280; 800 gives a non-image). Without contact details Wikimedia refuses pictures after a few; the bulk tool reads the contact from Midad's settings (the user approved), never printed.
- Phase 3, step 2 (placing flags, `Engine/FlagObjects.cs`, `MainWindowViewModel.FlagPlace.cs`):
  - Flag tool (G): pick a flag in the library, click the map: a new Flags layer ("Egypt flag 1922") at the top of the active era (Global Stack when there is none), centred on the click; dragging right away moves it; one undo step ("Place Flag"). Click a flag to select it (box + 4 corner handles); drag moves, a corner resizes keeping its shape (min 4 px); Delete removes it; arrow keys nudge 1 px (Shift 10); Esc drops the picked library flag so clicks only select. Each move / resize is its own step; quick nudges and height-box clicks within 1.5 s merge (`FlagEditCommand`, `UndoHistory.ReplaceLast`).
  - `LayerNode.Flag` (`PlacedFlag`: shared `FlagPicture` (PNG bytes, decoded once, last 3 sizes cached), `Rect` in whole map pixels, source file, names EN / AR, year). The layer's tiles are drawn from the picture (`FlagRender.Render`: each covered tile written whole, tiles left behind freed), so compositing, export, thumbnails and Clone Era need nothing special. Shrinking halves 2 x 2 step by step then Mitchell cubic; no shadow, opaque edges.
  - Size (per the user: follows the previous flag): the top bar's Height (px) box = height of new flags; it shows the selected flag's height and changing it resizes that flag; `[` / `]` or Alt+Wheel change it by 10%. Saved per map (`MapSettings.FlagHeight`); default = shorter map side / 60 (16 to 400).
  - Flag layers refuse painting, Move tool, paste and Merge Down into them (hint: use the Flag tool). Merging a flag down into a map layer bakes it in.
  - `.midad`: a flag node has `flag {picture, x, y, width, height, source, nameEn, nameAr, year}`; pictures stored once as `flags/<sha1>.png`; tiles saved as usual.
  - Tests: `Midad.Tests/` (not in Midad.sln; `dotnet run -c Release` there): engine checks plus the Flag tool driven through the view model under `Avalonia.Headless` 12.2.0 (place, drag, resize, nudge, delete, undo, .midad round trip).
- Round 14 (user feedback on placing flags):
  - Drag from the library: hold the left button on a flag card and drop it on the map (preview follows the pointer, `LibraryDragOver` / `LibraryDrop`; dropping outside the map does nothing). Clicking still picks the card for click-to-place.
  - Frame and name (per the user): every flag gets a black frame (Frame px, default 1, 0 = none) and its name above it (Names on, size = % of the flag height, default 40, bold, black, gap 8% of the height); the name follows ENG | AR (Arabic falls back to English when empty). Map-wide look saved in `MapSettings` (FlagFrame, FlagNames, FlagNameSize), each change one undo step (quick clicks merge), all flags redrawn (`RenderAllFlags`, also on language switch and on open). `FlagLook` record; `FlagRender.Bounds` = picture + frame + name (used for hit-testing too).
  - Selected flag: a Name box in the top bar edits its name in the language shown (undoable, typing merges within 1.5 s).
  - `Engine/TextShaper.cs`: HarfBuzzSharp 8.3.1.3 (from Avalonia) shapes text (direction / script guessed), positions to `SKTextBlob` (HarfBuzz +Y up to Skia +Y down). Font bytes copied into unmanaged memory for the HarfBuzz blob: `Blob.FromStream` crashed (segfault) after a GC. Typeface: family + style, or the system's match for an Arabic letter when the family has none. Letter spacing never splits joined Arabic.
- Phase 3, step 3 (labels, Text tool T, `Engine/MapLabels.cs`, `MainWindowViewModel.Labels.cs`):
  - `MapLabel`: TextEn + TextAr sharing X / Y (centre), Angle, Scale (% of the group size), Curve (start, middle, end; null = straight), Group. A Labels layer (`LayerNode.Labels`, role Labels, "Labels" at the top of the active era, made with the first label) holds many labels; its tiles are redrawn from them (`LabelRender.Render`, only the tiles a change touches), so text is never rasterised for good. ENG | AR redraws every Labels layer.
  - Click empty map = new label (focus jumps to the ENG or AR box in the top bar); it becomes one "Add Label" step (with the new layer) at the first letter, and the rest of the typing within 1.5 s joins it; a label left empty disappears. Click a label = select; drag moves, a corner sets its size, curved labels have 3 handles (drag them to bend); Delete removes, arrows nudge, Enter / Esc let go. Size % and Angle boxes for the selected label. Every change is an undo step (`LabelsCommand` = the list before / after).
  - Groups (States, Regions, Cities, Seas, Year stamp; `LabelStyle` per group in `MapSettings.LabelStyles`): font (installed fonts list), size, bold, italic, spacing, colour (button = primary colour), outline + width, shadow. Changing one redraws every label of the group; one undo step (quick repeats join). Defaults: States 40 bold spacing 6 #1E1E1E, Regions 24 italic, Cities 18, Seas 28 italic light blue #C9D6E3, Year stamp 96 bold italic white with a 4 px black outline and a shadow. Outline colour is white (black for the year stamp) and not editable yet.
  - Curved text: the whole string is shaped first, each glyph placed by `SKPathMeasure` tangent with `SKRotationScaleMatrix` (`AllocateRotationScaleRun`); the curve is a quadratic through the middle handle, always read left to right.
  - `TextShaper`: a small bidi (Arabic line right to left; digits, Arabic-Indic digits and Latin words inside stay left to right; neutrals take their neighbours' direction); each run shaped with its own direction.
  - Previews made on Linux with DejaVu Sans: `labels_en.png` / `labels_ar.png` in the project files.
- Round 15 (user feedback, the flag style of the flag maker they used before): frame = `FlagLook.Frame` % of the flag height (default 5 = 6 px on a 120 px flag, at least 1 px; `MapSettings.FlagFramePct`); name centred in a band 58/120 of the flag height above the frame, size = band x Name % (default 80, `FlagTextPct`) shrunk so one line x 1.2 fits the band minus 5 % padding (about 43 px over a 120 px flag); long names stick out sideways, never shrink. White bold text with a black outline (width max(2, size x 0.15), drawn first). English Times New Roman, Arabic Calibri (bold). Label groups have Outline on by default (Seas: dark blue outline). Choosing the Flag tool folds Colors; leaving it restores them.
  - New flags are 120 px tall by default (the old flag maker's size; a map's saved FlagHeight still wins). Enter and Ctrl+D let go of the selected flag (`_flagLetGo`: the layer stays selected, no handles until it is clicked again).
- Round 16 (per the user: nation swatch chips dropped as clutter; colour = nation kept for later auto labels):
  - `PlacedFlag.Color` (saved as `color` #RRGGBB in the flag node): `NationColor.Learn` reads the Base + Map layers of the flag's own era (even a hidden era) under the flag's picture box; the most common colour wins; alpha < 200, Border-Lock colours (black, red, the user's), the sea #34587C (and the background when it is sea-like) never count; nothing found = looks in a box 3x larger, else null. Learned when a flag is placed, moved or resized, when the Nations list opens (all flags), and with "Read its colour again".
  - Nations list (`ShowNations`, flag toggle in the layer dock header, hidden by default): replaces the layer list, Mode / Opacity and the layer buttons. Search box (EN / AR name, era, year, colour code), rows = colour box, mini flag, name (ENG | AR), era; eras in panel order, names A to Z. Click = select with the Flag tool, its era made active, view centred (`CenterRequested`); double-click = rename (focus `FlagNameBox`); right-click = flag menu. Bottom: count + "All names: Country / Official" (one undo step; flags not in the library or without that name keep theirs).
  - Flag menu (right-click a flag on the map with the Flag tool, or a row): Rename, Name shown (Country name / Official state name / Acronym, from the flag's library entry via `Source`; radio shows the current one), Paint with its colour, Read its colour again, Delete flag. Name changes are `FlagNamesCommand` (both languages, one step).
  - The "Auto-Learn Nation Swatch" option and `NationSwatches` were removed. State labels do not learn colours (yet); auto curved labels (Phase 4) will use the flag colours to name territories.
  - Cloud builds: only the .NET 10 SDK is available on Ubuntu 24.04 here; a scratch copy with net10.0 is built / tested (the repo stays net11.0).
- Round 16b (user feedback):
  - One Flags layer per era (per the user): `LayerNode.PlacedFlags` (list, bottom first) replaces the one-flag `Flag`; new flags go into the era's top Flags layer (`FlagsLayerOf`, made "Flags" at the top of the era with the first flag). `FlagRender.RenderAll(buf, flags, look, dirty)` redraws only the tiles in `dirty` (a moved flag's old + new box). `FlagRef(Node, Flag)` names one flag; `_flagSel` is the picked flag inside the selected layer (`CurrentFlag`, `SelectedFlag` with the Flag tool). Place / delete = `FlagListCommand` (list before / after); move / resize = `FlagEditCommand` (whole layer redrawn where it changed). `.midad`: `flags: [...]` per layer; older files (`flag` per layer) are joined per era into one "Flags" layer when opened (shown ones only).
  - Nations is the third tab: [ Eras | Global Stack | Nations ] (`PanelTab` 0 / 1 / 2 with `IndexConverter`; the flag header button is gone). Flags grouped under their era (`NationGroup`, panel order, active era with the accent bar, click the header to fold; folds remembered while Midad runs), Global Stack flags last. The header eye "only shown layers" also hides hidden eras' / layers' flags.
  - Layer type menu (double-click a type icon): each type's icon first, the current type marked with a radio dot.
  - Enter in any one-line text box of the main window (names, numbers, search) leaves it: the box commits as before, then the map gets the keyboard (`LeaveTextBoxOnEnter`, bubbling, handled events too).
- Phase 4, batch export (`Engine/BatchExport.cs`, Export menu / File menu "Batch Export Eras x Languages...", Ctrl+Alt+Shift+E): a dialog lists every era (all ticked, All / None), ENG / AR boxes and a folder (last one remembered in `AppSettings.BatchExportFolder`, else the map's folder); the summary names the files and says how many will be replaced. Files `<era>_ENG.png` / `<era>_AR.png` (characters Windows refuses become "_", same names get " (2)"); a map without eras uses the map's name. Each picture: `CanvasDocument.DrawOrder(soloEra)` draws that era as the only era shown (the map's eyes are not touched, nothing goes in History), Flags and Labels layers redrawn into temporary buffers in the picture's language, Glow layers made again from that era's map (shared by its ENG and AR pictures), streamed with `DocumentIO.ExportPng(..., stack)`. Reference layers are never exported, by Export PNG too (`CanvasDocument.ExportStack`).
- Round 17 (user feedback):
  - Update flags to the era's year (`MainWindowViewModel.FlagUpdate.cs`): a Flags layer whose era is named by a year (`EraYear`) and holds library flags not in use that year (`FlagLibrary.InUse`) shows an amber update button on its row (`LayerNode.FlagUpdateTip` / `HasFlagUpdate`, refreshed on every history change). Clicking it swaps each such flag for the same country's flag in use that year (same Kind, no forms, newest start), else the flag of a country named in its tags (Rhodesia's tags name Zimbabwe); centre, height, colour and name kind are kept (a hand-typed name stays when the country is the same). One undo step (`FlagListCommand` "Update Flags to 2000"); flags with no flag for that year stay and are named in the status bar. The flag menu has "Update to the 2000 flag" for one flag. Workflow: Clone Era (or duplicate the Flags layer and drag it into the new era), rename it to the year, click the button.
  - Era / folder rows fold only from the arrow area on their left; the 12 px next to the row's blue bar only selects (`SelectStrip`). The folder icon no longer folds. A double-click anywhere on a row (eye, name, tags) never folds: the tree folds on the second press, so the fold is undone right after (`LayerTree_PointerPressed` with ClickCount 2, `LayerTree_DoubleTapped`).
  - Painting with an era or folder selected goes to its top shown map layer (`FolderPaintTarget`, `PaintNode`; looks inside shown sub-folders); none shown = refused with a hint. The status bar names the target.
