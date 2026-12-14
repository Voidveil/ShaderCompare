using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public class MaterialCompareWindow : EditorWindow
{
    const string DictionaryPath = "Assets/Shader Helper/Editor/ShaderNamespaceDictionary.json";
    const string DefaultHibikiShaderName = "!Hibiki/Toon";

    static readonly string[] ProtectedTargets =
    {
        "_MainTex", "_Color", "_BumpMap", "_ShadeColor",
        "_OutlineColor", "_GrabPassBlur", "_AlphaFresnelStrength",
        "_SubsurfaceMask", "_SubsurfaceColor"
    };

    enum Status { Differs, NoMatch, Matched, Ignored }
    enum LocalMatchTier { None, Weak, Possible, Good, High, Exact }

    class SmartSuggestion
    {
        public string TargetProperty;
        public float Confidence;
        public LocalMatchTier Tier;
    }

    class Row
    {
        public string name;
        public string dest;
        public string label;
        public string section;
        public string nsLabel;
        public bool isActiveSource;
        public bool isTexture;
        public Status status;
        public bool isSuggestedMatch;
        public SmartSuggestion suggestedMatch;
    }

    [System.Serializable] class Entry { public string Category, Label, Poiyomi, LilToon, Hibiki; }
    [System.Serializable] class Dict { public Entry[] Items; }
    [System.Serializable] class Change { public string property, value; }
    [System.Serializable] class ChangeFile { public Change[] changes; }

    [System.Serializable]
    class ExportedMatRecord
    {
        public string sourceMaterial;
        public string sourceGuid;
        public string sourceShader;
        public string exportedMaterialPath;
        public string targetShader;
        public int movedSafeCount;
        public int withheldOrDeferredCount;
        public string[] movedSafeProperties;
        public string[] withheldOrDeferredProperties;
    }

    [System.Serializable]
    class ConversionExportManifest
    {
        public string exportedAtUtc;
        public string exportFolder;
        public string targetShader;
        public int copiedMaterialCount;
        public ExportedMatRecord[] materials;
    }

    [System.Serializable] class MaterialIssueEntry
    {
        public string rendererName;
        public int slot;
        public string sourceMaterial;
        public string sourceShader;
        public string targetMaterial;
        public string targetShader;
        public string issue;
    }

    [System.Serializable] class PropertyIssueEntry
    {
        public string section;
        public string sourceNamespace;
        public string status;
        public bool hiddenInUi;
        public bool isDefault;
        public bool featureOff;
        public bool isActiveSource;
        public bool needsManualFix;
        public bool actionRequired;
        public string deferredFixReason;
        public string sourceProperty;
        public string sourceLabel;
        public string sourceType;
        public string sourceValue;
        public string targetProperty;
        public string targetValue;
        public string suggestedProperty;
        public float suggestedConfidence;
    }

    [System.Serializable] class IssueReport
    {
        public string exportedAtUtc;
        public string sourceAvatar;
        public string targetAvatar;
        public string originalMaterial;
        public string convertedMaterial;
        public int actionableManualFixCount;
        public MaterialIssueEntry[] materialIssues;
        public PropertyIssueEntry[] propertyIssues;
        public PropertyIssueEntry[] deferredFixes;
    }

    Material original, converted, originalDefaults;
    Shader selectedTargetShader;
    string exportFolderAssetPath = "Assets/ShaderCompare/ExportedMaterials";
    Renderer target;
    PreviewRenderUtility preview;
    Bounds cachedBounds;
    bool hasCachedBounds;
    readonly Dictionary<Renderer, Mesh> baked = new Dictionary<Renderer, Mesh>();
    GameObject sourceAvatar, targetAvatar;

    class Pair
    {
        public Material from;
        public Material to;
        public Renderer renderer;
        public Renderer targetRenderer;
        public int slot;
    }

    List<Pair> pairs = new List<Pair>();
    int selected = -1;

    enum Tab { Avatars, Materials }
    Tab tab;
    // Each tab keeps its own selection.
    readonly Material[] keptOriginal = new Material[2], keptConverted = new Material[2];
    readonly Renderer[] keptRenderer = new Renderer[2];
    bool wholeAvatar = true;
    Vector2 pan;
    Vector2 orbit = new Vector2(180, 0), scroll;
    float zoom = 1f;
    string search = "";
    bool showDebug;

    // Material view: preview on a mesh instead of the sphere.
    bool meshView;
    Mesh previewMesh;
    List<Renderer> meshUsers;
    Material meshUsersOriginal, meshUsersConverted;
    bool hideMatched, hideUnused, hideDefaults, hideFallbacks, hideIgnored, hideNoMatch, showPreview, showNames, useSmartFallback, sceneLighting;
    bool openShaderFoldout = true;
    bool openSettingsFoldout = false;
    float previewHeight;
    List<Row> rows = new List<Row>();
    int[] counts = new int[4];
    string rowsSignature;
    readonly HashSet<string> collapsed = new HashSet<string>();
    HashSet<string> ignored = new HashSet<string>();
    Shader ignoredFor;
    readonly Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> builtIn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> defaultValueCache = new Dictionary<string, string>();
    Shader cachedDefaultShader;

    List<Shader> cachedProjectShaders;

    struct TargetPropInfo
    {
        public string Name;
        public string Label;
        public string NormName;
        public string NormLabel;
        public ShaderPropertyType Type;
    }

    List<TargetPropInfo> cachedTargets;
    Shader cachedTargetShader;

    GUIStyle _badgeLabelStyle;
    GUIStyle BadgeLabelStyle => _badgeLabelStyle ??= new GUIStyle(EditorStyles.miniLabel)
    {
        fontStyle = FontStyle.Bold,
        alignment = TextAnchor.MiddleLeft
    };

    [MenuItem("Tools/Keegans Material Compare")]
    static void Open() => GetWindow<MaterialCompareWindow>("Keegans Material Compare");

    void OnEnable()
    {
        minSize = new Vector2(640, 420);
        hideMatched = Pref("hideMatched", true);
        hideUnused = Pref("hideUnused", true);
        hideDefaults = Pref("hideDefaults", true);
        hideFallbacks = Pref("hideFallbacks", true);
        hideIgnored = Pref("hideIgnored", true);
        hideNoMatch = Pref("hideNoMatch", false);
        showPreview = Pref("showPreview", true);
        showNames = Pref("showNames", true);
        useSmartFallback = Pref("useSmartFallback", true);
        sceneLighting = Pref("sceneLighting", true);
        tab = (Tab)EditorPrefs.GetInt("MatCompare.tab", 0);
        meshView = Pref("meshView", false);
        openShaderFoldout = Pref("fold.shader", true);
        openSettingsFoldout = Pref("fold.settings", false);
        previewHeight = EditorPrefs.GetFloat("MatCompare.previewHeight", 240);
        exportFolderAssetPath = EditorPrefs.GetString("MatCompare.exportFolder", "Assets/ShaderCompare/ExportedMaterials");

        var savedShaderName = EditorPrefs.GetString("MatCompare.targetShader", DefaultHibikiShaderName);
        selectedTargetShader = Shader.Find(savedShaderName) ?? FindHibikiToonShader();

        RefreshShaderList();
        LoadDictionary();
        Application.logMessageReceived += CaptureDebugLog;
    }

    static bool Pref(string key, bool fallback) => EditorPrefs.GetBool("MatCompare." + key, fallback);

    void SetPrefBool(string key, bool val) => EditorPrefs.SetBool("MatCompare." + key, val);

    void OnDisable()
    {
        Application.logMessageReceived -= CaptureDebugLog;
        EditorPrefs.SetFloat("MatCompare.previewHeight", previewHeight);
        EditorPrefs.SetString("MatCompare.exportFolder", exportFolderAssetPath);
        if (selectedTargetShader)
            EditorPrefs.SetString("MatCompare.targetShader", selectedTargetShader.name);

        preview?.Cleanup();
        preview = null;
        foreach (var mesh in baked.Values) if (mesh) DestroyImmediate(mesh);
        baked.Clear();
        if (originalDefaults) DestroyImmediate(originalDefaults);
    }

    void InvalidateRows() => rowsSignature = null;

    void RefreshShaderList()
    {
        var list = new List<Shader>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddShader(Shader s)
        {
            if (!s || string.IsNullOrEmpty(s.name)) return;
            if (seen.Add(s.name)) list.Add(s);
        }

        AddShader(FindHibikiToonShader());

        foreach (var guid in AssetDatabase.FindAssets("t:Shader"))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            AddShader(AssetDatabase.LoadAssetAtPath<Shader>(path));
        }

        if (converted && converted.shader) AddShader(converted.shader);
        if (original && original.shader) AddShader(original.shader);
        if (selectedTargetShader) AddShader(selectedTargetShader);

        cachedProjectShaders = list
            .OrderByDescending(s => s.name.IndexOf("Hibiki", StringComparison.OrdinalIgnoreCase) >= 0)
            .ThenBy(s => s.name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    void LoadDictionary()
    {
        map.Clear();
        map["_ShadowColor"] = "_ShadeColor";
        map["_ShadowColorTex"] = "_ShadeMap";
        map["_ShadowBorder"] = "_ShadeBorder";
        map["_ShadowBlur"] = "_ShadeSoftness";
        map["_MonochromeLighting"] = "_LightMonochrome";
        map["_RimBlur"] = "_Rim1Softness";
        map["_Bump2ndMap"] = "_DetailNormalMap";
        map["_Bump2ndScale"] = "_DetailNormalScale";
        map["_Bump2ndScaleMask"] = "_DetailNormalTex";
        map["_MatCapMainStrength"] = "_Matcap1SurfaceColor";
        map["_AlphaMask"] = "_AlphaMap";
        map["_Emission2ndBlend"] = "_Emission2Strength";
        map["_Emission2ndBlendMask"] = "_Emission2MaskTex";
        map["_Emission2ndColor"] = "_Emission2Color";
        map["_Emission2ndMap"] = "_Emission2Map";
        map["_EmissionBlend"] = "_EmissionStrength";
        map["_EmissionBlendMask"] = "_EmissionMaskTex";
        map["_MatCap2ndBlendMask"] = "_Matcap2MaskTex";
        map["_MatCap2ndTex"] = "_Matcap2Tex";
        map["_MatCapBlendMask"] = "_Matcap1MaskTex";
        map["_MatCapColor"] = "_Matcap1Color";
        map["_MatCapTex"] = "_Matcap1Tex";
        map["_OutlineWidthMask"] = "_OutlineMaskTex";
        map["_RimBorder"] = "_Rim1Width";
        map["_RimColor"] = "_Rim1Color";
        map["_RimColorTex"] = "_Rim1MaskTex";
        map["_UseEmission"] = "_EmissionOn";
        map["_UseEmission2nd"] = "_Emission2On";
        map["_UseMatCap"] = "_Matcap1On";
        map["_UseMatCap2nd"] = "_Matcap2On";
        map["_UseRim"] = "_Rim1On";
        // Poiyomi MatCap names.
        map["_MatcapEnable"] = "_Matcap1On";
        map["_Matcap"] = "_Matcap1Tex";
        map["_MatcapMask"] = "_Matcap1MaskTex";
        map["_Matcap2Enable"] = "_Matcap2On";
        map["_Matcap2"] = "_Matcap2Tex";
        map["_Matcap2Color"] = "_Matcap2Color";
        map["_Matcap2Mask"] = "_Matcap2MaskTex";
        map["_MatCap2ndColor"] = "_Matcap2Color";

        // Poiyomi emission names.
        map["_EnableEmission"] = "_EmissionOn";
        map["_EmissionMask"] = "_EmissionMaskTex";
        map["_EnableEmission1"] = "_Emission2On";
        map["_EmissionColor1"] = "_Emission2Color";
        map["_EmissionMap1"] = "_Emission2Map";
        map["_EmissionStrength1"] = "_Emission2Strength";
        map["_EmissionMask1"] = "_Emission2MaskTex";

        // Poiyomi decals. Poiyomi numbers them from 0 (no suffix), Hibiki from 1.
        for (int i = 0; i < 4; i++)
        {
            string from = i == 0 ? "" : i.ToString(), to = $"_Decal{i + 1}";
            map["_DecalEnabled" + from] = to + "On";
            map["_DecalTexture" + from] = to + "Tex";
            map["_DecalColor" + from] = to + "Color";
            map["_DecalBlendAlpha" + from] = to + "Opacity";
        }
        map["_DecalMask"] = "_Decal1MaskTex";

        // Poiyomi details.
        map["_DetailMask"] = "_DetailTexMaskTex";
        map["_DetailTexIntensity"] = "_DetailStrength";
        map["_DetailBrightness"] = "_DetailGain";

        // Poiyomi emission layers 3 and 4.
        for (int i = 2; i < 4; i++)
        {
            string to = $"_Emission{i + 1}";
            map["_EnableEmission" + i] = to + "On";
            map["_EmissionColor" + i] = to + "Color";
            map["_EmissionMap" + i] = to + "Map";
            map["_EmissionStrength" + i] = to + "Strength";
            map["_EmissionMask" + i] = to + "MaskTex";
        }

        // Poiyomi MatCap strength, rim light and outline.
        map["_MatcapIntensity"] = "_Matcap1ColorIntensity";
        map["_Matcap2Intensity"] = "_Matcap2ColorIntensity";
        map["_EnableRimLighting"] = "_Rim1On";
        map["_RimLightColor"] = "_Rim1Color";
        map["_RimMask"] = "_Rim1MaskTex";
        map["_RimWidth"] = "_Rim1Size";
        map["_EnableOutlines"] = "_OutlineOn";
        map["_LineColor"] = "_OutlineColor";
        map["_OutlineMask"] = "_OutlineMaskTex";

        // Poiyomi lighting.
        map["_LightingMonochromatic"] = "_LightMonochrome";

        builtIn.Clear();
        foreach (var pair in map) builtIn[pair.Key] = pair.Value;

        if (File.Exists(DictionaryPath))
        {
            var dict = JsonUtility.FromJson<Dict>(File.ReadAllText(DictionaryPath));
            if (dict?.Items != null)
            {
                foreach (var e in dict.Items)
                {
                    if (string.IsNullOrEmpty(e.Hibiki)) continue;
                    if (!string.IsNullOrEmpty(e.LilToon)) map[e.LilToon] = e.Hibiki;
                    if (!string.IsNullOrEmpty(e.Poiyomi)) map[e.Poiyomi] = e.Hibiki;
                }
            }
        }
        InvalidateRows();
    }

    static string NormalizeToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string s = value.ToLowerInvariant()
            .Replace("_", string.Empty)
            .Replace(" ", string.Empty)
            .Replace("-", string.Empty)
            .Replace("2nd", "2")
            .Replace("3rd", "3");
        return s.Replace("texture", "\u0001")
                .Replace("tex", "texture")
                .Replace("\u0001", "texture");
    }

    static float NameSimilarity(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0f;
        if (a == b) return 1f;
        int n = a.Length, m = b.Length;
        if (n > 64 || m > 64) return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? 1f : 0f;
        int[] prev = new int[m + 1];
        int[] curr = new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;
        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            char sc = a[i - 1];
            for (int j = 1; j <= m; j++)
            {
                int cost = sc == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(prev[j] + 1, curr[j - 1] + 1), prev[j - 1] + cost);
            }
            var tmp = prev; prev = curr; curr = tmp;
        }
        int maxLen = Math.Max(n, m);
        return maxLen == 0 ? 0f : 1f - ((float)prev[m] / maxLen);
    }

    List<TargetPropInfo> GetTargetList(Shader shader)
    {
        if (shader == null) return new List<TargetPropInfo>();
        if (cachedTargetShader == shader && cachedTargets != null) return cachedTargets;
        var list = new List<TargetPropInfo>();
        int count = shader.GetPropertyCount();
        for (int i = 0; i < count; i++)
        {
            string pName = shader.GetPropertyName(i);
            string pLabel = Label(shader, i);
            list.Add(new TargetPropInfo
            {
                Name = pName,
                Label = pLabel,
                NormName = NormalizeToken(pName),
                NormLabel = NormalizeToken(pLabel),
                Type = shader.GetPropertyType(i)
            });
        }
        cachedTargetShader = shader;
        cachedTargets = list;
        return cachedTargets;
    }

    SmartSuggestion FindSmartSuggestion(string sourceName, string sourceLabel, ShaderPropertyType sourceType)
    {
        if (sourceType == ShaderPropertyType.Texture) return null;
        var activeTargetMat = converted ?? (selectedTargetShader ? new Material(selectedTargetShader) { hideFlags = HideFlags.HideAndDontSave } : null);
        if (activeTargetMat == null || activeTargetMat.shader == null) return null;

        try
        {
            if (!useSmartFallback) return null;
            var targets = GetTargetList(activeTargetMat.shader);
            if (targets.Count == 0) return null;

            string srcNormName = NormalizeToken(sourceName);
            string srcNormLabel = NormalizeToken(sourceLabel);
            string srcGroup = Group(sourceType);

            string bestTarget = null;
            float bestScore = 0f;

            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                if (Group(t.Type) != srcGroup) continue;
                if (!Has(activeTargetMat, t.Name)) continue;

                float score = 0f;
                if (sourceType == t.Type) score += 30f;
                else score += 15f;

                if (string.Equals(sourceName, t.Name, StringComparison.OrdinalIgnoreCase)) score += 100f;
                if (!string.IsNullOrEmpty(srcNormName) && srcNormName == t.NormName) score += 80f;
                if (!string.IsNullOrEmpty(srcNormLabel) && srcNormLabel == t.NormLabel) score += 60f;
                if (map.TryGetValue(sourceName, out var mapped) && string.Equals(mapped, t.Name, StringComparison.OrdinalIgnoreCase))
                    score += 150f;

                score += NameSimilarity(srcNormName, t.NormName) * 50f;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestTarget = t.Name;
                }
            }

            if (string.IsNullOrEmpty(bestTarget) || bestScore < 80f) return null;

            LocalMatchTier tier =
                bestScore >= 250f ? LocalMatchTier.Exact :
                bestScore >= 180f ? LocalMatchTier.High :
                bestScore >= 120f ? LocalMatchTier.Good : LocalMatchTier.Possible;

            return new SmartSuggestion
            {
                TargetProperty = bestTarget,
                Confidence = bestScore,
                Tier = tier
            };
        }
        finally
        {
            if (converted == null && activeTargetMat != null)
                DestroyImmediate(activeTargetMat);
        }
    }

    void OnGUI()
    {
        if (cachedProjectShaders == null)
            RefreshShaderList();

        // One scroll view for the whole window, so nothing gets squeezed off the bottom.
        scroll = EditorGUILayout.BeginScrollView(scroll);
        DrawContents();
        EditorGUILayout.EndScrollView();
    }

    void DrawContents()
    {
        DrawTabs();
        if (showDebug)
        {
            DrawDebug();
            return;
        }
        if (tab == Tab.Avatars) DrawAvatarInputs();
        else DrawMaterialInputs();
        DrawConversionPanel();
        DrawWarnings();
        DrawSettingsPanel();

        bool ready = original && (converted || selectedTargetShader);
        if (Event.current.type == EventType.Layout)
        {
            if (ready) BuildRowsIfDirty();
            keywordIssues = FindKeywordIssues(converted);
        }

        if (showPreview && (WholeAvatar || target || SpherePreview)) DrawPreviews();
        DrawActionStrip();

        if (ready) DrawProperties();
        else EditorGUILayout.HelpBox(tab == Tab.Avatars
            ? "Drop in an avatar to see its materials, or two avatars to compare them."
            : "Drop in two materials to compare them.", MessageType.Info);
    }

    // Debug is a view over the current selection, so it does not swap materials.
    void DrawTabs()
    {
        int shown = showDebug ? 2 : (int)tab;
        int next = GUILayout.Toolbar(shown, new[] { "Compare Avatars", "Compare Materials", "Debug" }, GUILayout.Height(24));
        if (next == shown) return;

        showDebug = next == 2;
        if (showDebug) debugReport = null;
        if (!showDebug && next != (int)tab)
        {
            keptOriginal[(int)tab] = original;
            keptConverted[(int)tab] = converted;
            keptRenderer[(int)tab] = target;
            tab = (Tab)next;
            original = keptOriginal[(int)tab];
            converted = keptConverted[(int)tab];
            target = keptRenderer[(int)tab];

            EditorPrefs.SetInt("MatCompare.tab", (int)tab);
            overrides.Clear();
            hasCachedBounds = false;
            InvalidateRows();
        }
        Repaint();
        GUIUtility.ExitGUI();
    }

    static string Describe(Material m) => m && m.shader ? $"{m.name}  ({m.shader.name})" : "none";

    void DrawDebug()
    {
        EditorGUIUtility.labelWidth = 110;

        GUILayout.Label("Selected", EditorStyles.boldLabel);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUILayout.LabelField("From", tab == Tab.Avatars ? "Compare Avatars" : "Compare Materials");
            EditorGUILayout.LabelField("Original", Describe(original));
            EditorGUILayout.LabelField("Converted", Describe(converted));
        }

        GUILayout.Label("Material Export Settings", EditorStyles.boldLabel);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            DrawExportFolder();
        }

        GUILayout.Label("Tools", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
        {
            using (new EditorGUI.DisabledScope(!original && !converted))
                if (GUILayout.Button("Open Inspectors"))
                {
                    if (original) EditorUtility.OpenPropertyEditor(original);
                    if (converted) EditorUtility.OpenPropertyEditor(converted);
                }
            using (new EditorGUI.DisabledScope(!CanWrite(converted)))
                if (GUILayout.Button("Load Changes")) EditorApplication.delayCall += LoadChanges;
            if (GUILayout.Button("Reload Dictionary"))
            {
                LoadDictionary();
                debugReport = null;
            }
            if (GUILayout.Button("Refresh Shaders")) RefreshShaderList();
            if (GUILayout.Button("Build Dictionary")) EditorApplication.delayCall += BuildDictionary;
        }

        DrawDebugLogs();
        EditorGUIUtility.labelWidth = 0;
    }

    readonly Queue<(LogType type, string text)> debugMessages = new Queue<(LogType, string)>();
    readonly HashSet<string> expandedLogSections = new HashSet<string> { "Errors", "Issues", "Missing Namespace" };
    IssueReport debugReport;
    string debugExportStatus;
    string debugSettingsLog;
    List<(string title, string text)> debugSections;

    void CaptureDebugLog(string message, string stackTrace, LogType type)
    {
        const int retainedMessages = 200;
        if (debugMessages.Count == retainedMessages) debugMessages.Dequeue();
        string text = $"[{type}] {message}";
        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
            text += "\n" + stackTrace;
        debugMessages.Enqueue((type, text));
        if (showDebug) Repaint();
    }

    void DrawDebugLogs()
    {
        if (debugReport == null)
        {
            debugReport = BuildIssueReport();
            debugSettingsLog = original && original.shader ? FormatSettingsLog() : "";
        }
        if (Event.current.type == EventType.Layout || debugSections == null)
            debugSections = DebugLogSections(debugReport, debugSettingsLog);
        var sections = debugSections;
        GUILayout.Label("Current Logs", EditorStyles.boldLabel);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Refresh Logs"))
                    EditorApplication.delayCall += () => { debugReport = null; Repaint(); };
                if (GUILayout.Button("Copy All Logs"))
                    EditorGUIUtility.systemCopyBuffer = FormatDebugLogs(sections);
                if (GUILayout.Button("Export All Logs"))
                    EditorApplication.delayCall += ExportAllDebugLogs;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!(original && (converted || selectedTargetShader))))
                    if (GUILayout.Button("Export Bundle")) EditorApplication.delayCall += Export;
                using (new EditorGUI.DisabledScope(!(original || (tab == Tab.Avatars && pairs.Count > 0))))
                    if (GUILayout.Button("Export Issues")) EditorApplication.delayCall += ExportIssues;
            }
            EditorGUILayout.LabelField("Unity messages captured since Material Compare opened (latest 200).", EditorStyles.wordWrappedMiniLabel);
            if (!string.IsNullOrEmpty(debugExportStatus))
                EditorGUILayout.HelpBox(debugExportStatus, MessageType.Info);
            foreach (var section in sections)
            {
                bool expanded = expandedLogSections.Contains(section.title);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (EditorGUILayout.Foldout(expanded, section.title, true) != expanded)
                    {
                        if (expanded) expandedLogSections.Remove(section.title);
                        else expandedLogSections.Add(section.title);
                    }
                    using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(section.text)))
                        if (GUILayout.Button("Copy", GUILayout.Width(56)))
                            EditorGUIUtility.systemCopyBuffer = section.text;
                }
                if (expanded)
                {
                    if (string.IsNullOrEmpty(section.text))
                        EditorGUILayout.LabelField("No entries.", EditorStyles.miniLabel);
                    else
                    {
                        var style = EditorStyles.wordWrappedLabel;
                        float height = style.CalcHeight(new GUIContent(section.text), Mathf.Max(100, position.width - 45));
                        EditorGUILayout.SelectableLabel(section.text, style, GUILayout.Height(height + 4));
                    }
                }
            }
        }
    }

    List<(string title, string text)> DebugLogSections(IssueReport report, string settings)
    {
        var shader = converted && converted.shader ? converted.shader : selectedTargetShader;
        var errors = debugMessages.Where(entry => entry.type == LogType.Error || entry.type == LogType.Exception || entry.type == LogType.Assert)
            .Select(entry => entry.text).Concat(FindKeywordIssues(converted).Select(issue => issue.message));
        var issues = report.materialIssues.Where(entry => entry.issue != "OK")
            .Select(entry => $"[{entry.rendererName} slot {entry.slot}] {entry.sourceMaterial} → {entry.targetMaterial}: {entry.issue}")
            .Concat(report.propertyIssues.Where(entry => entry.status == nameof(Status.Differs))
                .Select(entry => $"{entry.sourceProperty} = {entry.sourceValue} → {entry.targetProperty} = {entry.targetValue}"))
            .Concat(warnings.Select(warning => $"{string.Join(", ", warning.materials.Where(material => material).Select(material => material.name))}: {warning.message}"));
        var gaps = report.propertyIssues.Where(entry => shader && entry.isActiveSource &&
                entry.status == nameof(Status.NoMatch) && shader.FindPropertyIndex(entry.targetProperty) < 0)
            .Select(entry => $"{entry.sourceNamespace} | {entry.sourceProperty} = {entry.sourceValue} → {entry.targetProperty}");
        return new List<(string title, string text)>
        {
            ("Logs", string.Join("\n", debugMessages.Where(entry => entry.type == LogType.Log || entry.type == LogType.Warning).Select(entry => entry.text))),
            ("Errors", string.Join("\n", errors)),
            ("Issues", string.Join("\n", issues)),
            ("Missing Namespace", string.Join("\n", gaps)),
            ("Material Settings", settings),
            ("Shader Keywords (Converted)", converted ? string.Join("\n", converted.shaderKeywords.OrderBy(keyword => keyword)) : "")
        };
    }

    static string FormatDebugLogs(IEnumerable<(string title, string text)> sections) =>
        string.Join("\n\n", sections.Select(section => $"=== {section.title} ===\n{(string.IsNullOrEmpty(section.text) ? "No entries." : section.text)}"));

    void ExportAllDebugLogs()
    {
        debugReport = BuildIssueReport();
        debugSettingsLog = original && original.shader ? FormatSettingsLog() : "";
        var folder = IssueLogFolder();
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "all_logs.txt"), FormatDebugLogs(DebugLogSections(debugReport, debugSettingsLog)));
        WriteIssueLogs(folder, debugReport);
        if (!string.IsNullOrEmpty(debugSettingsLog))
            File.WriteAllText(Path.Combine(folder, "settings.txt"), debugSettingsLog);
        debugExportStatus = $"Logs exported to {folder}.";
        Repaint();
    }

    void DrawAvatarInputs()
    {
        EditorGUIUtility.labelWidth = 110;
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUI.BeginChangeCheck();
            sourceAvatar = (GameObject)EditorGUILayout.ObjectField("Source Avatar", sourceAvatar, typeof(GameObject), true);
            targetAvatar = (GameObject)EditorGUILayout.ObjectField("Target Avatar", targetAvatar, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
                EditorApplication.delayCall += () =>
                {
                    original = converted = null;
                    target = null;
                    InvalidateRows();
                    BuildPairs();
                    Select(0);
                    Repaint();
                };

            if (MainAvatar)
            {
                if (pairs.Count > 0)
                {
                    var names = pairs.Select((x, i) =>
                    {
                        var dst = OnTarget(x);
                        if (!dst) dst = x.to;
                        var dstLabel = dst && dst != x.from ? dst.name : "not converted";
                        return $"{i + 1}. {x.renderer.name} [{x.slot}]: {(x.from ? x.from.name : "missing")} -> {dstLabel}";
                    }).ToArray();
                    EditorGUI.BeginChangeCheck();
                    int choice = EditorGUILayout.Popup("Material Slot", selected, names);
                    if (EditorGUI.EndChangeCheck())
                        EditorApplication.delayCall += () => { Select(choice); Repaint(); };

                    EditorGUI.BeginChangeCheck();
                    converted = (Material)EditorGUILayout.ObjectField("Converted Mat", converted, typeof(Material), false);
                    if (EditorGUI.EndChangeCheck()) InvalidateRows();
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Rescan", EditorStyles.miniButton, GUILayout.Width(64)))
                        EditorApplication.delayCall += () => { BuildPairs(); Select(0); Repaint(); };
                }
            }
        }
        EditorGUIUtility.labelWidth = 0;
    }

    void DrawMaterialInputs()
    {
        EditorGUIUtility.labelWidth = 110;
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUI.BeginChangeCheck();
            original = (Material)EditorGUILayout.ObjectField("Original Mat", original, typeof(Material), false);
            converted = (Material)EditorGUILayout.ObjectField("Converted Mat", converted, typeof(Material), false);
            if (EditorGUI.EndChangeCheck())
            {
                overrides.Clear();
                hasCachedBounds = false;
                InvalidateRows();
            }
            DrawMeshPicker();
        }
        EditorGUIUtility.labelWidth = 0;
    }

    // Objects in the open scene that wear either of the compared materials.
    void FindMeshUsers()
    {
        if (meshUsers != null && meshUsersOriginal == original && meshUsersConverted == converted) return;
        meshUsersOriginal = original;
        meshUsersConverted = converted;
        meshUsers = Resources.FindObjectsOfTypeAll<Renderer>()
            .Where(r => !EditorUtility.IsPersistent(r) && r.gameObject.scene.IsValid() &&
                        (r.gameObject.hideFlags & HideFlags.HideAndDontSave) == 0 &&
                        r.sharedMaterials.Any(m => m && (m == original || m == converted)))
            .OrderBy(r => r.name)
            .ToList();
    }

    void OnHierarchyChange()
    {
        meshUsers = null;
        Repaint();
    }

    void UseMesh(Renderer renderer, Mesh mesh)
    {
        target = renderer;
        previewMesh = mesh;
        hasCachedBounds = false;
    }

    void DrawMeshPicker()
    {
        EditorGUI.BeginChangeCheck();
        meshView = EditorGUILayout.Toggle("Mesh View", meshView);
        bool switched = EditorGUI.EndChangeCheck();
        if (switched)
        {
            SetPrefBool("meshView", meshView);
            hasCachedBounds = false;
            if (meshView && !target && !previewMesh)
            {
                FindMeshUsers();
                if (meshUsers.Count > 0) UseMesh(meshUsers[0], null);
            }
            // Redraw from the start, since the controls below just changed.
            Repaint();
            GUIUtility.ExitGUI();
        }
        if (!meshView) return;

        if (Event.current.type == EventType.Layout || meshUsers == null) FindMeshUsers();

        if (meshUsers.Count > 0)
        {
            var names = meshUsers.Select((r, i) => r ? $"{i + 1}. {r.transform.root.name} - {r.name}" : "missing").ToArray();
            EditorGUI.BeginChangeCheck();
            int pick = EditorGUILayout.Popup("Used On", meshUsers.IndexOf(target), names);
            if (EditorGUI.EndChangeCheck()) UseMesh(meshUsers[pick], null);
        }

        EditorGUI.BeginChangeCheck();
        var renderer = (Renderer)EditorGUILayout.ObjectField("Scene Object", target, typeof(Renderer), true);
        if (EditorGUI.EndChangeCheck()) UseMesh(renderer, null);

        EditorGUI.BeginChangeCheck();
        var mesh = (Mesh)EditorGUILayout.ObjectField("Or Mesh Asset", previewMesh, typeof(Mesh), false);
        if (EditorGUI.EndChangeCheck()) UseMesh(null, mesh);

        if (!target && !previewMesh)
            EditorGUILayout.LabelField("Pick a mesh. The sphere is shown until then.", EditorStyles.miniLabel);
    }

    void DrawConversionPanel()
    {
        EditorGUI.BeginChangeCheck();
        openShaderFoldout = EditorGUILayout.Foldout(openShaderFoldout, "Conversion", true, EditorStyles.foldoutHeader);
        if (EditorGUI.EndChangeCheck())
            SetPrefBool("fold.shader", openShaderFoldout);
        if (!openShaderFoldout) return;

        EditorGUIUtility.labelWidth = 110;
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            DrawShaderPicker();

            using (new EditorGUI.DisabledScope(!CanCopyAndExport()))
                if (GUILayout.Button("Copy & Export Mats"))
                    EditorApplication.delayCall += CopyAndExportMaterials;
            using (new EditorGUI.DisabledScope(!sourceAvatar || targetAvatar))
                if (GUILayout.Button("Create Test Avatar"))
                    EditorApplication.delayCall += MakeCopy;
            using (new EditorGUI.DisabledScope(!sourceAvatar))
                if (GUILayout.Button(sourceAvatar ? "Apply to Test Avatar" : "Apply to Test Avatar (set a Source Avatar first)"))
                    EditorApplication.delayCall += ApplyToTestAvatar;
        }
        EditorGUIUtility.labelWidth = 0;
    }

    void DrawExportFolder()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginChangeCheck();
            exportFolderAssetPath = EditorGUILayout.TextField("Export Folder", exportFolderAssetPath);
            if (EditorGUI.EndChangeCheck())
            {
                exportFolderAssetPath = NormalizeAssetFolder(exportFolderAssetPath);
                EditorPrefs.SetString("MatCompare.exportFolder", exportFolderAssetPath);
            }

            if (GUILayout.Button("Browse", EditorStyles.miniButton, GUILayout.Width(58)))
            {
                string picked = EditorUtility.OpenFolderPanel("Select Export Folder Inside Assets", "Assets", "");
                if (!string.IsNullOrEmpty(picked))
                {
                    string dataPath = Application.dataPath.Replace('\\', '/');
                    string normPicked = picked.Replace('\\', '/');
                    if (normPicked.StartsWith(dataPath, StringComparison.OrdinalIgnoreCase))
                    {
                        exportFolderAssetPath = "Assets" + normPicked.Substring(dataPath.Length);
                        EditorPrefs.SetString("MatCompare.exportFolder", exportFolderAssetPath);
                    }
                    else
                    {
                        EditorUtility.DisplayDialog("Export Folder", "Pick a folder inside this Unity project's Assets directory.", "OK");
                    }
                }
            }
        }
    }

    void DrawShaderPicker()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginChangeCheck();
            var pickedObj = (Shader)EditorGUILayout.ObjectField("Target Shader", selectedTargetShader, typeof(Shader), false);
            if (EditorGUI.EndChangeCheck())
                SetTargetShader(pickedObj);

            if (GUILayout.Button("Select Shader...", EditorStyles.miniButton, GUILayout.Width(96)))
            {
                ShowShaderSelectionMenu();
            }

            var hibikiShader = FindHibikiToonShader();
            using (new EditorGUI.DisabledScope(hibikiShader == null || selectedTargetShader == hibikiShader))
            {
                if (GUILayout.Button("Hibiki", EditorStyles.miniButton, GUILayout.Width(48)))
                    SetTargetShader(hibikiShader);
            }
        }
    }

    void ShowShaderSelectionMenu()
    {
        RefreshShaderList();
        var rect = GUILayoutUtility.GetLastRect();
        if (rect.width <= 1f || rect.height <= 1f)
            rect = new Rect(Event.current.mousePosition.x, Event.current.mousePosition.y, 260, 20);
        PopupWindow.Show(rect, new ShaderPickerPopup(this, cachedProjectShaders, selectedTargetShader, SetTargetShader));
    }

    sealed class ShaderPickerPopup : PopupWindowContent
    {
        sealed class ShaderNode
        {
            public string Name;
            public string FullPath;
            public Shader ShaderAsset;
            public readonly Dictionary<string, ShaderNode> Children = new Dictionary<string, ShaderNode>(StringComparer.OrdinalIgnoreCase);
        }

        readonly MaterialCompareWindow _owner;
        readonly List<Shader> _shaders;
        readonly Shader _current;
        readonly Action<Shader> _onPicked;
        readonly ShaderNode _root = new ShaderNode { Name = "Shaders", FullPath = "" };
        readonly HashSet<string> _expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string _query = "";
        Vector2 _scroll;
        GUIStyle _rowStyle;
        GUIStyle _selectedRowStyle;
        GUIStyle _folderStyle;

        public ShaderPickerPopup(MaterialCompareWindow owner, List<Shader> shaders, Shader current, Action<Shader> onPicked)
        {
            _owner = owner;
            _shaders = shaders ?? new List<Shader>();
            _current = current;
            _onPicked = onPicked;
            BuildTree();
        }

        public override Vector2 GetWindowSize() => new Vector2(360f, 440f);

        void EnsureStyles()
        {
            if (_rowStyle == null)
            {
                _rowStyle = new GUIStyle(EditorStyles.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fixedHeight = 20,
                    padding = new RectOffset(6, 6, 1, 1),
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }
            if (_selectedRowStyle == null)
            {
                _selectedRowStyle = new GUIStyle(_rowStyle)
                {
                    fontStyle = FontStyle.Bold
                };
            }
            if (_folderStyle == null)
            {
                _folderStyle = new GUIStyle(_rowStyle)
                {
                    fontStyle = FontStyle.Normal
                };
            }
        }

        void BuildTree()
        {
            _root.Children.Clear();
            foreach (var s in _shaders)
            {
                if (!s || string.IsNullOrEmpty(s.name)) continue;
                var parts = s.name.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                var node = _root;
                string acc = "";
                for (int i = 0; i < parts.Length; i++)
                {
                    string part = parts[i];
                    acc = string.IsNullOrEmpty(acc) ? part : acc + "/" + part;
                    if (!node.Children.TryGetValue(part, out var next))
                    {
                        next = new ShaderNode { Name = part, FullPath = acc };
                        node.Children[part] = next;
                    }
                    if (i == parts.Length - 1)
                        next.ShaderAsset = s;
                    node = next;
                }
            }
        }

        public override void OnGUI(Rect rect)
        {
            EnsureStyles();

            GUILayout.Space(5);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(6);
                _query = EditorGUILayout.TextField(_query, EditorStyles.toolbarSearchField);
                if (!string.IsNullOrEmpty(_query) && GUILayout.Button("Clear", EditorStyles.miniButton, GUILayout.Width(42)))
                {
                    _query = "";
                    GUI.FocusControl(null);
                }
                GUILayout.Space(6);
            }

            GUILayout.Space(3);
            var titleRect = GUILayoutUtility.GetRect(1, 22, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(titleRect, new Color(0.16f, 0.17f, 0.19f, 1f));
            GUI.Label(new Rect(titleRect.x + 8, titleRect.y + 3, titleRect.width - 16, 16), "Shaders", EditorStyles.boldLabel);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            string q = (_query ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                var matches = _shaders
                    .Where(s => s != null && s.name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(s => s.name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var sh in matches)
                {
                    DrawShaderLeafRow(sh, sh.name, 0);
                }

                if (matches.Count == 0)
                    EditorGUILayout.LabelField("  No matching shaders", EditorStyles.miniLabel);
            }
            else
            {
                DrawNode(_root, 0);
            }

            EditorGUILayout.EndScrollView();
        }

        void DrawNode(ShaderNode node, int depth)
        {
            var orderedDirs = node.Children.Values
                .Where(c => c.Children.Count > 0)
                .OrderByDescending(c => c.Name.StartsWith("!") || c.Name.IndexOf("Hibiki", StringComparison.OrdinalIgnoreCase) >= 0)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);

            var orderedLeaves = node.Children.Values
                .Where(c => c.Children.Count == 0 && c.ShaderAsset != null)
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var dir in orderedDirs)
            {
                bool open = _expanded.Contains(dir.FullPath);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(depth * 14f + 4f);
                    string arrow = open ? "▾ " : "▸ ";
                    if (GUILayout.Button(arrow + dir.Name, _folderStyle, GUILayout.ExpandWidth(true)))
                    {
                        if (open) _expanded.Remove(dir.FullPath);
                        else _expanded.Add(dir.FullPath);
                    }
                    if (dir.ShaderAsset != null && GUILayout.Button("Use", EditorStyles.miniButton, GUILayout.Width(36)))
                    {
                        Pick(dir.ShaderAsset);
                    }
                }
                if (open)
                    DrawNode(dir, depth + 1);
            }

            foreach (var leaf in orderedLeaves)
            {
                DrawShaderLeafRow(leaf.ShaderAsset, leaf.Name, depth);
            }
        }

        void DrawShaderLeafRow(Shader shaderAsset, string displayText, int depth)
        {
            bool isSelected = _current == shaderAsset;
            var rowRect = GUILayoutUtility.GetRect(1, 20, GUILayout.ExpandWidth(true));
            if (isSelected)
                EditorGUI.DrawRect(rowRect, new Color(0.22f, 0.44f, 0.72f, 0.55f));
            else if (rowRect.Contains(Event.current.mousePosition))
                EditorGUI.DrawRect(rowRect, new Color(1f, 1f, 1f, 0.06f));

            float indent = depth * 14f + 18f;
            var clickRect = new Rect(rowRect.x + indent, rowRect.y, Mathf.Max(20f, rowRect.width - indent - 6f), rowRect.height);
            if (GUI.Button(clickRect, displayText, isSelected ? _selectedRowStyle : _rowStyle))
            {
                Pick(shaderAsset);
            }
        }

        void Pick(Shader sh)
        {
            if (sh == null) return;
            _onPicked?.Invoke(sh);
            _owner?.Repaint();
            editorWindow.Close();
        }
    }
    static Shader FindHibikiToonShader()
    {
        return Shader.Find("!Hibiki/Toon")
            ?? Shader.Find("!Hibiki/Toon")
            ?? Shader.Find("Hibiki/Toon")
            ?? FindHibikiToonShader();
    }

    void SetTargetShader(Shader nextShader)
    {
        selectedTargetShader = nextShader;
        if (selectedTargetShader)
            EditorPrefs.SetString("MatCompare.targetShader", selectedTargetShader.name);
        InvalidateRows();
    }

    static string NormalizeAssetFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Assets/ShaderCompare/ExportedMaterials";
        string p = path.Trim().Replace('\\', '/').TrimEnd('/');
        if (!p.StartsWith("Assets", StringComparison.OrdinalIgnoreCase))
            p = "Assets/" + p.TrimStart('/');
        return p;
    }

    void DrawSettingsPanel()
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUI.BeginChangeCheck();
            openSettingsFoldout = EditorGUILayout.Foldout(
                openSettingsFoldout,
                $"View & Filters  |  Differs: {counts[(int)Status.Differs]}  NoMatch: {counts[(int)Status.NoMatch]}  Matched: {counts[(int)Status.Matched]}  Shown: {rows.Count}",
                true);
            if (EditorGUI.EndChangeCheck())
                SetPrefBool("fold.settings", openSettingsFoldout);

            if (!openSettingsFoldout) return;

            using (new EditorGUILayout.HorizontalScope())
            {
                DrawQuickToggle("Hide Matched", ref hideMatched, "hideMatched");
                DrawQuickToggle("Hide Off", ref hideUnused, "hideUnused");
                DrawQuickToggle("Hide Defaults", ref hideDefaults, "hideDefaults");
                DrawQuickToggle("Hide NoMatch", ref hideNoMatch, "hideNoMatch");
                DrawQuickToggle("Smart Match", ref useSmartFallback, "useSmartFallback");
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                DrawQuickToggle("Preview", ref showPreview, "showPreview");
                DrawQuickToggle("Names", ref showNames, "showNames");
                DrawQuickToggle("Scene Light", ref sceneLighting, "sceneLighting");

                GUILayout.Label("Preview Height", EditorStyles.miniLabel, GUILayout.Width(82));
                float nextHeight = GUILayout.HorizontalSlider(previewHeight, 120, 560, GUILayout.MinWidth(80));
                if (Mathf.Abs(nextHeight - previewHeight) > 0.01f)
                {
                    previewHeight = nextHeight;
                    EditorPrefs.SetFloat("MatCompare.previewHeight", previewHeight);
                }
                GUILayout.Label($"{Mathf.RoundToInt(previewHeight)}px", EditorStyles.miniLabel, GUILayout.Width(38));
            }
        }
    }

    void DrawQuickToggle(string label, ref bool state, string prefKey)
    {
        EditorGUI.BeginChangeCheck();
        bool next = GUILayout.Toggle(state, label, EditorStyles.miniButton);
        if (EditorGUI.EndChangeCheck())
        {
            state = next;
            SetPrefBool(prefKey, state);
            InvalidateRows();
        }
    }

    void DrawActionStrip()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            EditorGUI.BeginChangeCheck();
            search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField, GUILayout.MinWidth(110));
            if (EditorGUI.EndChangeCheck()) InvalidateRows();
        }
    }

    bool CanCopyAndExport()
    {
        if (selectedTargetShader == null) return false;
        if (original != null) return true;
        return tab == Tab.Avatars && sourceAvatar != null && pairs.Count > 0;
    }

    static void EnsureAssetFolderExists(string assetFolder)
    {
        string norm = NormalizeAssetFolder(assetFolder);
        if (AssetDatabase.IsValidFolder(norm)) return;
        string[] parts = norm.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
                AssetDatabase.CreateFolder(current, parts[i]);
            current = next;
        }
    }

    void CopyAndExportMaterials()
    {
        if (selectedTargetShader == null)
        {
            EditorUtility.DisplayDialog("Copy & Export Materials", "Pick a Target Shader first.", "OK");
            return;
        }

        List<Material> sourcesToConvert = new List<Material>();
        if (tab == Tab.Avatars && sourceAvatar != null && pairs.Count > 0)
        {
            var seen = new HashSet<Material>();
            foreach (var p in pairs)
            {
                if (p.from != null && seen.Add(p.from))
                    sourcesToConvert.Add(p.from);
            }
        }
        else if (original != null)
        {
            sourcesToConvert.Add(original);
        }

        if (sourcesToConvert.Count == 0)
        {
            EditorUtility.DisplayDialog("Copy & Export Materials", "No source material found to copy.", "OK");
            return;
        }

        string safeShaderSlug = string.Concat(selectedTargetShader.name.Select(c => char.IsLetterOrDigit(c) ? c : '_')).Trim('_');
        if (string.IsNullOrEmpty(safeShaderSlug)) safeShaderSlug = "TargetShader";
        string targetFolder = NormalizeAssetFolder(exportFolderAssetPath) + "/" + safeShaderSlug;
        EnsureAssetFolderExists(targetFolder);

        var records = new List<ExportedMatRecord>();
        Material createdForOriginal = null;
        warnings.Clear();
        bakeCache.Clear();

        foreach (var srcMat in sourcesToConvert)
        {
            if (!srcMat || !srcMat.shader) continue;
            string destAssetPath = AssetDatabase.GenerateUniqueAssetPath($"{targetFolder}/{srcMat.name}_{safeShaderSlug}.mat");

            var newMat = new Material(selectedTargetShader)
            {
                name = Path.GetFileNameWithoutExtension(destAssetPath)
            };

            var movedList = new List<string>();
            var withheldList = new List<string>();

            var srcShader = srcMat.shader;
            // Target property -> source property that fills it.
            var chosen = new Dictionary<string, string>();
            var clashes = new List<string>();
            int propCount = srcShader.GetPropertyCount();
            for (int i = 0; i < propCount; i++)
            {
                string srcProp = srcShader.GetPropertyName(i);
                var propType = srcShader.GetPropertyType(i);
                if (IsEditorMarker(srcProp) || Skipped(srcMat, srcProp)) continue;
                string mapped = ResolveTargetPropertyForShader(srcProp, propType, newMat);

                if (string.IsNullOrEmpty(mapped) || !Has(newMat, mapped))
                {
                    if (!IsDefaultOnMaterial(srcMat, srcProp))
                        withheldList.Add($"{srcProp} -> <unmapped>");
                    continue;
                }

                bool isTex = propType == ShaderPropertyType.Texture;
                bool hasExplicit = HasExplicitMap(srcProp);
                bool protectedTarget = ProtectedTargets.Contains(mapped, StringComparer.OrdinalIgnoreCase);

                if (isTex && protectedTarget && !hasExplicit && !string.Equals(srcProp, mapped, StringComparison.OrdinalIgnoreCase))
                {
                    withheldList.Add($"{srcProp} -> {mapped} (protected texture guard)");
                    continue;
                }

                if (!IsSaturationTransfer(srcProp, mapped) && Group(propType) != Group(TypeOf(newMat, mapped)))
                {
                    withheldList.Add($"{srcProp} -> {mapped} (type mismatch)");
                    continue;
                }

                // When two source settings aim at one target, a changed one beats a default.
                if (!chosen.TryGetValue(mapped, out var rival)) chosen[mapped] = srcProp;
                else if (!IsDefaultOnMaterial(srcMat, srcProp))
                {
                    if (IsDefaultOnMaterial(srcMat, rival)) chosen[mapped] = srcProp;
                    else if (!Same(Read(srcMat, rival), Read(srcMat, srcProp)))
                        clashes.Add($"{rival} and {srcProp} both set {mapped}. {rival} was used.|{mapped}");
                }
            }

            var textures = new List<KeyValuePair<string, string>>();
            foreach (var pair in chosen)
            {
                string mapped = pair.Key, srcProp = pair.Value;
                bool isTex = TypeOf(srcMat, srcProp) == ShaderPropertyType.Texture;
                if (CopyValue(srcMat, srcProp, newMat, mapped))
                {
                    if (isTex)
                    {
                        newMat.SetTextureScale(mapped, srcMat.GetTextureScale(srcProp));
                        newMat.SetTextureOffset(mapped, srcMat.GetTextureOffset(srcProp));
                        if (srcMat.GetTexture(srcProp)) textures.Add(new KeyValuePair<string, string>(srcProp, mapped));
                    }
                    movedList.Add($"{srcProp} -> {mapped}");
                }
                else
                {
                    withheldList.Add($"{srcProp} -> {mapped} (write skipped)");
                }
            }

            foreach (var feature in Features) TurnOn(srcMat, newMat, feature);
            AssetDatabase.CreateAsset(newMat, destAssetPath);
            foreach (var clash in clashes) Warn(newMat, clash.Split('|')[0]);
            EditorUtility.DisplayProgressBar("Converting", srcMat.name, (float)records.Count / sourcesToConvert.Count);
            try
            {
                ConvertMasks(srcMat, newMat, textures, targetFolder);
                ConvertPoiyomiLayers(srcMat, newMat, message => Warn(newMat, message));
                ConvertRamp(srcMat, newMat);
                ConvertMatcapBlend(srcMat, newMat, 1);
                ConvertMatcapBlend(srcMat, newMat, 2);
                ConvertRenderMode(srcMat, newMat);
                SyncAllToggles(newMat);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Warn(newMat, "Conversion stopped partway: " + e.Message);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            EditorUtility.SetDirty(newMat);
            if (srcMat == original) createdForOriginal = newMat;

            records.Add(new ExportedMatRecord
            {
                sourceMaterial = srcMat.name,
                sourceGuid = SourceId(srcMat),
                sourceShader = srcShader.name,
                exportedMaterialPath = destAssetPath,
                targetShader = selectedTargetShader.name,
                movedSafeCount = movedList.Count,
                withheldOrDeferredCount = withheldList.Count,
                movedSafeProperties = movedList.ToArray(),
                withheldOrDeferredProperties = withheldList.ToArray()
            });
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        var saved = records.Concat(ReadManifest(targetFolder).Where(old => !records.Any(r => r.sourceGuid == old.sourceGuid))).ToArray();

        var manifest = new ConversionExportManifest
        {
            exportedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            exportFolder = targetFolder,
            targetShader = selectedTargetShader.name,
            copiedMaterialCount = records.Count,
            materials = saved
        };

        string fullManifestPath = Path.Combine(Directory.GetCurrentDirectory(), targetFolder.Replace('/', Path.DirectorySeparatorChar), "conversion_manifest.json");
        File.WriteAllText(fullManifestPath, JsonUtility.ToJson(manifest, true), new UTF8Encoding(false));

        if (createdForOriginal != null)
        {
            converted = createdForOriginal;
            InvalidateRows();
        }

        EditorUtility.DisplayDialog(
            "Copy & Export Materials",
            $"Copied {records.Count} material(s) to:\n{targetFolder}\n\nTarget Shader: {selectedTargetShader.name}" +
            (warnings.Count > 0 ? $"\n\n{warnings.Count} item(s) need your input. See the list in the window." : ""),
            "OK");
    }

    string ResolveTargetPropertyForShader(string srcProp, ShaderPropertyType propType, Material targetMat)
    {
        if (overrides.TryGetValue(srcProp, out var ov) && !string.IsNullOrWhiteSpace(ov))
            return ov.Trim();
        string saturation = IsHibiki(targetMat) ? "_ColorSaturation"
            : targetMat.shader.name.IndexOf("lilToon", StringComparison.OrdinalIgnoreCase) >= 0 ? "_MainTexHSVG"
            : targetMat.shader.name.IndexOf("Poiyomi", StringComparison.OrdinalIgnoreCase) >= 0 ? "_Saturation" : "";
        if (IsSaturationTransfer(srcProp, saturation) && Has(targetMat, saturation)) return saturation;
        var mapped = Mapped(srcProp, targetMat.shader);
        if (mapped != null)
            return mapped;
        if (Has(targetMat, srcProp))
            return srcProp;
        if (useSmartFallback && propType != ShaderPropertyType.Texture)
        {
            var smart = FindSmartSuggestion(srcProp, srcProp, propType);
            if (smart != null && smart.TargetProperty != "_ColorSaturation" && smart.TargetProperty != "_ColorContrast" && Has(targetMat, smart.TargetProperty))
                return smart.TargetProperty;
        }
        return "";
    }

    static bool IsDefaultOnMaterial(Material mat, string propName)
    {
        if (!mat || !mat.shader || !Has(mat, propName)) return true;
        var defMat = new Material(mat.shader) { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            return Read(mat, propName) == Read(defMat, propName);
        }
        finally
        {
            DestroyImmediate(defMat);
        }
    }

    static bool IsHibiki(Material m) => m && IsHibikiShader(m.shader);

    static bool IsHibikiShader(Shader shader) => shader &&
        shader.name.TrimStart('!').StartsWith("Hibiki/", StringComparison.OrdinalIgnoreCase);

    bool IsTargetMaterial(Material m) => m && m.shader && (IsHibiki(m) || m.shader == selectedTargetShader);

    // The only materials this window may change: converted ones, never a source material.
    bool CanWrite(Material m) => IsTargetMaterial(m) && m != original && !pairs.Any(p => p.from == m);

    Material FindHibiki(Material from)
    {
        if (!from) return null;
        var folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(from));
        Material fallback = null;
        foreach (var guid in AssetDatabase.FindAssets($"{from.name} t:Material"))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == from || !IsTargetMaterial(m)) continue;
            if (m.name != from.name && m.name != from.name + "_Toon" && !m.name.StartsWith(from.name + "_Hibiki")) continue;
            if (!string.IsNullOrEmpty(folder) && Path.GetDirectoryName(path) == folder) return m;
            if (fallback == null) fallback = m;
        }
        return fallback;
    }

    Renderer Counterpart(Renderer source)
    {
        if (!sourceAvatar || !targetAvatar || !source) return null;
        var path = AnimationUtility.CalculateTransformPath(source.transform, sourceAvatar.transform);
        var found = path.Length == 0 ? targetAvatar.transform : targetAvatar.transform.Find(path);
        var renderer = found ? found.GetComponent<Renderer>() : null;
        if (renderer) return renderer;
        return targetAvatar.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name == source.name);
    }

    Material OnTarget(Pair pair)
    {
        var renderer = pair.targetRenderer ? pair.targetRenderer : Counterpart(pair.renderer);
        if (!renderer) return null;
        var materials = renderer.sharedMaterials;
        return pair.slot < materials.Length ? materials[pair.slot] : null;
    }

    void BuildPairs()
    {
        pairs = new List<Pair>();
        selected = -1;
        hasCachedBounds = false;
        if (!MainAvatar) return;
        var seen = new HashSet<string>();
        foreach (var renderer in MainAvatar.GetComponentsInChildren<Renderer>(true))
        {
            var counterpart = Counterpart(renderer);
            var srcMats = renderer.sharedMaterials;
            var dstMats = counterpart ? counterpart.sharedMaterials : Array.Empty<Material>();
            for (int i = 0; i < srcMats.Length; i++)
            {
                var srcMat = srcMats[i];
                if (!srcMat) continue;
                var dstMat = i < dstMats.Length ? dstMats[i] : null;
                var key = $"{renderer.name}|{i}|{(srcMat ? srcMat.GetInstanceID() : 0)}|{(dstMat ? dstMat.GetInstanceID() : 0)}";
                if (seen.Add(key))
                {
                    pairs.Add(new Pair
                    {
                        from = srcMat,
                        to = dstMat,
                        renderer = renderer,
                        targetRenderer = counterpart,
                        slot = i
                    });
                }
            }
        }
    }

    void Select(int index)
    {
        if (index < 0 || index >= pairs.Count) return;
        selected = index;
        var pair = pairs[index];
        original = pair.from;
        target = pair.renderer;
        var current = OnTarget(pair);
        converted = CanWrite(current) ? current : CanWrite(pair.to) ? pair.to : FindHibiki(pair.from);
        if (!CanWrite(converted)) converted = null;
        if (selectedTargetShader == null && converted && converted.shader)
            selectedTargetShader = converted.shader;
        overrides.Clear();
        hasCachedBounds = false;
        InvalidateRows();
    }

    void MakeCopy()
    {
        if (!sourceAvatar) return;
        targetAvatar = Instantiate(sourceAvatar, sourceAvatar.transform.parent);
        targetAvatar.name = sourceAvatar.name + " (Hibiki test)";
        targetAvatar.transform.position += Vector3.right * 1.5f;
        Undo.RegisterCreatedObjectUndo(targetAvatar, "Create test avatar");
        hasCachedBounds = false;
        Repaint();
    }

    GameObject MainAvatar => sourceAvatar ? sourceAvatar : targetAvatar;
    bool TwoAvatars => sourceAvatar && targetAvatar && sourceAvatar != targetAvatar;
    bool WholeAvatar => tab == Tab.Avatars && wholeAvatar && MainAvatar;
    // Material view without a scene object: draws a mesh asset, or the sphere.
    bool SpherePreview => tab == Tab.Materials && original && !(meshView && target);
    Mesh PlainMesh => meshView && previewMesh ? previewMesh : Sphere;
    static Mesh Sphere => Resources.GetBuiltinResource<Mesh>("New-Sphere.fbx");

    // A second preview only when there is a second thing to show.
    bool TwoPreviews =>
        tab == Tab.Avatars && TwoAvatars ? WholeAvatar || converted
        : (tab == Tab.Materials || !MainAvatar) && converted && converted != original;

    Mesh MeshOf(Renderer renderer)
    {
        if (renderer is SkinnedMeshRenderer skinned)
        {
            if (!skinned.sharedMesh) return null;
            if (!baked.TryGetValue(renderer, out var mesh) || !mesh)
            {
                baked[renderer] = mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                skinned.BakeMesh(mesh, true);
            }
            return mesh;
        }
        var filter = renderer.GetComponent<MeshFilter>();
        return filter ? filter.sharedMesh : null;
    }

    static Transform RootOf(GameObject avatar, Renderer single) => avatar ? avatar.transform : single.transform.root;

    Bounds Frame()
    {
        if (SpherePreview) return PlainMesh.bounds;
        if (hasCachedBounds) return cachedBounds;
        var list = WholeAvatar
            ? MainAvatar.GetComponentsInChildren<Renderer>().Where(r => r.enabled).ToArray()
            : new[] { target };
        var root = RootOf(WholeAvatar ? MainAvatar : null, target);
        var toRoot = Matrix4x4.TRS(root.position, root.rotation, Vector3.one).inverse;
        var bounds = new Bounds();
        for (int i = 0; i < list.Length; i++)
        {
            var b = new Bounds(toRoot.MultiplyPoint3x4(list[i].bounds.center), list[i].bounds.size);
            if (i == 0) bounds = b; else bounds.Encapsulate(b);
        }
        cachedBounds = bounds;
        hasCachedBounds = true;
        return cachedBounds;
    }

    void DrawPreviews()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            if (tab == Tab.Avatars && MainAvatar && target)
            {
                EditorGUI.BeginChangeCheck();
                wholeAvatar = GUILayout.Toggle(wholeAvatar, "Whole Avatar", EditorStyles.miniButton, GUILayout.Width(96));
                if (EditorGUI.EndChangeCheck()) hasCachedBounds = false;
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label("Drag: Orbit/Pan  |  Scroll: Zoom", EditorStyles.miniLabel);
        }

        var area = GUILayoutUtility.GetRect(100, previewHeight, GUILayout.ExpandWidth(true));
        if (!target && !WholeAvatar && !SpherePreview) return;

        var e = Event.current;
        if (area.Contains(e.mousePosition))
        {
            if (e.type == EventType.MouseDrag)
            {
                if (e.button == 0) orbit += e.delta * 0.5f;
                else pan += new Vector2(e.delta.x, -e.delta.y) * 0.003f * zoom;
                e.Use(); Repaint();
            }
            if (e.type == EventType.ScrollWheel)
            {
                zoom = Mathf.Clamp(zoom * (1 + e.delta.y * 0.03f), 0.05f, 3f);
                e.Use(); Repaint();
            }
        }
        if (e.type != EventType.Repaint) return;

        bool two = TwoPreviews;
        float paneW = Mathf.Max(1f, two ? area.width / 2f - 2f : area.width);
        var left = new Rect(area.x, area.y, paneW, area.height);
        var right = new Rect(left.xMax + 4f, area.y, paneW, area.height);
        var leftName = WholeAvatar ? MainAvatar.name : "Original";
        Draw(left, false);
        GUI.Label(new Rect(left.x + 6, left.y + 4, 260, 20), leftName, EditorStyles.whiteBoldLabel);
        if (!two) return;
        Draw(right, true);
        GUI.Label(new Rect(right.x + 6, right.y + 4, 260, 20), WholeAvatar ? targetAvatar.name : "Converted", EditorStyles.whiteBoldLabel);
    }

    void Draw(Rect rect, bool useConverted)
    {
        if (preview == null) preview = new PreviewRenderUtility();
        var bounds = Frame();
        Setup(bounds);
        preview.BeginPreview(rect, GUIStyle.none);
        Submit(bounds, useConverted);
        preview.camera.Render();
        GUI.DrawTexture(rect, preview.EndPreview(), ScaleMode.StretchToFill, false);
    }

    void Setup(Bounds bounds)
    {
        if (preview == null) preview = new PreviewRenderUtility();
        float size = Mathf.Max(bounds.extents.magnitude, 0.01f);
        var cam = preview.camera;
        cam.fieldOfView = 30;
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = 1000;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.18f, 0.19f, 0.22f);
        cam.transform.position = new Vector3(-pan.x * size, -pan.y * size, -size * 4 * zoom);
        cam.transform.rotation = Quaternion.identity;
        if (sceneLighting)
        {
            preview.lights[0].intensity = 1f;
            preview.lights[0].transform.rotation = Quaternion.Euler(40, -30, 0);
            preview.lights[1].intensity = 0f;
            preview.ambientColor = new Color(0.3f, 0.3f, 0.3f);
        }
        else
        {
            preview.lights[0].intensity = 0f;
            preview.lights[1].intensity = 0f;
            preview.ambientColor = Color.white;
        }
    }

    void Submit(Bounds bounds, bool useConverted)
    {
        var turn = Quaternion.Euler(-orbit.y, -orbit.x + 180, 0);
        if (SpherePreview)
        {
            var shown = useConverted ? converted : original;
            var spin = Matrix4x4.Rotate(turn) * Matrix4x4.Translate(-bounds.center);
            if (shown)
                for (int i = 0; i < PlainMesh.subMeshCount; i++) preview.DrawMesh(PlainMesh, spin, shown, i);
            return;
        }

        var avatar = WholeAvatar ? (useConverted ? targetAvatar : MainAvatar) : null;
        var list = avatar
            ? avatar.GetComponentsInChildren<Renderer>().Where(r => r.enabled).ToArray()
            : new[] { target };
        var root = RootOf(avatar, target);
        var toRoot = Matrix4x4.TRS(root.position, root.rotation, Vector3.one).inverse;
        var view = Matrix4x4.Rotate(turn) * Matrix4x4.Translate(-bounds.center) * toRoot;

        foreach (var renderer in list)
        {
            var mesh = MeshOf(renderer);
            if (!mesh) continue;
            var world = renderer is SkinnedMeshRenderer
                ? Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one)
                : renderer.transform.localToWorldMatrix;
            var materials = renderer.sharedMaterials;
            // A single mesh wearing neither material shows the compared one everywhere.
            bool wearsNeither = !avatar && !materials.Any(x => x == original || x == converted);
            for (int i = 0; i < mesh.subMeshCount && i < materials.Length; i++)
            {
                var m = materials[i];
                if (!avatar && (wearsNeither || m == original || m == converted)) m = useConverted ? converted : original;
                if (m) preview.DrawMesh(mesh, view * world, m, i);
            }
        }
    }

    static string Group(ShaderPropertyType t) =>
        t == ShaderPropertyType.Range || t == ShaderPropertyType.Float || t == ShaderPropertyType.Int ? "number"
        : t == ShaderPropertyType.Texture ? "texture" : "vector";

    static ShaderPropertyType TypeOf(Material m, string name) =>
        m.shader.GetPropertyType(m.shader.FindPropertyIndex(name));

    static bool Has(Material m, string name) => m != null && m.shader != null && !string.IsNullOrEmpty(name) && m.shader.FindPropertyIndex(name) >= 0;

    static string Read(Material m, string name)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (TypeOf(m, name))
        {
            case ShaderPropertyType.Texture:
                var tex = m.GetTexture(name);
                return tex ? AssetDatabase.GetAssetPath(tex) : "None";
            case ShaderPropertyType.Color:
                var c = m.GetColor(name);
                return string.Format(inv, "{0},{1},{2},{3}", c.r, c.g, c.b, c.a);
            case ShaderPropertyType.Vector:
                var v = m.GetVector(name);
                return string.Format(inv, "{0},{1},{2},{3}", v.x, v.y, v.z, v.w);
            case ShaderPropertyType.Int:
                return m.GetInteger(name).ToString(inv);
            default:
                return m.GetFloat(name).ToString(inv);
        }
    }

    static bool Write(Material m, string name, string value)
    {
        var inv = CultureInfo.InvariantCulture;
        var type = TypeOf(m, name);
        if (type == ShaderPropertyType.Texture)
        {
            var tex = value == "None" ? null : AssetDatabase.LoadAssetAtPath<Texture>(value);
            if (value != "None" && !tex) return false;
            m.SetTexture(name, tex);
        }
        else if (Group(type) == "vector")
        {
            var p = value.Split(',');
            if (p.Length != 4) return false;
            var f = new float[4];
            for (int i = 0; i < 4; i++)
                if (!float.TryParse(p[i], NumberStyles.Float, inv, out f[i])) return false;
            if (type == ShaderPropertyType.Color) m.SetColor(name, new Color(f[0], f[1], f[2], f[3]));
            else m.SetVector(name, new Vector4(f[0], f[1], f[2], f[3]));
        }
        else
        {
            if (!float.TryParse(value, NumberStyles.Float, inv, out var number)) return false;
            if (type == ShaderPropertyType.Int) m.SetInteger(name, Mathf.RoundToInt(number));
            else m.SetFloat(name, number);
        }
        return true;
    }

    // Hibiki on/off property, the prefix of its settings, and the source toggles that drive it.
    static readonly string[][] Features =
    {
        new[] { "_Emission4On", "_Emission4", "_EnableEmission3" },
        new[] { "_Emission3On", "_Emission3", "_EnableEmission2" },
        new[] { "_Emission2On", "_Emission2", "_UseEmission2nd", "_EnableEmission1" },
        new[] { "_EmissionOn", "_Emission", "_UseEmission", "_EnableEmission" },
        new[] { "_Matcap2On", "_Matcap2", "_UseMatCap2nd", "_Matcap2Enable" },
        new[] { "_Matcap1On", "_Matcap1", "_UseMatCap", "_MatcapEnable" },
        new[] { "_Rim1On", "_Rim1", "_UseRim", "_EnableRimLighting" },
        new[] { "_Decal1On", "_Decal1", "_DecalEnabled" },
        new[] { "_Decal2On", "_Decal2", "_DecalEnabled1" },
        new[] { "_Decal3On", "_Decal3", "_DecalEnabled2" },
        new[] { "_Decal4On", "_Decal4", "_DecalEnabled3" },
        new[] { "_OutlineOn", "_Outline", "_EnableOutlines" }
    };

    static string[] FeatureOf(string dest) =>
        Features.FirstOrDefault(f => dest != null && dest.StartsWith(f[1], StringComparison.OrdinalIgnoreCase));

    static bool SourceHasOn(Material source, string[] feature) =>
        feature.Skip(2).Any(t => Has(source, t) && Group(TypeOf(source, t)) == "number" && Read(source, t) != "0");

    static IEnumerable<string> ToggleKeywords(Material m, string prop)
    {
        foreach (var attribute in m.shader.GetPropertyAttributes(m.shader.FindPropertyIndex(prop)))
        {
            if (attribute == "Toggle") yield return prop.ToUpperInvariant() + "_ON";
            else if (attribute.StartsWith("Toggle(")) yield return attribute.Substring(7).TrimEnd(')');
        }
    }

    // Hibiki strips a feature while HIBIKI_LEFT_OUT_<property name> is enabled.
    static IEnumerable<string> LeftOutKeywords(Material m, string prop)
    {
        var wanted = "HIBIKI_LEFT_OUT_" + prop.TrimStart('_');
        return m.shaderKeywords.Where(k => string.Equals(k, wanted, StringComparison.OrdinalIgnoreCase));
    }

    static bool IsSwitch(Material m, string prop) => prop.EndsWith("On") && Has(m, prop) && Group(TypeOf(m, prop)) == "number";

    // Keeps shader keywords in step with an on/off property. Without this a feature
    // can read as enabled and still not render.
    static void SyncToggle(Material m, string prop)
    {
        if (!IsSwitch(m, prop)) return;
        bool on = Read(m, prop) != "0";
        foreach (var keyword in ToggleKeywords(m, prop).Where(k => Declares(m.shader, k)).ToList())
            if (on) m.EnableKeyword(keyword); else m.DisableKeyword(keyword);
        if (!on) return;
        foreach (var keyword in LeftOutKeywords(m, prop).ToList()) m.DisableKeyword(keyword);
    }

    static bool Declares(Shader shader, string keyword) => shader.keywordSpace.keywordNames.Contains(keyword);

    public static void SyncAllToggles(Material m)
    {
        for (int i = 0; i < m.shader.GetPropertyCount(); i++) SyncToggle(m, m.shader.GetPropertyName(i));
    }

    class KeywordIssue { public string prop, message; }
    List<KeywordIssue> keywordIssues = new List<KeywordIssue>();

    // Features that are switched on but will not render because of their keywords.
    static List<KeywordIssue> FindKeywordIssues(Material m)
    {
        var issues = new List<KeywordIssue>();
        if (!m || !m.shader) return issues;
        for (int i = 0; i < m.shader.GetPropertyCount(); i++)
        {
            var prop = m.shader.GetPropertyName(i);
            if (!IsSwitch(m, prop) || Read(m, prop) == "0") continue;
            foreach (var keyword in ToggleKeywords(m, prop).Where(k => Declares(m.shader, k)))
                if (!m.IsKeywordEnabled(keyword))
                    issues.Add(new KeywordIssue { prop = prop, message = $"{prop} is on, but keyword {keyword} is missing." });
            foreach (var keyword in LeftOutKeywords(m, prop))
                issues.Add(new KeywordIssue { prop = prop, message = $"{prop} is on, but {keyword} strips it." });
        }
        return issues;
    }

    void FixKeywords()
    {
        if (!CanWrite(converted)) return;
        Undo.RecordObject(converted, "Fix material keywords");
        foreach (var issue in keywordIssues) SyncToggle(converted, issue.prop);
        EditorUtility.SetDirty(converted);
        Repaint();
    }

    static void Badge(Rect slot, string icon, int count, string tooltip)
    {
        if (count == 0) return;
        const float size = 16;
        var image = EditorGUIUtility.IconContent(icon).image;
        var iconRect = new Rect(slot.x, Mathf.Round(slot.center.y - size / 2), size, size);
        if (image) GUI.DrawTexture(iconRect, image, ScaleMode.ScaleToFit);
        var style = new GUIStyle(EditorStyles.miniBoldLabel)
        {
            alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(0, 0, 0, 0),
            margin = new RectOffset(0, 0, 0, 0)
        };
        GUI.Label(new Rect(iconRect.xMax + 3, slot.y, slot.width - size - 3, slot.height), count.ToString(), style);
        GUI.Label(slot, new GUIContent("", tooltip));
    }

    void DrawSectionHeader(string key, List<Row> list, bool open)
    {
        const float buttonWidth = 100, slotWidth = 46;
        var bar = GUILayoutUtility.GetRect(0, 22, GUILayout.ExpandWidth(true));
        if (Event.current.type == EventType.Repaint) EditorStyles.toolbar.Draw(bar, false, false, false, false);

        // Fixed columns from the right, so the badges line up between sections.
        var button = new Rect(bar.xMax - buttonWidth, bar.y, buttonWidth, bar.height);
        var keywords = new Rect(button.x - slotWidth, bar.y, slotWidth, bar.height);
        var gaps = new Rect(keywords.x - slotWidth, bar.y, slotWidth, bar.height);
        var differs = new Rect(gaps.x - slotWidth, bar.y, slotWidth, bar.height);
        var foldout = new Rect(bar.x + 14, bar.y + (bar.height - EditorGUIUtility.singleLineHeight) / 2,
            Mathf.Max(0, differs.x - bar.x - 18), EditorGUIUtility.singleLineHeight);

        bool now = EditorGUI.Foldout(foldout, open, $"{key} ({list.Count})", true);
        if (now != open) { if (now) collapsed.Remove(key); else collapsed.Add(key); }

        Badge(differs, "console.warnicon.sml", list.Count(r => r.status == Status.Differs), "Values that differ");
        Badge(gaps, "console.erroricon.sml", list.Count(r => r.status == Status.NoMatch), "Namespace gaps: no matching setting");
        Badge(keywords, "console.erroricon.sml", keywordIssues.Count(k => Section(k.prop) == key), "Missing keywords");

        if (CanWrite(converted) && GUI.Button(button, "Copy Differing", EditorStyles.toolbarButton))
        {
            var differing = list.Where(r => r.status == Status.Differs && Compatible(r.name, r.dest)).ToList();
            EditorApplication.delayCall += () => CopyMany(key, differing);
        }
    }

    // Turns a feature on in the converted material when the source has it on.
    static void TurnOn(Material source, Material to, string[] feature)
    {
        if (feature == null || !Has(to, feature[0]) || !SourceHasOn(source, feature)) return;
        Write(to, feature[0], "1");
        SyncToggle(to, feature[0]);
    }

    static bool CopyValue(Material from, string source, Material to, string dest)
    {
        if (CopySaturation(from, source, to, dest)) return true;
        if (TypeOf(from, source) != ShaderPropertyType.Texture) return Write(to, dest, Read(from, source));
        to.SetTexture(dest, from.GetTexture(source));
        SyncHibikiTextureSlot(from, source, to, dest);
        return true;
    }

    public static bool IsSaturationTransfer(string source, string target)
    {
        return source == "_ColorSaturation" && (target == "_Saturation" || target == "_MainTexHSVG") ||
            target == "_ColorSaturation" && (source == "_Saturation" || source == "_MainTexHSVG");
    }

    public static bool CopySaturation(Material source, string from, Material target, string to)
    {
        if (!IsSaturationTransfer(from, to)) return false;
        float value;
        if (from == "_MainTexHSVG")
            value = source.GetVector(from).y;
        else if (from == "_Saturation")
            value = source.HasFloat("_MainColorAdjustToggle") && source.GetFloat("_MainColorAdjustToggle") == 0
                ? 1 : source.GetFloat(from) + 1;
        else
            value = source.GetFloat(from);

        if (to == "_MainTexHSVG")
        {
            var hsvg = target.GetVector(to);
            hsvg.y = value;
            target.SetVector(to, hsvg);
        }
        else
        {
            var range = target.shader.GetPropertyRangeLimits(target.shader.FindPropertyIndex(to));
            target.SetFloat(to, Mathf.Clamp(to == "_Saturation" ? value - 1 : value, range.x, range.y));
            if (to == "_Saturation" && !Mathf.Approximately(value, 1) && target.HasFloat("_MainColorAdjustToggle"))
            {
                target.SetFloat("_MainColorAdjustToggle", 1);
                if (Declares(target.shader, "COLOR_GRADING_HDR")) target.EnableKeyword("COLOR_GRADING_HDR");
            }
        }
        return true;
    }

    public static void SyncHibikiTextureSlot(Material source, string sourceProperty, Material target, string targetProperty)
    {
        if (!IsHibiki(target)) return;

        bool enabled = TextureSlotEnabled(source, sourceProperty) && (IsHibiki(source) || target.GetTexture(targetProperty));
        SetHibikiSlotEnabled(target, targetProperty, enabled);
    }

    static void SetHibikiSlotEnabled(Material target, string targetProperty, bool enabled)
    {
        string targetPacked = targetProperty + "_Slot2";
        if (target.HasVector(targetPacked))
        {
            // Hibiki packs the slot's enable flag in x alongside scroll and clock settings.
            var state = target.GetVector(targetPacked);
            state.x = enabled ? 1 : 0;
            target.SetVector(targetPacked, state);
        }
        else if (target.HasFloat(targetProperty + "_On"))
        {
            target.SetFloat(targetProperty + "_On", enabled ? 1 : 0);
        }
    }

    static bool TextureSlotEnabled(Material material, string property)
    {
        string packed = property + "_Slot2";
        string toggle = property + "_On";
        if (IsHibiki(material) && material.HasVector(packed))
            return material.GetVector(packed).x != 0;
        if (IsHibiki(material) && material.HasFloat(toggle))
            return material.GetFloat(toggle) != 0;
        if (property.StartsWith("_Detail", StringComparison.Ordinal) && material.HasFloat("_DetailEnabled") &&
            material.GetFloat("_DetailEnabled") == 0)
            return false;
        if (property == "_BumpMap" && material.HasFloat("_UseBumpMap") && material.GetFloat("_UseBumpMap") == 0)
            return false;
        return material.GetTexture(property) != null;
    }

    bool HasExplicitMap(string source) =>
        overrides.ContainsKey(source) || map.ContainsKey(source);

    // The dictionary wins, unless the shader has no property by that name.
    string Mapped(string source, Shader shader)
    {
        if (map.TryGetValue(source, out var name) && shader.FindPropertyIndex(name) >= 0) return name;
        if (builtIn.TryGetValue(source, out name) && shader.FindPropertyIndex(name) >= 0) return name;
        return null;
    }

    string TargetName(string source, Material referenceTarget = null)
    {
        if (original && Skipped(original, source)) return "";
        if (source == "_ToonRamp" && referenceTarget && original && Has(original, source) && original.GetTexture(source))
        {
            foreach (var slot in new[] { "A", "B", "C", "D" })
                if (Has(referenceTarget, $"_UtilGrad{slot}_Tex") && referenceTarget.GetTexture($"_UtilGrad{slot}_Tex") == original.GetTexture(source))
                    return $"_UtilGrad{slot}_Tex";
        }
        if (overrides.TryGetValue(source, out var chosen)) return chosen;
        if (referenceTarget != null)
        {
            var mapped = Mapped(source, referenceTarget.shader);
            if (mapped != null) return mapped;
            if (Has(referenceTarget, source)) return source;
        }
        else if (selectedTargetShader != null)
        {
            var mapped = Mapped(source, selectedTargetShader);
            if (mapped != null) return mapped;
            if (selectedTargetShader.FindPropertyIndex(source) >= 0) return source;
        }
        return "";
    }

    static string Label(Shader shader, int i)
    {
        var label = shader.GetPropertyDescription(i);
        return label.Length > 1 && label[0] == 's' && char.IsUpper(label[1]) ? label.Substring(1) : label;
    }

    static object ValueField(Material m, string name)
    {
        var type = TypeOf(m, name);
        if (type == ShaderPropertyType.Texture)
            return EditorGUILayout.ObjectField("Value", m.GetTexture(name), typeof(Texture), false, GUILayout.Height(18));
        if (type == ShaderPropertyType.Color)
            return EditorGUILayout.ColorField(new GUIContent("Value"), m.GetColor(name), true, true, true);
        if (type == ShaderPropertyType.Vector)
        {
            Vector4 v = m.GetVector(name);
            return EditorGUILayout.Vector4Field(GUIContent.none, v);
        }
        if (type == ShaderPropertyType.Int)
            return EditorGUILayout.IntField("Value", m.GetInteger(name));
        return EditorGUILayout.FloatField("Value", m.GetFloat(name));
    }

    void EditValue(string dest)
    {
        if (!converted) return;
        bool writable = CanWrite(converted);
        EditorGUI.BeginChangeCheck();
        object value;
        using (new EditorGUI.DisabledScope(!writable)) value = ValueField(converted, dest);
        if (!EditorGUI.EndChangeCheck() || !writable) return;

        var type = TypeOf(converted, dest);
        Undo.RecordObject(converted, "Edit material setting");
        if (type == ShaderPropertyType.Texture) converted.SetTexture(dest, (Texture)value);
        else if (type == ShaderPropertyType.Color) converted.SetColor(dest, (Color)value);
        else if (type == ShaderPropertyType.Vector) converted.SetVector(dest, (Vector4)value);
        else if (type == ShaderPropertyType.Int) converted.SetInteger(dest, (int)value);
        else converted.SetFloat(dest, (float)value);
        SyncToggle(converted, dest);
        EditorUtility.SetDirty(converted);
        InvalidateRows();
    }

    static bool IsEditorMarker(string n) => n.StartsWith("m_") || n.StartsWith("s_");

    static string Section(string n)
    {
        if (n.StartsWith("_Use")) n = "_" + n.Substring(4);
        else if (n.StartsWith("_Enable")) n = "_" + n.Substring(7);
        if (n.StartsWith("_Decal") || n.StartsWith("_Detail")) return "Details and decals";
        if (n.StartsWith("_Outline") || n == "_LineColor" || n == "_LineWidth") return "Outline";
        if (n.StartsWith("_Shadow")) return "Shadows";
        if (n.StartsWith("_Rim")) return "Rim light";
        if (n.StartsWith("_MatCap", StringComparison.OrdinalIgnoreCase)) return "MatCap";
        if (n.StartsWith("_Emission")) return "Emission";
        if (n.StartsWith("_Glitter")) return "Glitter";
        if (n.StartsWith("_Bump")) return "Normal maps";
        if (n.StartsWith("_Main2nd") || n.StartsWith("_Main3rd") || n.StartsWith("_Color2nd") || n.StartsWith("_Color3rd"))
            return "Color layers";
        return "Main and other";
    }

    static string BuildNamespaceLabel(string propName, string shaderName)
    {
        string prefix = !string.IsNullOrEmpty(shaderName) && shaderName.IndexOf("lil", StringComparison.OrdinalIgnoreCase) >= 0
            ? "lilToon"
            : (!string.IsNullOrEmpty(shaderName) && shaderName.IndexOf("Hibiki", StringComparison.OrdinalIgnoreCase) >= 0 ? "Hibiki" : "Shader");

        string sec = Section(propName);
        string group = sec == "Color layers" ? "ColorLayers"
            : sec == "Rim light" ? "RimLight"
            : sec == "Normal maps" ? "NormalMaps"
            : sec == "Main and other" ? "Main"
            : sec;

        return $"{prefix}.{group}";
    }

    bool FeatureOff(string n)
    {
        if (n.StartsWith("_Outline"))
            return original.shader.name.Contains("lil") && !original.shader.name.Contains("Outline");

        string[,] features =
        {
            { "_Shadow", "_UseShadow" }, { "_RimShade", "_UseRimShade" }, { "_Rim", "_UseRim" },
            { "_MatCap2nd", "_UseMatCap2nd" }, { "_MatCap", "_UseMatCap" },
            { "_Emission2nd", "_UseEmission2nd" }, { "_Emission", "_UseEmission" },
            { "_Glitter", "_UseGlitter" }, { "_Bump2nd", "_UseBump2ndMap" }, { "_Bump", "_UseBumpMap" },
            { "_Main2nd", "_UseMain2ndTex" }, { "_Color2nd", "_UseMain2ndTex" },
            { "_Main3rd", "_UseMain3rdTex" }, { "_Color3rd", "_UseMain3rdTex" }
        };
        for (int i = 0; i < features.GetLength(0); i++)
            if (n.StartsWith(features[i, 0]))
                return Has(original, features[i, 1]) && original.GetFloat(features[i, 1]) == 0;
        return false;
    }

    static bool Same(string a, string b)
    {
        if (a == b) return true;
        var x = a.Split(',');
        var y = b.Split(',');
        if (x.Length != y.Length) return false;
        for (int i = 0; i < x.Length; i++)
        {
            if (!float.TryParse(x[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) return false;
            if (!float.TryParse(y[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var g)) return false;
            if (Mathf.Abs(f - g) > 0.002f) return false;
        }
        return true;
    }

    Status StatusOf(string name, string dest)
    {
        if (ignored.Contains(name)) return Status.Ignored;
        if (!converted || !Has(converted, dest)) return Status.NoMatch;
        if (IsHibiki(converted) && TypeOf(original, name) == ShaderPropertyType.Texture &&
            TypeOf(converted, dest) == ShaderPropertyType.Texture &&
            (converted.HasVector(dest + "_Slot2") || converted.HasFloat(dest + "_On")) &&
            TextureSlotEnabled(original, name) != TextureSlotEnabled(converted, dest))
            return Status.Differs;
        if (TypeOf(original, name) == ShaderPropertyType.Texture && UVOf(original, name) != 0 &&
            TypeOf(converted, dest) == ShaderPropertyType.Texture && IsRedrawn(converted, dest, name))
            return Status.Matched;
        if (!Same(Read(original, name), Read(converted, dest))) return Status.Differs;
        if (TypeOf(original, name) == ShaderPropertyType.Texture && original.GetTexture(name) &&
            (original.GetTextureScale(name) != converted.GetTextureScale(dest) ||
             original.GetTextureOffset(name) != converted.GetTextureOffset(dest)))
            return Status.Differs;
        return Status.Matched;
    }

    // Each locked Poiyomi material gets its own shader name, so drop that last part
    // to make ignored settings carry over between materials.
    string IgnoreKey
    {
        get
        {
            var name = original.shader.name;
            if (name.StartsWith("Hidden/Locked/")) name = name.Substring(0, name.LastIndexOf('/'));
            return "MatCompare.ignored." + name;
        }
    }

    void SaveIgnored()
    {
        if (original) EditorPrefs.SetString(IgnoreKey, string.Join("|", ignored));
    }

    bool IsDefault(string name)
    {
        var shader = original.shader;
        if (cachedDefaultShader != shader || !originalDefaults)
        {
            if (originalDefaults) DestroyImmediate(originalDefaults);
            originalDefaults = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            defaultValueCache.Clear();
            cachedDefaultShader = shader;
        }
        if (!defaultValueCache.TryGetValue(name, out var defVal))
        {
            defVal = Read(originalDefaults, name);
            defaultValueCache[name] = defVal;
        }
        return Read(original, name) == defVal;
    }

    void BuildRowsIfDirty()
    {
        var shader = original.shader;
        if (ignoredFor != shader)
        {
            ignoredFor = shader;
            ignored = new HashSet<string>(EditorPrefs.GetString(IgnoreKey, "").Split('|').Where(x => x.Length > 0));
        }

        string activeShaderName = converted && converted.shader ? converted.shader.name : (selectedTargetShader ? selectedTargetShader.name : "");
        string sig = $"{original.GetInstanceID()}|{(converted ? converted.GetInstanceID() : 0)}|{shader.GetInstanceID()}|{activeShaderName}|{search}|{hideMatched}|{hideUnused}|{hideDefaults}|{hideFallbacks}|{hideIgnored}|{hideNoMatch}|{useSmartFallback}|{ignored.Count}|{overrides.Count}";
        if (sig == rowsSignature) return;
        rowsSignature = sig;

        rows = new List<Row>();
        counts = new int[4];
        for (int i = 0; i < shader.GetPropertyCount(); i++)
        {
            var name = shader.GetPropertyName(i);
            if (IsEditorMarker(name) || Skipped(original, name)) continue;
            var label = Label(shader, i);
            var propType = shader.GetPropertyType(i);
            if (search.Length > 0 && (name + " " + label).IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (hideFallbacks && (name == "_BaseColor" || name == "_BaseMap" || name == "_BaseColorMap")) continue;
            bool featOff = FeatureOff(name);
            bool isDef = IsDefault(name);
            if (hideUnused && featOff) continue;
            var feature = FeatureOf(TargetName(name, converted));
            if (hideDefaults && isDef && !(feature != null && SourceHasOn(original, feature))) continue;

            var dest = TargetName(name, converted);
            bool suggested = false;
            SmartSuggestion smart = null;

            if (string.IsNullOrEmpty(dest) && !overrides.ContainsKey(name) && useSmartFallback && propType != ShaderPropertyType.Texture)
            {
                smart = FindSmartSuggestion(name, label, propType);
                if (smart != null)
                {
                    dest = smart.TargetProperty;
                    suggested = true;
                }
            }

            var status = StatusOf(name, dest);
            counts[(int)status]++;
            if (hideMatched && status == Status.Matched) continue;
            if (hideIgnored && status == Status.Ignored) continue;
            if (hideNoMatch && status == Status.NoMatch) continue;
            rows.Add(new Row
            {
                name = name,
                dest = dest,
                label = label,
                section = Section(name),
                nsLabel = BuildNamespaceLabel(name, shader.name),
                isActiveSource = !featOff && !isDef,
                isTexture = propType == ShaderPropertyType.Texture,
                status = status,
                isSuggestedMatch = suggested,
                suggestedMatch = smart
            });
        }
    }

    static Color StatusColor(Status s) =>
        s == Status.Differs ? new Color(1f, 0.65f, 0.1f)
        : s == Status.NoMatch ? new Color(0.92f, 0.32f, 0.32f)
        : s == Status.Matched ? new Color(0.28f, 0.82f, 0.44f)
        : new Color(0.55f, 0.58f, 0.64f);

    void DrawProperties()
    {
        string targetShaderLabel = converted && converted.shader ? converted.shader.name : (selectedTargetShader ? selectedTargetShader.name : "<none>");
        float half = Mathf.Max(140f, (position.width - 124) / 2f);
        using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
        {
            GUILayout.Label($"Source: {original.shader.name}", EditorStyles.miniBoldLabel, GUILayout.Width(half + 52));
            GUILayout.Label($"Target: {targetShaderLabel}", EditorStyles.miniBoldLabel);
        }

        if (converted && !CanWrite(converted))
            EditorGUILayout.HelpBox($"{converted.name} is a source material or not a Hibiki material, so it is read-only here.", MessageType.Warning);

        if (keywordIssues.Count > 0)
        {
            EditorGUILayout.HelpBox("Missing keywords:\n" + string.Join("\n", keywordIssues.Select(k => k.message)), MessageType.Error);
            if (CanWrite(converted) && GUILayout.Button("Fix Keywords")) EditorApplication.delayCall += FixKeywords;
        }

        if (rows.Count == 0)
            EditorGUILayout.HelpBox("No properties match the active filter board.", MessageType.Info);

        foreach (var section in rows.GroupBy(r => r.section))
        {
            bool open = !collapsed.Contains(section.Key);
            DrawSectionHeader(section.Key, section.ToList(), open);
            if (!open) continue;
            foreach (var row in section) DrawRow(row, half);
        }
    }

    void DrawRow(Row row, float half)
    {
        if (!Has(original, row.name)) return;
        var dest = row.dest;
        bool exists = converted && Has(converted, dest);
        bool canCopy = CanWrite(converted) && Compatible(row.name, dest);

        EditorGUIUtility.labelWidth = 54;
        using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
        {
            var strip = GUILayoutUtility.GetRect(5, 44, GUILayout.Width(5));
            EditorGUI.DrawRect(strip, StatusColor(row.status));

            using (new EditorGUILayout.VerticalScope(GUILayout.Width(half)))
            {
                var title = showNames ? $"{row.label} [{row.name}]" : row.label;
                EditorGUILayout.LabelField(new GUIContent(title, $"{row.nsLabel} | {row.name}"), EditorStyles.boldLabel, GUILayout.Width(half));
                using (new EditorGUI.DisabledScope(true)) ValueField(original, row.name);
            }

            using (new EditorGUILayout.VerticalScope(GUILayout.Width(42)))
            {
                using (new EditorGUI.DisabledScope(!canCopy))
                    if (GUILayout.Button(new GUIContent("->", canCopy ? "Copy to Converted" : "Blocked or incompatible target"), EditorStyles.miniButton, GUILayout.Width(40)))
                    {
                        Copy(row.name, dest);
                        InvalidateRows();
                    }
                bool isIgnored = ignored.Contains(row.name);
                if (GUILayout.Button(new GUIContent(isIgnored ? "Unign" : "Ign", isIgnored ? "Stop ignoring" : "Ignore this setting"), EditorStyles.miniButton, GUILayout.Width(40)))
                {
                    if (isIgnored) ignored.Remove(row.name); else ignored.Add(row.name);
                    SaveIgnored();
                    InvalidateRows();
                }
            }

            using (new EditorGUILayout.VerticalScope())
            {
                EditorGUI.BeginChangeCheck();
                var typed = EditorGUILayout.DelayedTextField("Target", dest);
                if (EditorGUI.EndChangeCheck())
                {
                    overrides[row.name] = typed.Trim();
                    InvalidateRows();
                }

                if (row.isSuggestedMatch && row.suggestedMatch != null)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField(
                            $"Suggested: {row.suggestedMatch.TargetProperty} ({row.suggestedMatch.Tier}, {row.suggestedMatch.Confidence:0})",
                            BadgeLabelStyle);
                        if (GUILayout.Button("Pin", EditorStyles.miniButton, GUILayout.Width(36)))
                        {
                            overrides[row.name] = row.suggestedMatch.TargetProperty;
                            InvalidateRows();
                            Repaint();
                        }
                    }
                }
                else if (row.isTexture && !canCopy && !string.IsNullOrEmpty(dest))
                {
                    EditorGUILayout.LabelField("Texture Guard: Pin target to enable copy", EditorStyles.miniLabel);
                }

                if (exists) EditValue(dest);
                else if (converted) EditorGUILayout.HelpBox("Namespace gap: no matching setting.", MessageType.Error);
                else EditorGUILayout.LabelField("Value", "export/assign converted mat");
            }
        }
        EditorGUIUtility.labelWidth = 0;
    }

    bool Compatible(string source, string dest)
    {
        if (!converted || !Has(converted, dest)) return false;
        var srcType = TypeOf(original, source);
        var dstType = TypeOf(converted, dest);
        if (srcType == ShaderPropertyType.Texture &&
            !string.Equals(source, dest, StringComparison.OrdinalIgnoreCase) &&
            !HasExplicitMap(source))
            return false;
        return Group(srcType) == Group(dstType);
    }

    void CopyMany(string title, List<Row> list)
    {
        if (!converted) return;
        var usable = list.Where(r => Compatible(r.name, r.dest)).ToList();
        if (usable.Count == 0) return;
        var names = string.Join("\n", usable.Take(30).Select(r => $"{r.label} -> {r.dest}"));
        if (usable.Count > 30) names += $"\n...and {usable.Count - 30} more";
        if (!EditorUtility.DisplayDialog($"Copy {usable.Count} settings in {title}?", names, "Copy", "Cancel")) return;
        foreach (var r in usable) Copy(r.name, r.dest);
        InvalidateRows();
        Repaint();
    }

    void Copy(string source, string dest)
    {
        if (!CanWrite(converted) || !Compatible(source, dest)) return;
        Undo.RecordObject(converted, "Copy material setting");
        CopyValue(original, source, converted, dest);
        SyncToggle(converted, dest);
        TurnOn(original, converted, FeatureOf(dest));
        if (TypeOf(original, source) == ShaderPropertyType.Texture)
        {
            converted.SetTextureScale(dest, original.GetTextureScale(source));
            converted.SetTextureOffset(dest, original.GetTextureOffset(source));
            EnableMask(original, source, converted, dest);
            bakeCache.Clear();
            ConvertUV(original, source, converted, dest, ConversionFolder(), null);
        }
        EditorUtility.SetDirty(converted);
    }

    static string FormatValueWithTexTransform(Material m, string propName)
    {
        if (!m || !Has(m, propName)) return "<missing>";
        string val = Read(m, propName);
        if (TypeOf(m, propName) == ShaderPropertyType.Texture && m.GetTexture(propName))
        {
            var inv = CultureInfo.InvariantCulture;
            var sc = m.GetTextureScale(propName);
            var off = m.GetTextureOffset(propName);
            val += string.Format(inv, " [scale=({0},{1}) offset=({2},{3})]", sc.x, sc.y, off.x, off.y);
        }
        return val;
    }

    string IssueLogFolder()
    {
        string name = original ? original.name : (sourceAvatar ? sourceAvatar.name : "Comparison");
        return Path.Combine("ShaderCompare", name, "IssueLogs");
    }

    void ExportIssues()
    {
        var folder = IssueLogFolder();
        Directory.CreateDirectory(folder);
        WriteIssueLogs(folder, BuildIssueReport());
    }

    IssueReport BuildIssueReport()
    {
        var allMatSlots = new List<MaterialIssueEntry>();
        foreach (var p in tab == Tab.Avatars ? pairs : new List<Pair>())
        {
            var dstRenderer = p.targetRenderer ? p.targetRenderer : Counterpart(p.renderer);
            var dstMat = OnTarget(p) ?? p.to;
            string statusText = "OK";
            if (!p.from) statusText = "ISSUE: Missing source material";
            else if (!dstRenderer) statusText = "ISSUE: Missing counterpart renderer on target avatar";
            else if (!dstMat) statusText = "ISSUE: Missing target material in slot";
            else if (p.from.shader != dstMat.shader)
                statusText = $"ISSUE: Shader differs ({p.from.shader.name} -> {dstMat.shader.name})";

            var entry = new MaterialIssueEntry
            {
                rendererName = p.renderer ? p.renderer.name : "<none>",
                slot = p.slot,
                sourceMaterial = p.from ? p.from.name : "<none>",
                sourceShader = p.from && p.from.shader ? p.from.shader.name : "<none>",
                targetMaterial = dstMat ? dstMat.name : "<none>",
                targetShader = dstMat && dstMat.shader ? dstMat.shader.name : "<none>",
                issue = statusText
            };
            allMatSlots.Add(entry);
        }

        var allProps = new List<PropertyIssueEntry>();
        var deferredFixes = new List<PropertyIssueEntry>();

        if (original && original.shader)
        {
            var srcShader = original.shader;
            if (ignoredFor != srcShader)
            {
                ignoredFor = srcShader;
                ignored = new HashSet<string>(EditorPrefs.GetString(IgnoreKey, "").Split('|').Where(x => x.Length > 0));
            }

            for (int i = 0; i < srcShader.GetPropertyCount(); i++)
            {
                string propName = srcShader.GetPropertyName(i);
                if (IsEditorMarker(propName) || Skipped(original, propName)) continue;
                string propLabel = Label(srcShader, i);
                ShaderPropertyType propType = srcShader.GetPropertyType(i);
                bool isDef = IsDefault(propName);
                bool featOff = FeatureOff(propName);
                bool activeSource = !isDef && !featOff;

                string dest = TargetName(propName, converted);
                SmartSuggestion smart = null;
                if (string.IsNullOrEmpty(dest) && !overrides.ContainsKey(propName) && useSmartFallback && propType != ShaderPropertyType.Texture)
                {
                    smart = FindSmartSuggestion(propName, propLabel, propType);
                    if (smart != null) dest = smart.TargetProperty;
                }

                Status st = converted ? StatusOf(propName, dest) : Status.NoMatch;
                bool hidden =
                    (hideFallbacks && (propName == "_BaseColor" || propName == "_BaseMap" || propName == "_BaseColorMap")) ||
                    (hideUnused && featOff) ||
                    (hideDefaults && isDef) ||
                    (hideMatched && st == Status.Matched) ||
                    (hideIgnored && st == Status.Ignored) ||
                    (hideNoMatch && st == Status.NoMatch);

                bool hasDst = converted && Has(converted, dest);
                bool isTex = propType == ShaderPropertyType.Texture;
                bool hasExplicit = HasExplicitMap(propName);

                bool needsManualFix = false;
                string fixReason = "";

                if (st == Status.NoMatch || string.IsNullOrEmpty(dest) || !hasDst)
                {
                    needsManualFix = true;
                    fixReason = featOff
                        ? "Missing or unmapped target property; source feature is off (logged for later)."
                        : "Missing or unmapped target property in target shader; logged for later fix.";
                }
                else if (isTex && !hasExplicit && !string.Equals(propName, dest, StringComparison.OrdinalIgnoreCase))
                {
                    needsManualFix = true;
                    fixReason = "Texture lacks explicit mapping; withheld from automatic slot assumption.";
                }
                else if (st == Status.Differs)
                {
                    needsManualFix = true;
                    fixReason = "Value or texture transform differs from target material.";
                }

                bool actionRequired = activeSource && needsManualFix && st != Status.Ignored;

                var entry = new PropertyIssueEntry
                {
                    section = Section(propName),
                    sourceNamespace = BuildNamespaceLabel(propName, srcShader.name),
                    status = st.ToString(),
                    hiddenInUi = hidden,
                    isDefault = isDef,
                    featureOff = featOff,
                    isActiveSource = activeSource,
                    needsManualFix = needsManualFix,
                    actionRequired = actionRequired,
                    deferredFixReason = fixReason,
                    sourceProperty = propName,
                    sourceLabel = propLabel,
                    sourceType = propType.ToString(),
                    sourceValue = FormatValueWithTexTransform(original, propName),
                    targetProperty = string.IsNullOrEmpty(dest) ? "<unmatched>" : dest,
                    targetValue = hasDst ? FormatValueWithTexTransform(converted, dest) : "<no matching property>",
                    suggestedProperty = smart != null ? smart.TargetProperty : "",
                    suggestedConfidence = smart != null ? smart.Confidence : 0f
                };

                allProps.Add(entry);
                if (needsManualFix) deferredFixes.Add(entry);
            }
        }

        int actionableCount = deferredFixes.Count(x => x.actionRequired);

        return new IssueReport
        {
            exportedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            sourceAvatar = sourceAvatar ? sourceAvatar.name : "",
            targetAvatar = targetAvatar ? targetAvatar.name : "",
            originalMaterial = original ? original.name : "",
            convertedMaterial = converted ? converted.name : "",
            actionableManualFixCount = actionableCount,
            materialIssues = allMatSlots.ToArray(),
            propertyIssues = allProps.ToArray(),
            deferredFixes = deferredFixes.ToArray()
        };

    }

    void WriteIssueLogs(string folder, IssueReport report)
    {
        var allMatSlots = report.materialIssues;
        var matIssues = allMatSlots.Where(entry => entry.issue != "OK").ToList();
        var allProps = report.propertyIssues;
        var propIssues = allProps.Where(entry => entry.status == nameof(Status.Differs) || entry.status == nameof(Status.NoMatch)).ToList();
        var deferredFixes = report.deferredFixes;
        int actionableCount = report.actionableManualFixCount;
        var sb = new StringBuilder();
        sb.AppendLine($"Exported (UTC): {report.exportedAtUtc}");
        sb.AppendLine($"Source Avatar: {report.sourceAvatar} | Target Avatar: {report.targetAvatar}");
        sb.AppendLine($"Original Material: {report.originalMaterial} ({(original && original.shader ? original.shader.name : "<none>")})");
        sb.AppendLine($"Converted Material: {report.convertedMaterial} ({(converted && converted.shader ? converted.shader.name : "<none>")})");
        sb.AppendLine($"Summary: {matIssues.Count}/{allMatSlots.Length} material slot issues | {propIssues.Count}/{allProps.Length} property issues (Differs/NoMatch) | {actionableCount} active deferred fixes");
        sb.AppendLine();

        sb.AppendLine($"=== Active Deferred Fixes ({actionableCount}) ===");
        foreach (var df in deferredFixes.Where(x => x.actionRequired))
        {
            sb.AppendLine($"[{df.status}] ({df.sourceNamespace}) {df.sourceProperty} ({df.sourceLabel}, {df.sourceType}) = {df.sourceValue} -> {df.targetProperty} = {df.targetValue}");
            sb.AppendLine($"    Reason: {df.deferredFixReason}");
        }

        sb.AppendLine();
        sb.AppendLine($"=== Material / Slot Issues Only ({matIssues.Count}) ===");
        foreach (var m in matIssues)
            sb.AppendLine($"[{m.rendererName} slot {m.slot}] {m.sourceMaterial} -> {m.targetMaterial}: {m.issue}");

        sb.AppendLine();
        sb.AppendLine($"=== Property / Value Issues Only ({propIssues.Count}) ===");
        foreach (var pr in propIssues)
        {
            sb.AppendLine($"[{pr.status}] ({pr.sourceNamespace}) {pr.sourceProperty} ({pr.sourceLabel}) = {pr.sourceValue} -> {pr.targetProperty} = {pr.targetValue}{(pr.hiddenInUi ? " [hidden]" : "")}");
            if (!string.IsNullOrEmpty(pr.suggestedProperty))
                sb.AppendLine($"    Smart suggestion: {pr.suggestedProperty} (score {pr.suggestedConfidence:0})");
        }

        string logPath = Path.Combine(folder, "issues_log.txt");
        string jsonPath = Path.Combine(folder, "issues_report.json");
        string deferredJsonPath = Path.Combine(folder, "deferred_fixes.json");
        var utf8NoBom = new UTF8Encoding(false);
        File.WriteAllText(logPath, sb.ToString(), utf8NoBom);
        File.WriteAllText(jsonPath, JsonUtility.ToJson(report, true), utf8NoBom);
        File.WriteAllText(deferredJsonPath, JsonUtility.ToJson(new
        {
            exportedAtUtc = report.exportedAtUtc,
            originalMaterial = report.originalMaterial,
            convertedMaterial = report.convertedMaterial,
            actionableCount = actionableCount,
            items = deferredFixes.Where(x => x.actionRequired).ToArray()
        }, true), utf8NoBom);
    }

    // ---------- Automatic conversion ----------

    class ConversionWarning
    {
        public string message;
        public List<Material> materials = new List<Material>();
        public string prop;        // Hibiki property the user can set
        public string choice;      // set when prop is a drop-down whose number is unknown
        public int typed;
        public bool texture;       // offers a texture picker and a rebake
        public Material source;
        public string sourceProp, folder;
        public Mesh mesh;
    }

    readonly List<ConversionWarning> warnings = new List<ConversionWarning>();
    readonly Dictionary<string, Texture2D> bakeCache = new Dictionary<string, Texture2D>();

    void Warn(Material to, string message, string prop = null, string choice = null)
    {
        // The same question for several materials is asked once.
        var same = warnings.FirstOrDefault(w => !w.texture && w.message == message && w.prop == prop && w.choice == choice);
        if (same == null) warnings.Add(same = new ConversionWarning { message = message, prop = prop, choice = choice });
        if (!same.materials.Contains(to)) same.materials.Add(to);
    }

    // Source settings that must never be copied straight across.
    static readonly string[][] LegacyProps =
    {
        new[] { "_RimColor", "_RimLightColor" }, new[] { "_RimColorTex", "_RimMask" },
        new[] { "_RimBlur", "_RimSharpness" }, new[] { "_RimBorder", "_RimWidth" }
    };

    // "_Mode" is the render mode, handled separately. The others are unused leftovers
    // on Poiyomi materials that would overwrite the real setting.
    static bool Skipped(Material source, string prop) =>
        prop == "_Mode" || LegacyProps.Any(p => p[0] == prop && Has(source, p[1]));

    // The number behind a named drop-down option, read from the shader if it says.
    static int? EnumValue(Material m, string prop, params string[] names)
    {
        if (!Has(m, prop)) return null;
        var attributes = m.shader.GetPropertyAttributes(m.shader.FindPropertyIndex(prop));
        Func<string, string> clean = x => x.Replace(" ", "").Replace("_", "").ToLowerInvariant();
        foreach (var wanted in names)
            foreach (var attribute in attributes)
            {
                int open = attribute.IndexOf('(');
                if (open < 0) continue;
                var items = attribute.Substring(open + 1).TrimEnd(')').Split(',').Select(x => x.Trim()).ToArray();
                if (attribute.StartsWith("KeywordEnum"))
                {
                    int index = Array.FindIndex(items, x => clean(x) == clean(wanted));
                    if (index >= 0) return index;
                    continue;
                }
                for (int i = 0; i + 1 < items.Length; i += 2)
                    if (clean(items[i]) == clean(wanted) &&
                        float.TryParse(items[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                        return Mathf.RoundToInt(value);
            }
        return null;
    }

    static string EnumKey(Material m, string prop, string choice) => $"MatCompare.enum.{m.shader.name}.{prop}.{choice}";

    static void SetNumber(Material m, string prop, float value)
    {
        if (Has(m, prop) && Group(TypeOf(m, prop)) == "number") Write(m, prop, value.ToString(CultureInfo.InvariantCulture));
    }

    // Sets a drop-down by name, using what the user taught us if the shader does not say.
    bool SetChoice(Material m, string prop, string choice, params string[] names)
    {
        var value = EnumValue(m, prop, names);
        if (value == null && EditorPrefs.HasKey(EnumKey(m, prop, choice))) value = EditorPrefs.GetInt(EnumKey(m, prop, choice));
        if (value == null) return false;
        SetNumber(m, prop, value.Value);
        return true;
    }

    void ConvertRenderMode(Material from, Material to)
    {
        var tag = from.GetTag("RenderType", false, "Opaque");
        bool blends = Has(from, "_DstBlend") && from.GetFloat("_DstBlend") != 0;
        bool transparent = blends || tag == "Transparent";
        bool cutout = !transparent && (tag == "TransparentCutout" || (from.renderQueue >= 2450 && from.renderQueue < 2900));

        if (transparent || cutout)
        {
            var choice = transparent ? "Transparent" : "Cutout";
            var names = transparent ? new[] { "Transparent", "Fade", "Alpha Blend" } : new[] { "Cutout", "Alpha Test" };
            if (!SetChoice(to, "_RenderMode", choice, names))
            {
                var learned = LearnRenderMode(to.shader, transparent);
                if (learned != null) SetNumber(to, "_RenderMode", learned.Value);
                else Warn(to, $"Needs {choice} rendering. Set the render mode in the Inspector, then press Use Inspector Value.", "_RenderMode", choice);
            }
        }

        foreach (var prop in new[] { "_SrcBlend", "_DstBlend", "_ZWrite", "_Cutoff" })
            if (Has(from, prop)) SetNumber(to, prop, from.GetFloat(prop));
        to.SetOverrideTag("RenderType", tag);
        to.renderQueue = from.renderQueue;

        if (from.shader.name.Contains("Grab Pass"))
        {
            SetNumber(to, "_GrabPassOn", 1);
            SyncToggle(to, "_GrabPassOn");
            Warn(to, "Grab Pass is on. Check blur and refraction by eye, as the two shaders scale them differently.");
        }
    }

    // Copies the number from a material in the project that already renders this way.
    static int? LearnRenderMode(Shader shader, bool transparent)
    {
        foreach (var guid in AssetDatabase.FindAssets("t:Material"))
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            if (!m || m.shader != shader || !Has(m, "_RenderMode") || !Has(m, "_DstBlend")) continue;
            int mode = Mathf.RoundToInt(float.Parse(Read(m, "_RenderMode"), CultureInfo.InvariantCulture));
            bool blends = m.GetFloat("_DstBlend") != 0;
            if (mode != 0 && blends == transparent && (transparent || m.renderQueue >= 2450)) return mode;
        }
        return null;
    }

    static int UVOf(Material m, string textureProp) =>
        Has(m, textureProp + "UV") ? Mathf.RoundToInt(m.GetFloat(textureProp + "UV")) : 0;

    static void SetChannel(Material to, string textureProp, int channel)
    {
        var prop = textureProp + "_Channel";
        if (!Has(to, prop) || channel < 0 || channel > 3 || Group(TypeOf(to, prop)) != "vector") return;
        var value = Vector4.zero;
        value[channel] = 1;
        if (TypeOf(to, prop) == ShaderPropertyType.Color) to.SetColor(prop, new Color(value.x, value.y, value.z, value.w));
        else to.SetVector(prop, value);
    }

    // Puts a mask to work: full strength, on the same color channel as the source.
    static void EnableMask(Material from, string sourceProp, Material to, string dest, int channel = -1)
    {
        if (!dest.EndsWith("MaskTex") || !to.GetTexture(dest)) return;
        SetNumber(to, dest.Substring(0, dest.Length - 3) + "_Strength", 1);
        if (channel < 0 && Has(from, sourceProp + "Channel")) channel = Mathf.RoundToInt(from.GetFloat(sourceProp + "Channel"));
        SetChannel(to, dest, channel);
    }

    void ConvertMasks(Material from, Material to, List<KeyValuePair<string, string>> textures, string folder)
    {
        // Keep the older mask path for other source shaders.
        if (!IsPoiyomiToHibiki(from, to) && Has(from, "_DetailMask") && from.GetTexture("_DetailMask") && Has(to, "_DetailNormalTex"))
        {
            if (Has(from, "_DetailNormalMap") && from.GetTexture("_DetailNormalMap"))
            {
                to.SetTexture("_DetailNormalTex", from.GetTexture("_DetailMask"));
                SyncHibikiTextureSlot(from, "_DetailMask", to, "_DetailNormalTex");
                SetNumber(to, "_DetailNormal_Strength", 1);
                SetChannel(to, "_DetailNormalTex", 1);
                textures.Add(new KeyValuePair<string, string>("_DetailMask", "_DetailNormalTex"));
            }
        }

        foreach (var pair in textures)
            if (pair.Value != "_DetailNormalTex")
                EnableMask(from, pair.Key, to, pair.Value, pair.Key == "_DetailMask" ? 0 : -1);

        foreach (var pair in textures)
        {
            if (IsPoiyomiToHibiki(from, to) && (pair.Key == "_DecalMask" || pair.Key.StartsWith("_DecalTexture") ||
                pair.Key == "_DetailMask" || pair.Key == "_DetailTex" || pair.Key == "_DetailNormalMap"))
                continue;
            ConvertUV(from, pair.Key, to, pair.Value, folder, null);
        }
    }

    static bool IsPoiyomiToHibiki(Material source, Material target) =>
        IsHibiki(target) && source.shader.name.IndexOf("Poiyomi", StringComparison.OrdinalIgnoreCase) >= 0;

    public static void ConvertPoiyomiLayers(Material source, Material target, Action<string> warn = null)
    {
        if (!IsPoiyomiToHibiki(source, target)) return;

        if (source.HasFloat("_DetailEnabled") && source.GetFloat("_DetailEnabled") != 0)
        {
            bool hasDetailImage = CopyPoiyomiLayerTexture(source, "_DetailTex", target, "_DetailTex", warn);
            if (target.HasTexture("_DetailTex"))
                SetHibikiSlotEnabled(target, "_DetailTex", true);
            CopyPoiyomiLayerTexture(source, "_DetailNormalMap", target, "_DetailNormalMap", warn);
            if (target.HasTexture("_DetailTex") && CopyPoiyomiLayerTexture(source, "_DetailMask", target, "_DetailTexMaskTex", warn))
                SetChannel(target, "_DetailTexMaskTex", 0);
            if (target.HasTexture("_DetailNormalMap") && target.GetTexture("_DetailNormalMap") && CopyPoiyomiLayerTexture(source, "_DetailMask", target, "_DetailNormalTex", warn))
                SetChannel(target, "_DetailNormalTex", 1);

            // With no assigned image, Poiyomi uses this constant gray in its shader.
            // Hibiki's unassigned detail texture is white, so put the gray into the color weights.
            float colorSpaceDouble = QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.Pow(2f, 2.2f) : 2f;
            float brightness = source.HasFloat("_DetailBrightness") ? source.GetFloat("_DetailBrightness") : 1;
            float strength = source.HasFloat("_DetailTexIntensity") ? source.GetFloat("_DetailTexIntensity") : 1;
            Color tint = source.HasColor("_DetailTint") ? source.GetColor("_DetailTint") : Color.white;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) tint = tint.linear;
            float fallbackGray = hasDetailImage ? 1 : 0.21763764082f;
            var weights = new Vector4(tint.r * fallbackGray, tint.g * fallbackGray, tint.b * fallbackGray, 1);
            float gain = brightness * colorSpaceDouble;
            if (!hasDetailImage && strength > 1)
            {
                // Fold extra strength into the uniform multiplier while leaving the mask's coverage intact.
                weights.x = 1 + (weights.x * gain - 1) * strength;
                weights.y = 1 + (weights.y * gain - 1) * strength;
                weights.z = 1 + (weights.z * gain - 1) * strength;
                gain = 1;
                if (Mathf.Min(weights.x, weights.y, weights.z) < 0)
                    warn?.Invoke("Poiyomi detail intensity can make the solid tint negative before lighting. Check the darkest parts of the mask.");
            }
            else if (strength > 1)
                warn?.Invoke("Poiyomi detail intensity exceeds Hibiki's detail opacity range for an assigned texture.");
            if (target.HasVector("_DetailTex_Channel")) target.SetVector("_DetailTex_Channel", weights);
            SetNumber(target, "_DetailGain", gain);
            SetNumber(target, "_DetailStrength", Mathf.Clamp01(strength));
            if (source.HasFloat("_DetailNormalMapScale"))
                SetNumber(target, "_DetailNormalMapScale", source.GetFloat("_DetailNormalMapScale"));
        }

        for (int layer = 0; layer < 4; layer++)
        {
            string suffix = layer == 0 ? "" : layer.ToString(CultureInfo.InvariantCulture);
            string toggle = "_DecalEnabled" + suffix;
            if (!source.HasFloat(toggle) || source.GetFloat(toggle) == 0) continue;
            string prefix = "_Decal" + (layer + 1);
            string image = "_DecalTexture" + suffix;
            CopyPoiyomiLayerTexture(source, image, target, prefix + "Tex", warn);
            if (target.HasTexture(prefix + "Tex"))
                SetHibikiSlotEnabled(target, prefix + "Tex", true);
            string tiled = "_DecalTiled" + suffix;
            if (source.HasFloat(tiled)) SetNumber(target, prefix + "Placement", source.GetFloat(tiled));

            string channelProperty = "_Decal" + layer + "MaskChannel";
            int channel = source.HasInteger(channelProperty) ? source.GetInteger(channelProperty) :
                source.HasFloat(channelProperty) ? Mathf.RoundToInt(source.GetFloat(channelProperty)) : layer;
            string mask = prefix + "MaskTex";
            if (channel >= 0 && channel < 4 && CopyPoiyomiLayerTexture(source, "_DecalMask", target, mask, warn))
                SetChannel(target, mask, channel);
            else if (target.HasTexture(mask))
            {
                target.SetTexture(mask, null);
                SyncHibikiTextureSlot(source, "_DecalMask", target, mask);
            }

            string blend = "_DecalBlendType" + suffix;
            if (!source.HasFloat(blend)) continue;
            switch (Mathf.RoundToInt(source.GetFloat(blend)))
            {
                case 0: SetNumber(target, prefix + "Layer_Blend", 0); break;
                case 2: SetNumber(target, prefix + "Layer_Blend", 1); break;
                case 8: SetNumber(target, prefix + "Layer_Blend", 2); break;
                case 6: SetNumber(target, prefix + "Layer_Blend", 3); break;
                default: warn?.Invoke($"Decal {layer + 1} uses a Poiyomi blend mode without a direct Hibiki equivalent."); break;
            }
        }
    }

    static bool CopyPoiyomiLayerTexture(Material source, string from, Material target, string to, Action<string> warn)
    {
        if (!source.HasTexture(from) || !target.HasTexture(to) || !source.GetTexture(from)) return false;
        target.SetTexture(to, source.GetTexture(from));
        target.SetTextureScale(to, source.GetTextureScale(from));
        target.SetTextureOffset(to, source.GetTextureOffset(from));
        SyncHibikiTextureSlot(source, from, target, to);

        if (source.HasVector(from + "Pan") && target.HasVector(to + "_Pan"))
            target.SetVector(to + "_Pan", source.GetVector(from + "Pan"));
        string uvProperty = from + "UV";
        int uv = source.HasInteger(uvProperty) ? source.GetInteger(uvProperty) : UVOf(source, from);
        string slot = to + "_Slot0";
        if (target.HasVector(slot) && uv >= 0 && uv <= 3)
        {
            var state = target.GetVector(slot);
            state.x = uv < 2 ? uv : uv + 2;
            target.SetVector(slot, state);
        }
        else if (uv != 0)
            warn?.Invoke($"{from} uses a UV projection that could not be transferred to {to}.");
        return true;
    }

    void ConvertRamp(Material from, Material to)
    {
        if (!Has(from, "_ToonRamp") || !from.GetTexture("_ToonRamp")) return;
        if (Has(from, "_LightingMode") && from.GetFloat("_LightingMode") != 0) return;
        var ramp = from.GetTexture("_ToonRamp");

        foreach (var slot in new[] { "A", "B", "C", "D" })
        {
            string use = $"_UtilGrad{slot}_UseTexture", tex = $"_UtilGrad{slot}_Tex";
            if (!Has(to, use) || !Has(to, tex) || (to.GetFloat(use) != 0 && to.GetTexture(tex) != ramp)) continue;
            to.SetTexture(tex, ramp);
            SyncHibikiTextureSlot(from, "_ToonRamp", to, tex);
            SetNumber(to, use, 1);
            if (!SetChoice(to, "_ShadeRamp", slot, "Gradient " + slot, "Custom " + slot, "Custom Gradient " + slot, slot))
                Warn(to, $"The toon ramp is in Custom Gradient {slot}. Pick that gradient under Ramp in the Inspector, then press Use Inspector Value.", "_ShadeRamp", slot);
            return;
        }
        Warn(to, "No free Custom Gradient slot for the toon ramp.");
    }

    void ConvertMatcapBlend(Material from, Material to, int layer)
    {
        string source = layer == 1 ? "_Matcap" : "_Matcap2";
        if (!Has(from, source + "Enable") || from.GetFloat(source + "Enable") == 0) return;

        var modes = new[]
        {
            new[] { "Replace", "Replace", "Normal", "Mix" },
            new[] { "Add", "Add", "Additive", "Linear Dodge" },
            new[] { "Multiply", "Multiply" }
        };
        string best = null;
        string[] names = null;
        float weight = 0;
        foreach (var mode in modes)
        {
            var prop = source + mode[0];
            if (Has(from, prop) && from.GetFloat(prop) > weight)
            {
                weight = from.GetFloat(prop);
                best = mode[0];
                names = mode.Skip(1).ToArray();
            }
        }
        if (best == null) return;

        string blend = $"_Matcap{layer}Layer_Blend";
        SetNumber(to, $"_Matcap{layer}Strength", weight);
        if (!SetChoice(to, blend, best, names))
            Warn(to, $"MatCap {layer} uses {best} blending. Set its Blend in the Inspector, then press Use Inspector Value.", blend, best);
    }

    // ---------- Moving textures from UV1-3 to UV0 ----------

    // Every mesh (and submesh) that wears the source material.
    List<KeyValuePair<Mesh, int>> MeshesUsing(Material material)
    {
        IEnumerable<Renderer> renderers = sourceAvatar
            ? sourceAvatar.GetComponentsInChildren<Renderer>(true)
            : Resources.FindObjectsOfTypeAll<Renderer>().Where(r => !EditorUtility.IsPersistent(r) && r.gameObject.scene.IsValid());
        var found = new List<KeyValuePair<Mesh, int>>();
        foreach (var renderer in renderers)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            var filter = skinned ? null : renderer.GetComponent<MeshFilter>();
            var mesh = skinned ? skinned.sharedMesh : filter ? filter.sharedMesh : null;
            if (!mesh) continue;
            var materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                var use = new KeyValuePair<Mesh, int>(mesh, Mathf.Min(i, mesh.subMeshCount - 1));
                if (materials[i] == material && !found.Contains(use)) found.Add(use);
            }
        }
        return found;
    }

    void WarnTexture(Material from, string sourceProp, Material to, string dest, string folder, string message)
    {
        warnings.RemoveAll(w => w.texture && w.prop == dest && w.materials.Contains(to));
        var warning = new ConversionWarning { message = message, texture = true, prop = dest, source = from, sourceProp = sourceProp, folder = folder };
        warning.materials.Add(to);
        warnings.Add(warning);
    }

    // Hibiki reads these textures from UV0, so a texture made for another UV set is redrawn.
    void ConvertUV(Material from, string sourceProp, Material to, string dest, string folder, Mesh chosen)
    {
        int uv = UVOf(from, sourceProp);
        if (uv == 0 || !from.GetTexture(sourceProp)) return;
        var texture = from.GetTexture(sourceProp) as Texture2D;
        if (uv < 0 || uv > 3 || !texture || sourceProp.StartsWith("_DecalTexture"))
        {
            WarnTexture(from, sourceProp, to, dest, folder, $"{sourceProp} uses a mapping that cannot be redrawn automatically. Pick a texture.");
            return;
        }

        var meshes = chosen
            ? Enumerable.Range(0, chosen.subMeshCount).Select(i => new KeyValuePair<Mesh, int>(chosen, i)).ToList()
            : MeshesUsing(from);
        if (meshes.Count == 0)
        {
            WarnTexture(from, sourceProp, to, dest, folder, $"{sourceProp} uses UV{uv}, but no mesh wears {from.name}. Pick its mesh and bake again.");
            return;
        }

        var scale = from.GetTextureScale(sourceProp);
        var offset = from.GetTextureOffset(sourceProp);
        var key = $"{AssetDatabase.GetAssetPath(texture)}|{uv}|{scale}|{offset}|{string.Join(",", meshes.Select(m => m.Key.GetInstanceID() + ":" + m.Value))}";
        if (!bakeCache.TryGetValue(key, out var baked) || !baked)
        {
            string problem;
            baked = Bake(texture, meshes, uv, scale, offset, $"{folder}/Baked/{from.name}_{sourceProp}.png", out bool same, out problem);
            if (same) return;
            if (!baked)
            {
                WarnTexture(from, sourceProp, to, dest, folder, $"{sourceProp} uses UV{uv} and could not be redrawn: {problem}");
                return;
            }
            bakeCache[key] = baked;
            if (problem != null) WarnTexture(from, sourceProp, to, dest, folder, $"{sourceProp} was redrawn from UV{uv}, but {problem}");
        }

        to.SetTexture(dest, baked);
        to.SetTextureScale(dest, Vector2.one);
        to.SetTextureOffset(dest, Vector2.zero);
    }

    static Color32[] ReadPixels(Texture2D texture, out int width, out int height, out string problem)
    {
        problem = null;
        width = height = 0;
        var path = AssetDatabase.GetAssetPath(texture);
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        var extension = Path.GetExtension(path).ToLowerInvariant();

        // Reading the file keeps the exact values, free of import compression.
        if (extension == ".png" || extension == ".jpg" || extension == ".jpeg")
        {
            var raw = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (raw.LoadImage(File.ReadAllBytes(path)))
                {
                    width = raw.width;
                    height = raw.height;
                    return raw.GetPixels32();
                }
            }
            finally { DestroyImmediate(raw); }
        }

        if (importer && importer.textureType == TextureImporterType.NormalMap)
        {
            problem = "normal maps must be PNG or JPG files.";
            return null;
        }
        bool linear = importer && !importer.sRGBTexture;
        var target = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32,
            linear ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
        var previous = RenderTexture.active;
        Graphics.Blit(texture, target);
        RenderTexture.active = target;
        var copy = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false, linear);
        copy.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
        width = copy.width;
        height = copy.height;
        var pixels = copy.GetPixels32();
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(target);
        DestroyImmediate(copy);
        return pixels;
    }

    static int Wrap(int value, int size) => ((value % size) + size) % size;

    static Color32 Texel(Color32[] pixels, int width, int height, int x, int y, bool clamp)
    {
        x = clamp ? Mathf.Clamp(x, 0, width - 1) : Wrap(x, width);
        y = clamp ? Mathf.Clamp(y, 0, height - 1) : Wrap(y, height);
        return pixels[y * width + x];
    }

    static Color32 Sample(Color32[] pixels, int width, int height, Vector2 uv, bool clamp)
    {
        float x = uv.x * width - 0.5f, y = uv.y * height - 0.5f;
        int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
        float fx = x - x0, fy = y - y0;
        return Color32.Lerp(
            Color32.Lerp(Texel(pixels, width, height, x0, y0, clamp), Texel(pixels, width, height, x0 + 1, y0, clamp), fx),
            Color32.Lerp(Texel(pixels, width, height, x0, y0 + 1, clamp), Texel(pixels, width, height, x0 + 1, y0 + 1, clamp), fx), fy);
    }

    // Draws the texture as laid out on UV0, looking up each pixel through the other UV set.
    // Returns null with same = true when the two sets match and nothing needs doing.
    static Texture2D Bake(Texture2D texture, List<KeyValuePair<Mesh, int>> meshes, int channel,
        Vector2 scale, Vector2 offset, string assetPath, out bool same, out string problem)
    {
        same = true;
        var sets = new List<(Mesh mesh, int sub, List<Vector2> from, List<Vector2> to)>();
        foreach (var use in meshes)
        {
            var to = new List<Vector2>();
            var from = new List<Vector2>();
            use.Key.GetUVs(0, to);
            use.Key.GetUVs(channel, from);
            if (to.Count != use.Key.vertexCount || from.Count != use.Key.vertexCount)
            {
                same = false;
                problem = $"{use.Key.name} has no UV{channel}.";
                return null;
            }
            foreach (var index in use.Key.GetTriangles(use.Value))
                if ((to[index] - from[index]).sqrMagnitude > 0.000001f) { same = false; break; }
            sets.Add((use.Key, use.Value, from, to));
        }
        problem = null;
        if (same) return null;

        var source = ReadPixels(texture, out int width, out int height, out problem);
        if (source == null) return null;
        bool clamp = texture.wrapMode == TextureWrapMode.Clamp;
        int outWidth = Mathf.Min(width, 4096), outHeight = Mathf.Min(height, 4096);
        var result = new Color32[outWidth * outHeight];
        var covered = new bool[result.Length];
        for (int y = 0; y < outHeight; y++)
            for (int x = 0; x < outWidth; x++)
                result[y * outWidth + x] = Sample(source, width, height,
                    Vector2.Scale(new Vector2((x + 0.5f) / outWidth, (y + 0.5f) / outHeight), scale) + offset, clamp);

        int drawn = 0, clashes = 0;
        var size = new Vector2(outWidth, outHeight);
        foreach (var set in sets)
        {
            var triangles = set.mesh.GetTriangles(set.sub);
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int i0 = triangles[t], i1 = triangles[t + 1], i2 = triangles[t + 2];
                Vector2 a = Vector2.Scale(set.to[i0], size), b = Vector2.Scale(set.to[i1], size), c = Vector2.Scale(set.to[i2], size);
                float area = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
                if (Mathf.Abs(area) < 0.000001f) continue;
                var low = Vector2.Min(a, Vector2.Min(b, c));
                var high = Vector2.Max(a, Vector2.Max(b, c));
                if (high.x - low.x > outWidth * 4 || high.y - low.y > outHeight * 4) continue;

                for (int y = Mathf.FloorToInt(low.y); y <= Mathf.CeilToInt(high.y); y++)
                    for (int x = Mathf.FloorToInt(low.x); x <= Mathf.CeilToInt(high.x); x++)
                    {
                        float px = x + 0.5f, py = y + 0.5f;
                        float w0 = ((b.y - c.y) * (px - c.x) + (c.x - b.x) * (py - c.y)) / area;
                        float w1 = ((c.y - a.y) * (px - c.x) + (a.x - c.x) * (py - c.y)) / area;
                        float w2 = 1 - w0 - w1;
                        if (w0 < -0.001f || w1 < -0.001f || w2 < -0.001f) continue;

                        var uv = set.from[i0] * w0 + set.from[i1] * w1 + set.from[i2] * w2;
                        var color = Sample(source, width, height, Vector2.Scale(uv, scale) + offset, clamp);
                        int index = Wrap(y, outHeight) * outWidth + Wrap(x, outWidth);
                        if (covered[index])
                        {
                            var old = result[index];
                            if (Mathf.Abs(old.r - color.r) + Mathf.Abs(old.g - color.g) + Mathf.Abs(old.b - color.b) + Mathf.Abs(old.a - color.a) > 48)
                                clashes++;
                        }
                        else drawn++;
                        covered[index] = true;
                        result[index] = color;
                    }
            }
        }

        // Spread the edges outward so seams do not show at a distance.
        for (int pass = 0; pass < 8; pass++)
        {
            var before = (bool[])covered.Clone();
            for (int i = 0; i < result.Length; i++)
            {
                if (before[i]) continue;
                int x = i % outWidth;
                int n = x > 0 && before[i - 1] ? i - 1
                    : x < outWidth - 1 && before[i + 1] ? i + 1
                    : i >= outWidth && before[i - outWidth] ? i - outWidth
                    : i + outWidth < result.Length && before[i + outWidth] ? i + outWidth : -1;
                if (n < 0) continue;
                result[i] = result[n];
                covered[i] = true;
            }
        }

        if (clashes > drawn / 50) problem = "parts of the mesh share the same UV0 space, so some areas may be wrong.";

        var output = new Texture2D(outWidth, outHeight, TextureFormat.RGBA32, false);
        output.SetPixels32(result);
        output.Apply();
        EnsureAssetFolderExists(Path.GetDirectoryName(assetPath).Replace('\\', '/'));
        File.WriteAllBytes(assetPath, output.EncodeToPNG());
        DestroyImmediate(output);
        AssetDatabase.ImportAsset(assetPath);

        var original = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) as TextureImporter;
        var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
        if (original && importer)
        {
            var settings = new TextureImporterSettings();
            original.ReadTextureSettings(settings);
            importer.SetTextureSettings(settings);
            importer.maxTextureSize = original.maxTextureSize;
            importer.textureCompression = original.textureCompression;
            importer.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
    }

    // A texture this tool redrew for UV0 counts as a match for its source.
    static bool IsRedrawn(Material m, string dest, string sourceProp)
    {
        var path = AssetDatabase.GetAssetPath(m.GetTexture(dest));
        return !string.IsNullOrEmpty(path) && path.Contains("/Baked/") && path.EndsWith(sourceProp + ".png");
    }

    // ---------- Warnings ----------

    void Resolve(ConversionWarning warning, int value)
    {
        foreach (var m in warning.materials.Where(x => x))
        {
            Undo.RecordObject(m, "Set material option");
            SetNumber(m, warning.prop, value);
            EditorUtility.SetDirty(m);
        }
        var first = warning.materials.FirstOrDefault(x => x);
        if (first) EditorPrefs.SetInt(EnumKey(first, warning.prop, warning.choice), value);
        warnings.Remove(warning);
        InvalidateRows();
        Repaint();
    }

    void DrawWarnings()
    {
        warnings.RemoveAll(w => !w.materials.Any(m => m));
        if (warnings.Count == 0) return;
        GUILayout.Label($"Needs your input ({warnings.Count})", EditorStyles.boldLabel);
        foreach (var warning in warnings.ToList())
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var first = warning.materials.First(m => m);
                var names = string.Join(", ", warning.materials.Where(m => m).Select(m => m.name));
                EditorGUILayout.HelpBox($"{names}\n{warning.message}", MessageType.Warning);

                if (warning.texture && Has(first, warning.prop))
                {
                    EditorGUI.BeginChangeCheck();
                    var picked = (Texture)EditorGUILayout.ObjectField("Texture", first.GetTexture(warning.prop), typeof(Texture), false, GUILayout.Height(18));
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(first, "Pick texture");
                        first.SetTexture(warning.prop, picked);
                        EditorUtility.SetDirty(first);
                        InvalidateRows();
                    }
                    warning.mesh = (Mesh)EditorGUILayout.ObjectField("Mesh", warning.mesh, typeof(Mesh), false);
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (warning.choice != null && Has(first, warning.prop))
                    {
                        warning.typed = EditorGUILayout.IntField(warning.typed, GUILayout.Width(40));
                        if (GUILayout.Button("Set Number")) EditorApplication.delayCall += () => Resolve(warning, warning.typed);
                        if (GUILayout.Button("Use Inspector Value"))
                            EditorApplication.delayCall += () => Resolve(warning, Mathf.RoundToInt(float.Parse(Read(first, warning.prop), CultureInfo.InvariantCulture)));
                    }
                    if (warning.texture && GUILayout.Button("Bake Again"))
                        EditorApplication.delayCall += () =>
                        {
                            warnings.Remove(warning);
                            bakeCache.Clear();
                            ConvertUV(warning.source, warning.sourceProp, first, warning.prop, warning.folder, warning.mesh);
                            EditorUtility.SetDirty(first);
                            InvalidateRows();
                            Repaint();
                        };
                    if (GUILayout.Button("Open Inspector")) EditorUtility.OpenPropertyEditor(first);
                    if (GUILayout.Button("Dismiss")) EditorApplication.delayCall += () => { warnings.Remove(warning); Repaint(); };
                }
            }
        }
    }

    // ---------- Applying to the test avatar ----------

    string ConversionFolder()
    {
        string slug = selectedTargetShader
            ? string.Concat(selectedTargetShader.name.Select(c => char.IsLetterOrDigit(c) ? c : '_')).Trim('_') : "";
        if (string.IsNullOrEmpty(slug)) slug = "TargetShader";
        return NormalizeAssetFolder(exportFolderAssetPath) + "/" + slug;
    }

    static ExportedMatRecord[] ReadManifest(string folder)
    {
        var path = folder + "/conversion_manifest.json";
        var manifest = File.Exists(path) ? JsonUtility.FromJson<ConversionExportManifest>(File.ReadAllText(path)) : null;
        return manifest?.materials ?? new ExportedMatRecord[0];
    }

    // Puts the materials from the latest export on the test avatar, making one if needed.
    void ApplyToTestAvatar()
    {
        if (!sourceAvatar) return;
        var latest = new Dictionary<string, Material>();
        foreach (var record in ReadManifest(ConversionFolder()))
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(record.exportedMaterialPath);
            if (m && !string.IsNullOrEmpty(record.sourceGuid)) latest[record.sourceGuid] = m;
        }

        if (!targetAvatar || targetAvatar == sourceAvatar) MakeCopy();
        var missing = new SortedSet<string>();
        int slots = 0;
        foreach (var source in sourceAvatar.GetComponentsInChildren<Renderer>(true))
        {
            var renderer = Counterpart(source);
            if (!renderer) continue;
            var from = source.sharedMaterials;
            var materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < from.Length && i < materials.Length; i++)
            {
                if (!from[i] || from[i].shader == selectedTargetShader) continue;
                if (!latest.TryGetValue(SourceId(from[i]), out var replacement) && IsHibikiShader(selectedTargetShader))
                    replacement = FindHibiki(from[i]);
                if (!replacement) { missing.Add(from[i].name); continue; }
                materials[i] = replacement;
                changed = true;
                slots++;
            }
            if (!changed) continue;
            Undo.RecordObject(renderer, "Apply converted materials");
            renderer.sharedMaterials = materials;
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        }

        if (tab == Tab.Avatars)
        {
            BuildPairs();
            Select(0);
        }
        var message = $"Applied {slots} material slots to {targetAvatar.name}.";
        if (missing.Count > 0) message += "\n\nNot converted yet:\n" + string.Join("\n", missing);
        EditorUtility.DisplayDialog("Keegans Material Compare", message, "OK");
        Repaint();
    }

    static string SourceId(Material m)
    {
        if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string guid, out long id)) return m.name;
        return guid + ":" + id;
    }

    [System.Serializable] class ShaderPropertyRecord { public string name, label, type; }
    [System.Serializable] class ShaderRecord { public string shader, path; public string[] keywords; public ShaderPropertyRecord[] properties; }
    [System.Serializable] class ShaderDictionary { public string builtAtUtc; public ShaderRecord[] shaders; }

    // Logs the keywords and properties of every shader in the project.
    // The hand-edited ShaderNamespaceDictionary.json is left alone.
    void BuildDictionary()
    {
        RefreshShaderList();
        var records = new List<ShaderRecord>();
        var text = new StringBuilder();
        var failed = new List<string>();
        try
        {
            for (int n = 0; n < cachedProjectShaders.Count; n++)
            {
                var shader = cachedProjectShaders[n];
                if (!shader) continue;
                if (EditorUtility.DisplayCancelableProgressBar("Build Dictionary", shader.name, (float)n / cachedProjectShaders.Count))
                    return;
                try
                {
                    var record = new ShaderRecord
                    {
                        shader = shader.name,
                        path = AssetDatabase.GetAssetPath(shader),
                        keywords = shader.keywordSpace.keywordNames.OrderBy(k => k).ToArray(),
                        properties = Enumerable.Range(0, shader.GetPropertyCount()).Select(i => new ShaderPropertyRecord
                        {
                            name = shader.GetPropertyName(i),
                            label = shader.GetPropertyDescription(i),
                            type = shader.GetPropertyType(i).ToString()
                        }).ToArray()
                    };
                    records.Add(record);
                    text.AppendLine($"=== {record.shader} ({record.keywords.Length} keywords) ===");
                    foreach (var keyword in record.keywords) text.AppendLine(keyword);
                    text.AppendLine();
                }
                catch (Exception e)
                {
                    failed.Add($"{shader.name}: {e.Message}");
                }
            }

            var folder = Path.Combine("ShaderCompare", "Dictionary");
            Directory.CreateDirectory(folder);
            foreach (var problem in failed) text.AppendLine("FAILED " + problem);
            var logPath = Path.Combine(folder, "shader_keywords.txt");
            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(logPath, text.ToString(), utf8);
            var dictionary = new ShaderDictionary { builtAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), shaders = records.ToArray() };
            File.WriteAllText(Path.Combine(folder, "shader_dictionary.json"), JsonUtility.ToJson(dictionary, true), utf8);
            Debug.Log($"Build Dictionary: logged {records.Count} shaders, {failed.Count} failed. {logPath}");
            EditorUtility.RevealInFinder(logPath);
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }
    }

    void Export()
    {
        var folder = Path.Combine("ShaderCompare", original.name);
        Directory.CreateDirectory(folder);

        File.WriteAllText(Path.Combine(folder, "settings.txt"), FormatSettingsLog());

        if (target || WholeAvatar || SpherePreview)
        {
            Bounds bounds = Frame();
            Setup(bounds);
            SaveImage(bounds, false, Path.Combine(folder, "original.png"));
            if (TwoPreviews) SaveImage(bounds, true, Path.Combine(folder, "hibiki.png"));
        }
        EditorUtility.RevealInFinder(Path.Combine(folder, "settings.txt"));
    }

    string FormatSettingsLog()
    {
        string targetShaderName = converted && converted.shader ? converted.shader.name : (selectedTargetShader ? selectedTargetShader.name : "<none>");
        var text = new StringBuilder($"Original: {original.name} ({original.shader.name})\nTarget Shader: {targetShaderName}\n");
        var source = original.shader;
        for (int i = 0; i < source.GetPropertyCount(); i++)
        {
            var name = source.GetPropertyName(i);
            if (IsDefault(name)) continue;
            var dest = TargetName(name, converted);
            text.Append($"{name} = {Read(original, name)} -> ");
            text.AppendLine(converted && Has(converted, dest) ? $"{dest} = {Read(converted, dest)}" : "UNMATCHED");
        }

        var shader = converted && converted.shader ? converted.shader : selectedTargetShader;
        if (shader != null)
        {
            text.AppendLine("\nAll target shader settings:");
            for (int i = 0; i < shader.GetPropertyCount(); i++)
                text.AppendLine($"{shader.GetPropertyName(i)} | {shader.GetPropertyDescription(i)}");
        }
        if (converted)
        {
            text.AppendLine("\nEnabled keywords on converted material:");
            foreach (var keyword in converted.shaderKeywords.OrderBy(k => k)) text.AppendLine(keyword);
        }
        return text.ToString();
    }

    void SaveImage(Bounds bounds, bool useConverted, string path)
    {
        preview.BeginStaticPreview(new Rect(0, 0, 800, 800));
        Submit(bounds, useConverted);
        preview.camera.Render();
        var image = preview.EndStaticPreview();
        File.WriteAllBytes(path, image.EncodeToPNG());
        DestroyImmediate(image);
    }

    void LoadChanges()
    {
        if (!CanWrite(converted)) return;
        var path = EditorUtility.OpenFilePanel("Changes for the converted material", "", "json");
        if (string.IsNullOrEmpty(path)) return;
        var file = JsonUtility.FromJson<ChangeFile>(File.ReadAllText(path));
        if (file?.changes == null) return;

        var valid = file.changes.Where(c => Has(converted, c.property)).ToList();
        var summary = string.Join("\n", valid.Take(30).Select(c => $"{c.property}: {Read(converted, c.property)} -> {c.value}"));
        if (valid.Count > 30) summary += $"\n...and {valid.Count - 30} more";
        if (!EditorUtility.DisplayDialog($"Apply {valid.Count} changes to {converted.name}?", summary, "Apply", "Cancel")) return;

        Undo.RecordObject(converted, "Apply material changes");
        foreach (var c in valid)
        {
            if (!Write(converted, c.property, c.value)) Debug.LogWarning($"Could not set {c.property} to {c.value}");
            else SyncToggle(converted, c.property);
        }
        EditorUtility.SetDirty(converted);
        InvalidateRows();
    }
}




