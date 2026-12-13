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
    bool wholeAvatar = true;
    Vector2 pan;
    Vector2 orbit = new Vector2(180, 0), scroll;
    float zoom = 1f;
    string search = "";
    string shaderFilter = "";
    bool hideMatched, hideUnused, hideDefaults, hideFallbacks, hideIgnored, hideNoMatch, showPreview, showNames, useSmartFallback, sceneLighting;
    bool openAvatarFoldout = true;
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

    GUIStyle _sectionHeaderStyle;
    GUIStyle SectionHeaderStyle => _sectionHeaderStyle ??= new GUIStyle(EditorStyles.toolbar)
    {
        fixedHeight = 22
    };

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
        openAvatarFoldout = Pref("fold.avatar", true);
        openShaderFoldout = Pref("fold.shader", true);
        openSettingsFoldout = Pref("fold.settings", false);
        previewHeight = EditorPrefs.GetFloat("MatCompare.previewHeight", 240);
        exportFolderAssetPath = EditorPrefs.GetString("MatCompare.exportFolder", "Assets/ShaderCompare/ExportedMaterials");

        var savedShaderName = EditorPrefs.GetString("MatCompare.targetShader", DefaultHibikiShaderName);
        selectedTargetShader = Shader.Find(savedShaderName) ?? FindHibikiToonShader();

        RefreshShaderList();
        LoadDictionary();
    }

    static bool Pref(string key, bool fallback) => EditorPrefs.GetBool("MatCompare." + key, fallback);

    void SetPrefBool(string key, bool val) => EditorPrefs.SetBool("MatCompare." + key, val);

    void OnDisable()
    {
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

        DrawHeaderFoldouts();

        if (WholeAvatar)
        {
            if (Event.current.type == EventType.Layout && original && (converted || selectedTargetShader)) BuildRowsIfDirty();
            DrawActionStrip();
            if (showPreview) DrawPreviews();
            if (original && (converted || selectedTargetShader)) DrawProperties();
            else EditorGUILayout.HelpBox("Comparing avatars side by side. Select a Material pair, choose a Target Shader, or assign Original and Converted materials.", MessageType.Info);
            DrawBottomSettingsPanel();
            return;
        }

        if (!original || (!converted && !selectedTargetShader))
        {
            EditorGUILayout.HelpBox("Assign Original material and a Target Shader (or Converted material), or assign Source and Target avatars.", MessageType.Info);
            DrawBottomSettingsPanel();
            return;
        }

        if (Event.current.type == EventType.Layout) BuildRowsIfDirty();

        DrawActionStrip();
        if (showPreview && (target || WholeAvatar)) DrawPreviews();
        DrawProperties();
        DrawBottomSettingsPanel();
    }

    void DrawHeaderFoldouts()
    {
        EditorGUIUtility.labelWidth = 110;

        EditorGUI.BeginChangeCheck();
        openAvatarFoldout = EditorGUILayout.Foldout(openAvatarFoldout, "Avatars & Material Slots", true, EditorStyles.foldoutHeader);
        if (EditorGUI.EndChangeCheck())
            SetPrefBool("fold.avatar", openAvatarFoldout);

        if (openAvatarFoldout)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUI.BeginChangeCheck();
                sourceAvatar = (GameObject)EditorGUILayout.ObjectField("Source Avatar", sourceAvatar, typeof(GameObject), true);
                bool sourceChanged = EditorGUI.EndChangeCheck();

                EditorGUI.BeginChangeCheck();
                targetAvatar = (GameObject)EditorGUILayout.ObjectField("Target Avatar", targetAvatar, typeof(GameObject), true);
                bool targetChanged = EditorGUI.EndChangeCheck();

                if (sourceChanged || targetChanged)
                    EditorApplication.delayCall += () => { BuildPairs(); Select(0); Repaint(); };

                if (sourceAvatar)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (!targetAvatar && GUILayout.Button("Create Test Copy", EditorStyles.miniButton))
                            EditorApplication.delayCall += MakeCopy;
                        if (targetAvatar && GUILayout.Button("Assign Hibiki Mats", EditorStyles.miniButton))
                            EditorApplication.delayCall += FillTarget;
                        if (GUILayout.Button("Rescan", EditorStyles.miniButton, GUILayout.Width(64)))
                            EditorApplication.delayCall += () => { BuildPairs(); Select(0); Repaint(); };
                    }

                    if (pairs.Count > 0)
                    {
                        var names = pairs.Select((x, i) =>
                        {
                            var dst = OnTarget(x) ?? x.to;
                            var dstLabel = dst ? dst.name : (selectedTargetShader ? selectedTargetShader.name : "none");
                            return $"{i + 1}. {x.renderer.name} [{x.slot}]: {(x.from ? x.from.name : "missing")} -> {dstLabel}";
                        }).ToArray();
                        EditorGUI.BeginChangeCheck();
                        int choice = EditorGUILayout.Popup("Material Slot", selected, names);
                        if (EditorGUI.EndChangeCheck())
                            EditorApplication.delayCall += () => { Select(choice); Repaint(); };
                    }
                }
            }
        }

        EditorGUI.BeginChangeCheck();
        openShaderFoldout = EditorGUILayout.Foldout(openShaderFoldout, "Materials, Target Shader & Export", true, EditorStyles.foldoutHeader);
        if (EditorGUI.EndChangeCheck())
            SetPrefBool("fold.shader", openShaderFoldout);

        if (openShaderFoldout)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUI.BeginChangeCheck();
                original = (Material)EditorGUILayout.ObjectField("Original Mat", original, typeof(Material), false);
                converted = (Material)EditorGUILayout.ObjectField("Converted Mat", converted, typeof(Material), false);
                target = (Renderer)EditorGUILayout.ObjectField("Scene Renderer", target, typeof(Renderer), true);
                if (EditorGUI.EndChangeCheck())
                {
                    hasCachedBounds = false;
                    InvalidateRows();
                }

                DrawShaderPicker();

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
                                string rel = "Assets" + normPicked.Substring(dataPath.Length);
                                exportFolderAssetPath = string.IsNullOrEmpty(rel) ? "Assets/ShaderCompare/ExportedMaterials" : rel;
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
        }

        EditorGUIUtility.labelWidth = 0;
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

    void DrawBottomSettingsPanel()
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUI.BeginChangeCheck();
            openSettingsFoldout = EditorGUILayout.Foldout(
                openSettingsFoldout,
                $"Settings & Filters  |  Differs: {counts[(int)Status.Differs]}  NoMatch: {counts[(int)Status.NoMatch]}  Matched: {counts[(int)Status.Matched]}  Shown: {rows.Count}",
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

                if (GUILayout.Button("Reload Dict", EditorStyles.miniButton, GUILayout.Width(74)))
                    LoadDictionary();
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUIUtility.labelWidth = 82;
                var nextFilter = EditorGUILayout.TextField("Shader Filter", shaderFilter);
                if (nextFilter != shaderFilter) shaderFilter = nextFilter;
                EditorGUIUtility.labelWidth = 0;

                if (GUILayout.Button("Refresh Shaders", EditorStyles.miniButton, GUILayout.Width(96)))
                    RefreshShaderList();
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
            using (new EditorGUI.DisabledScope(!CanCopyAndExport()))
            {
                if (GUILayout.Button("Copy & Export Mats", EditorStyles.toolbarButton, GUILayout.Width(116)))
                    EditorApplication.delayCall += CopyAndExportMaterials;
            }
            if (GUILayout.Button("Inspectors", EditorStyles.toolbarButton, GUILayout.Width(72)))
            {
                if (original) EditorUtility.OpenPropertyEditor(original);
                if (converted) EditorUtility.OpenPropertyEditor(converted);
            }
            if (original && (converted || selectedTargetShader) && GUILayout.Button("Export Bundle", EditorStyles.toolbarButton, GUILayout.Width(86)))
                Export();
            if ((original || pairs.Count > 0) && GUILayout.Button("Export Issues", EditorStyles.toolbarButton, GUILayout.Width(86)))
                ExportIssues();
            if (converted && GUILayout.Button("Load Changes", EditorStyles.toolbarButton, GUILayout.Width(86)))
                EditorApplication.delayCall += LoadChanges;

            GUILayout.Space(6);
            EditorGUI.BeginChangeCheck();
            search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField, GUILayout.MinWidth(110));
            if (EditorGUI.EndChangeCheck()) InvalidateRows();
        }
    }

    bool CanCopyAndExport()
    {
        if (selectedTargetShader == null) return false;
        if (original != null) return true;
        return sourceAvatar != null && pairs.Count > 0;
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
        if (sourceAvatar != null && pairs.Count > 0)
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
        Material firstCreated = null;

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
            int propCount = srcShader.GetPropertyCount();
            for (int i = 0; i < propCount; i++)
            {
                string srcProp = srcShader.GetPropertyName(i);
                var propType = srcShader.GetPropertyType(i);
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

                if (Group(propType) != Group(TypeOf(newMat, mapped)))
                {
                    withheldList.Add($"{srcProp} -> {mapped} (type mismatch)");
                    continue;
                }

                if (Write(newMat, mapped, Read(srcMat, srcProp)))
                {
                    if (isTex)
                    {
                        newMat.SetTextureScale(mapped, srcMat.GetTextureScale(srcProp));
                        newMat.SetTextureOffset(mapped, srcMat.GetTextureOffset(srcProp));
                    }
                    movedList.Add($"{srcProp} -> {mapped}");
                }
                else
                {
                    withheldList.Add($"{srcProp} -> {mapped} (write skipped)");
                }
            }

            AssetDatabase.CreateAsset(newMat, destAssetPath);
            if (firstCreated == null) firstCreated = newMat;

            records.Add(new ExportedMatRecord
            {
                sourceMaterial = srcMat.name,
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

        var manifest = new ConversionExportManifest
        {
            exportedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            exportFolder = targetFolder,
            targetShader = selectedTargetShader.name,
            copiedMaterialCount = records.Count,
            materials = records.ToArray()
        };

        string fullManifestPath = Path.Combine(Directory.GetCurrentDirectory(), targetFolder.Replace('/', Path.DirectorySeparatorChar), "conversion_manifest.json");
        File.WriteAllText(fullManifestPath, JsonUtility.ToJson(manifest, true), new UTF8Encoding(false));

        if (firstCreated != null && original != null && records.Any(r => r.sourceMaterial == original.name))
        {
            converted = firstCreated;
            InvalidateRows();
        }

        EditorUtility.RevealInFinder(fullManifestPath);
        EditorUtility.DisplayDialog(
            "Copy & Export Materials",
            $"Copied {records.Count} material(s) to:\n{targetFolder}\n\nTarget Shader: {selectedTargetShader.name}",
            "OK");
    }

    string ResolveTargetPropertyForShader(string srcProp, ShaderPropertyType propType, Material targetMat)
    {
        if (overrides.TryGetValue(srcProp, out var ov) && !string.IsNullOrWhiteSpace(ov))
            return ov.Trim();
        if (map.TryGetValue(srcProp, out var mapped) && Has(targetMat, mapped))
            return mapped;
        if (Has(targetMat, srcProp))
            return srcProp;
        if (useSmartFallback && propType != ShaderPropertyType.Texture)
        {
            var smart = FindSmartSuggestion(srcProp, srcProp, propType);
            if (smart != null && Has(targetMat, smart.TargetProperty))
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

    static bool IsHibiki(Material m) => m && m.shader && m.shader.name.StartsWith("Hibiki");

    static Material FindHibiki(Material from)
    {
        if (!from) return null;
        var folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(from));
        Material fallback = null;
        foreach (var guid in AssetDatabase.FindAssets($"{from.name} t:Material"))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!m || !m.shader || m == from) continue;
            if (m.name != from.name && m.name != from.name + "_Toon" && !m.name.StartsWith(from.name + "_")) continue;
            if (!string.IsNullOrEmpty(folder) && Path.GetDirectoryName(path) == folder) return m;
            if (fallback == null) fallback = m;
        }
        return fallback;
    }

    Renderer Counterpart(Renderer source)
    {
        if (!targetAvatar || !source) return null;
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
        if (!sourceAvatar) return;
        var seen = new HashSet<string>();
        foreach (var renderer in sourceAvatar.GetComponentsInChildren<Renderer>(true))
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
        converted = current ? current : (pair.to ? pair.to : FindHibiki(pair.from));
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

    void FillTarget()
    {
        if (!sourceAvatar || !targetAvatar || targetAvatar == sourceAvatar)
        {
            EditorUtility.DisplayDialog("Keegans Material Compare", "Pick a target avatar that is different from the source.", "OK");
            return;
        }
        var found = new Dictionary<Material, Material>();
        var missing = new SortedSet<string>();
        int slots = 0, already = 0;
        foreach (var renderer in targetAvatar.GetComponentsInChildren<Renderer>(true))
        {
            var materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                var current = materials[i];
                if (!current) continue;
                if (IsHibiki(current)) { already++; continue; }
                if (!found.TryGetValue(current, out var hibiki)) found[current] = hibiki = FindHibiki(current);
                if (hibiki) { materials[i] = hibiki; changed = true; slots++; }
                else missing.Add(current.name);
            }
            if (!changed) continue;
            Undo.RecordObject(renderer, "Assign Hibiki materials");
            renderer.sharedMaterials = materials;
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        }
        var message = $"Assigned {slots} material slots. {already} were already Hibiki.";
        if (missing.Count > 0) message += "\n\nStill need converting:\n" + string.Join("\n", missing);
        EditorUtility.DisplayDialog("Keegans Material Compare", message, "OK");
        InvalidateRows();
        Repaint();
    }

    bool WholeAvatar => wholeAvatar && sourceAvatar && targetAvatar;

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
        if (hasCachedBounds) return cachedBounds;
        var list = WholeAvatar
            ? sourceAvatar.GetComponentsInChildren<Renderer>().Where(r => r.enabled).ToArray()
            : new[] { target };
        var root = RootOf(WholeAvatar ? sourceAvatar : null, target);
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
            if (sourceAvatar && targetAvatar && target)
            {
                EditorGUI.BeginChangeCheck();
                wholeAvatar = GUILayout.Toggle(wholeAvatar, "Whole Avatar", EditorStyles.miniButton, GUILayout.Width(96));
                if (EditorGUI.EndChangeCheck()) hasCachedBounds = false;
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label("Drag: Orbit/Pan  |  Scroll: Zoom", EditorStyles.miniLabel);
        }

        var area = GUILayoutUtility.GetRect(100, previewHeight, GUILayout.ExpandWidth(true));
        if (!target && !WholeAvatar) return;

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

        float paneW = Mathf.Max(1f, area.width / 2f - 2f);
        var left = new Rect(area.x, area.y, paneW, area.height);
        var right = new Rect(left.xMax + 4f, area.y, paneW, area.height);
        Draw(left, false);
        Draw(right, true);
        GUI.Label(new Rect(left.x + 6, left.y + 4, 260, 20), WholeAvatar ? sourceAvatar.name : "Original", EditorStyles.whiteBoldLabel);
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
        var avatar = WholeAvatar ? (useConverted ? targetAvatar : sourceAvatar) : null;
        var list = avatar
            ? avatar.GetComponentsInChildren<Renderer>().Where(r => r.enabled).ToArray()
            : new[] { target };
        var root = RootOf(avatar, target);
        var toRoot = Matrix4x4.TRS(root.position, root.rotation, Vector3.one).inverse;
        var turn = Quaternion.Euler(-orbit.y, -orbit.x + 180, 0);
        var view = Matrix4x4.Rotate(turn) * Matrix4x4.Translate(-bounds.center) * toRoot;

        foreach (var renderer in list)
        {
            var mesh = MeshOf(renderer);
            if (!mesh) continue;
            var world = renderer is SkinnedMeshRenderer
                ? Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one)
                : renderer.transform.localToWorldMatrix;
            var materials = renderer.sharedMaterials;
            for (int i = 0; i < mesh.subMeshCount && i < materials.Length; i++)
            {
                var m = materials[i];
                if (!avatar && (m == original || m == converted)) m = useConverted ? converted : original;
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

    bool HasExplicitMap(string source) =>
        overrides.ContainsKey(source) || map.ContainsKey(source);

    string TargetName(string source, Material referenceTarget = null)
    {
        if (overrides.TryGetValue(source, out var chosen)) return chosen;
        if (referenceTarget != null)
        {
            if (map.TryGetValue(source, out var mapped) && Has(referenceTarget, mapped)) return mapped;
            if (Has(referenceTarget, source)) return source;
        }
        else if (selectedTargetShader != null)
        {
            int mIdx = map.TryGetValue(source, out var mapped) ? selectedTargetShader.FindPropertyIndex(mapped) : -1;
            if (mIdx >= 0) return mapped;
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
        EditorGUI.BeginChangeCheck();
        var value = ValueField(converted, dest);
        if (!EditorGUI.EndChangeCheck()) return;

        var type = TypeOf(converted, dest);
        Undo.RecordObject(converted, "Edit material setting");
        if (type == ShaderPropertyType.Texture) converted.SetTexture(dest, (Texture)value);
        else if (type == ShaderPropertyType.Color) converted.SetColor(dest, (Color)value);
        else if (type == ShaderPropertyType.Vector) converted.SetVector(dest, (Vector4)value);
        else if (type == ShaderPropertyType.Int) converted.SetInteger(dest, (int)value);
        else converted.SetFloat(dest, (float)value);
        EditorUtility.SetDirty(converted);
        InvalidateRows();
    }

    static string Section(string n)
    {
        if (n.StartsWith("_Outline")) return "Outline";
        if (n.StartsWith("_Shadow")) return "Shadows";
        if (n.StartsWith("_Rim")) return "Rim light";
        if (n.StartsWith("_MatCap")) return "MatCap";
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
        if (!Same(Read(original, name), Read(converted, dest))) return Status.Differs;
        if (TypeOf(original, name) == ShaderPropertyType.Texture && original.GetTexture(name) &&
            (original.GetTextureScale(name) != converted.GetTextureScale(dest) ||
             original.GetTextureOffset(name) != converted.GetTextureOffset(dest)))
            return Status.Differs;
        return Status.Matched;
    }

    string IgnoreKey => "MatCompare.ignored." + original.shader.name;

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
            var label = Label(shader, i);
            var propType = shader.GetPropertyType(i);
            if (search.Length > 0 && (name + " " + label).IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (hideFallbacks && (name == "_BaseColor" || name == "_BaseMap" || name == "_BaseColorMap")) continue;
            bool featOff = FeatureOff(name);
            bool isDef = IsDefault(name);
            if (hideUnused && featOff) continue;
            if (hideDefaults && isDef) continue;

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
        float half = Mathf.Max(140f, (position.width - 104) / 2f);
        using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
        {
            GUILayout.Label($"Source: {original.shader.name}", EditorStyles.miniBoldLabel, GUILayout.Width(half + 52));
            GUILayout.Label($"Target: {targetShaderLabel}", EditorStyles.miniBoldLabel);
        }

        scroll = EditorGUILayout.BeginScrollView(scroll);
        if (rows.Count == 0)
            EditorGUILayout.HelpBox("No properties match the active filter board.", MessageType.Info);

        foreach (var section in rows.GroupBy(r => r.section))
        {
            bool open = !collapsed.Contains(section.Key);
            using (new EditorGUILayout.HorizontalScope(SectionHeaderStyle))
            {
                bool now = EditorGUILayout.Foldout(open, $"{section.Key} ({section.Count()})", true);
                if (now != open) { if (now) collapsed.Remove(section.Key); else collapsed.Add(section.Key); }
                if (converted && GUILayout.Button("Copy Differing", EditorStyles.toolbarButton, GUILayout.Width(96)))
                {
                    var list = section.Where(r => r.status == Status.Differs && Compatible(r.name, r.dest)).ToList();
                    var title = section.Key;
                    EditorApplication.delayCall += () => CopyMany(title, list);
                }
            }
            if (!open) continue;
            foreach (var row in section) DrawRow(row, half);
        }
        EditorGUILayout.EndScrollView();
    }

    void DrawRow(Row row, float half)
    {
        if (!Has(original, row.name)) return;
        var dest = row.dest;
        bool exists = converted && Has(converted, dest);
        bool canCopy = converted && Compatible(row.name, dest);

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
                else EditorGUILayout.LabelField("Value", converted ? "no matching setting" : "export/assign converted mat");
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
        if (!converted || !Compatible(source, dest)) return;
        Undo.RecordObject(converted, "Copy material setting");
        Write(converted, dest, Read(original, source));
        if (TypeOf(original, source) == ShaderPropertyType.Texture)
        {
            converted.SetTextureScale(dest, original.GetTextureScale(source));
            converted.SetTextureOffset(dest, original.GetTextureOffset(source));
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

    void ExportIssues()
    {
        string baseName = original ? original.name : (sourceAvatar ? sourceAvatar.name : "Comparison");
        var folder = Path.Combine("ShaderCompare", baseName, "IssueLogs");
        Directory.CreateDirectory(folder);

        var allMatSlots = new List<MaterialIssueEntry>();
        var matIssues = new List<MaterialIssueEntry>();
        foreach (var p in pairs)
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
            if (statusText.StartsWith("ISSUE:")) matIssues.Add(entry);
        }

        var allProps = new List<PropertyIssueEntry>();
        var propIssues = new List<PropertyIssueEntry>();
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
                if (st == Status.Differs || st == Status.NoMatch) propIssues.Add(entry);
                if (needsManualFix) deferredFixes.Add(entry);
            }
        }

        int actionableCount = deferredFixes.Count(x => x.actionRequired);

        var report = new IssueReport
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

        var sb = new StringBuilder();
        sb.AppendLine($"Exported (UTC): {report.exportedAtUtc}");
        sb.AppendLine($"Source Avatar: {report.sourceAvatar} | Target Avatar: {report.targetAvatar}");
        sb.AppendLine($"Original Material: {report.originalMaterial} ({(original && original.shader ? original.shader.name : "<none>")})");
        sb.AppendLine($"Converted Material: {report.convertedMaterial} ({(converted && converted.shader ? converted.shader.name : "<none>")})");
        sb.AppendLine($"Summary: {matIssues.Count}/{allMatSlots.Count} material slot issues | {propIssues.Count}/{allProps.Count} property issues (Differs/NoMatch) | {actionableCount} active deferred fixes");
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
        EditorUtility.RevealInFinder(logPath);
    }

    void Export()
    {
        var folder = Path.Combine("ShaderCompare", original.name);
        Directory.CreateDirectory(folder);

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
        File.WriteAllText(Path.Combine(folder, "settings.txt"), text.ToString());

        if (target || WholeAvatar)
        {
            Bounds bounds = Frame();
            Setup(bounds);
            SaveImage(bounds, false, Path.Combine(folder, "original.png"));
            SaveImage(bounds, true, Path.Combine(folder, "hibiki.png"));
        }
        EditorUtility.RevealInFinder(Path.Combine(folder, "settings.txt"));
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
        if (!converted) return;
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
            if (!Write(converted, c.property, c.value)) Debug.LogWarning($"Could not set {c.property} to {c.value}");
        EditorUtility.SetDirty(converted);
        InvalidateRows();
    }
}




