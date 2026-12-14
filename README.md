# Keegan's Shader Tools

A comprehensive **Unity Editor Diagnostic, Cross-Shader Material Converter, and Namespace Dictionary Suite** designed for VRChat creators working across **Poiyomi**, **lilToon**, and **Hibiki** shaders.

---

## Key Features

### 1. Scanner & Export (`Scanner & Export` Tab)
- **Batch Target Queue:** Scan individual materials, scene renderers, or entire avatar/prefab hierarchies at once.
- **Project Shader Scanner:** Automatically discovers `.shader` assets across `Assets/` and `Packages/` (VPM), groups variants by shader family, and exports deduplicated schema logs or imports unmapped properties directly into the Namespace Dictionary.
- **Auto-Unlock Support:** Non-destructively unlocks `Hidden/Locked/` Poiyomi and lilToon materials prior to scanning.
- **Multi-Format Exports:** Generates detailed diagnostic `.txt` logs, cross-shader `CrossShader_Map.csv` spreadsheets, and structured `ShaderTools_State.json` reports (including texture resolution, `sRGB` vs. `Linear` color space, UV channel `UV0`–`UV3`, Hibiki `_PackedArray` slices, and runtime VRAM footprint in `MB`).

### 2. Virtualized Diagnostic Log Viewer (`Log Viewer` Tab)
- **High-Performance Viewport Rendering:** Renders visible lines only so multi-avatar logs scroll smoothly with zero GPU spikes.
- **3-Tier Color-Coded Severity:**
  - **Red (`[CRITICAL]`):** Active features with missing/stripped keywords (including Hibiki's inverted `HIBIKI_LEFT_OUT_*` stripping checks), active masks imported as `sRGB`, leftover foreign keywords, and render queue mismatches.
  - **Yellow (`[WARNING]`):** Untoggled/inactive layer advisories, locked shader notices, and 0-based vs. 1-based indexing notes.
  - **Green (`[COMPATIBLE]`):** Verified cross-shader property alignments.
- **Quick Triage:** Includes live keyword filtering, severity toggles, and a **Next Issue** jump button.

### 3. Cross-Shader Material Converter (`Material Converter` Tab)
- **Cross-shader conversion:** Audit and convert between Poiyomi, lilToon, and Hibiki. **Save Copy** is enabled by default and writes new materials to the selected output folder.
- **Target Avatar & Material List Modes:** Convert an entire avatar's materials in one batch or hand-pick specific materials with `+ / -`.
- **Two-Sided Assistive Mode & Debug Audit:**
  - **Pre-Conversion Audit:** Flags missing or incompatible target properties, mask and blend settings that need review, and render-type differences before creating assets.
  - **Side-by-Side Split View:** Displays the **ORIGINAL** material on the left and the live editable **TARGET** material on the right.
  - **Struggles Only Filter:** Highlights unmapped masks or misplaced mask textures in **red `[STRUGGLE]` cards** across both panes for fast manual adjustment.

### 4. Live Namespace Dictionary (`Namespace Dictionary` Tab)
- **3-Way Property Registry:** Live editable mapping table (`Poiyomi` <-> `lilToon` <-> `Hibiki`) saved to `Settings/ShaderNamespaceDictionary.json`.
- **Visual Health & Gap Audit:** Highlights complete 3-way rows (`[OK]` in green), missing shader gaps (`[GAP]` in yellow), and duplicate collisions (`[CONF]` in red), with one-click **Purge Noise** and **Scan Log for Mappings** tools.

### 5. Cross-Platform AI & MCP Integration (`Settings/`)
- **Zero-Dependency Local MCP Server (`Settings/shader_tools_mcp.py`):** Exposes `get_shader_diagnostics`, `query_namespace_dictionary`, and `add_dictionary_mapping` via standard `stdio` JSON-RPC.
- **One-Click Setup (`Integration & MCP Settings`):** Generates `Settings/keegans-shader-tools.mcpb`, `Settings/SKILL.md`, and `Settings/mcp_config.json`, or auto-registers workspace configs for **Claude Desktop**, **Claude Code**, **Cursor**, **Windsurf**, and **VS Code / Copilot**.

---

## Installation
1. Clone or extract this repository into your Unity project's `Assets/ShaderCompare/` folder.
2. Install the shader families you intend to convert between in the Unity project.
3. Open **Tools > Keegans Material Compare** for the avatar preview and export workflow, or **Tools > Keegan's Shader Tools > Open Shader Tools** for the scanner, converter, and dictionary.

## Compare and export an avatar

1. In **Compare Avatars**, set the source avatar and choose the target shader, such as `!Hibiki/Toon`.
2. Run **Copy & Export Mats** to create new materials and a conversion manifest.
3. Use **Create Test Avatar** to make a comparison copy, then **Apply to Test Avatar** to assign the exported materials.
4. Compare the original and converted avatars under the same preview lighting. Repeat with fresh exports after changing conversion settings.

Compatible texture references, tiling, and offsets carry across. The Poiyomi-to-Hibiki path also handles Hibiki texture-slot switches, packed decal and detail mask channels, supported decal blend modes, and solid-tint detail layers. Hibiki and Poiyomi use different neutral saturation values. The converter translates between them and uses the saturation component of lilToon's HSVG setting.

### Debug logs

The **Debug** tab groups **Logs**, **Errors**, **Issues**, **Missing Namespace**, **Material Settings**, and **Shader Keywords** for the current comparison. Copy an individual section or use **Copy All Logs**. **Export All Logs** writes `all_logs.txt`, the text and JSON issue reports, deferred fixes, and material settings to `ShaderCompare/<material>/IssueLogs` under the Unity project root. Material export and **Export All Logs** leave File Explorer closed.

### Known conversion issues

| Issue | What to verify |
| --- | --- |
| Poiyomi hair color and gradients differ in Hibiki | Runa's dark blue strands and gold tips can appear lighter or flatter in Hibiki. Check the hair decal's UV2 mask, the custom toon ramp, and the source's Lighten blend mode. Hibiki has no direct equivalent for that blend. |
| Decals and masked details can be missing or weaker | Compare the Runa chest markings and torso detail after a fresh export. Check the mask channel, UV set, tiled placement, and solid-tint layers that use a shader fallback image. The converter now handles the fallback fill, but visual parity is pending. |

## Folder Structure
```text
Assets/ShaderCompare/
├── MaterialCompareWindow.cs       # Avatar comparison, material export, and Debug tab
├── AGENTS.md                        # Universal discovery rules for AI coding agents
├── README.md                        # Project documentation
├── Run_Offline_Scanner.bat          # Windows launcher for standalone YAML material scan
├── ScanOffline.ps1                  # PowerShell offline .mat YAML parser
├── Editor/
│   ├── ShaderLoggerWindow.cs        # Main 4-tab Unity EditorWindow UI & converter
│   ├── ShaderNamespaceRegistry.cs   # Cross-shader dictionary & JSON persistence
│   └── ShaderAIStateExporter.cs     # Structured JSON report & MCP config builder
└── Settings/
    ├── ShaderNamespaceDictionary.json
    ├── shader_tools_mcp.py
    ├── keegans-shader-tools.mcpb
    ├── mcp_config.json
    ├── SKILL.md
    └── RULESET_AND_ARCHITECTURE.md
```
