using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class ShaderNamespaceRegistry
{
    [Serializable]
    public class MappingEntry
    {
        public string Category, Label, Poiyomi, LilToon, Hibiki;
        public MappingEntry() {}
        public MappingEntry(string cat, string lbl, string poi, string lil, string hib)
        { Category = cat; Label = lbl; Poiyomi = poi; LilToon = lil; Hibiki = hib; }
    }

    [Serializable] class Wrapper { public List<MappingEntry> Items; }
    static string JsonPath
    {
        get
        {
            const string file = "ShaderNamespaceDictionary.json";
            string canonical = Path.Combine(Application.dataPath, "Shader Helper/Editor", file);
            if (File.Exists(canonical)) return canonical;
            string legacy = Path.Combine(Application.dataPath, "Shader Helper/Settings", file);
            if (File.Exists(legacy)) return legacy;
            string asset = AssetDatabase.FindAssets("ShaderNamespaceDictionary")
                .Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(path => path.StartsWith("Assets/", StringComparison.Ordinal) && Path.GetFileName(path) == file);
            return asset == null ? canonical : Path.Combine(Application.dataPath, asset.Substring("Assets/".Length));
        }
    }
    static List<MappingEntry> _map;
    public static List<MappingEntry> Map { get { if (_map == null) Load(); return _map; } }

    public static void Save()
    {
        string path = JsonPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, JsonUtility.ToJson(new Wrapper { Items = Map }, true));
        AssetDatabase.Refresh();
    }

    public static void ResetDefaults()
    {
        _map = new List<MappingEntry>
        {
            new("MAIN COLOR (BASE)", "Base Color Tint", "_Color", "_Color", "_Color"),
            new("MAIN COLOR (BASE)", "Base Texture", "_MainTex", "_MainTex", "_MainTex"),
            new("ALPHA MASK", "Alpha Cutoff", "_Cutoff", "_Cutoff", "_Cutoff"),
            new("ALPHA MASK", "Alpha Mask", "_AlphaMask", "_AlphaMask", "_AlphaMap"),
            new("NORMAL MAP", "Normal Map Toggle", "_BumpMap", "_UseBumpMap", "_BumpMap"),
            new("NORMAL MAP", "Normal Texture", "_BumpMap", "_BumpMap", "_BumpMap"),
            new("NORMAL MAP", "Normal Strength", "_BumpScale", "_BumpScale", "_BumpScale"),
            new("SHADOW & AO", "Shadow Toggle", "_ShadingEnabled", "_UseShadow", "_ShadingStyle"),
            new("SHADOW & AO", "Shadow Strength", "_ShadowStrength", "_ShadowStrength", "_ShadeMinimum"),
            new("SHADOW & AO", "Shadow Ramp / Tex", "_ToonRamp", "_ShadowColorTex", "_ShadeMap"),
            new("MATCAP (LAYER 1)", "MatCap 1 Toggle", "_MatcapEnable", "_UseMatCap", "_Matcap1On"),
            new("MATCAP (LAYER 1)", "MatCap 1 Texture", "_Matcap", "_MatCapTex", "_Matcap1Tex"),
            new("MATCAP (LAYER 1)", "MatCap 1 Mask", "_MatcapMask", "_MatCapBlendMask", "_Matcap1MaskTex"),
            new("MATCAP (LAYER 1)", "MatCap 1 Color", "_MatcapColor", "_MatCapColor", "_Matcap1Color"),
            new("MATCAP 2ND / EXTRA LAYERS", "MatCap 2 Toggle", "_Matcap2Enable", "_UseMatCap2nd", "_Matcap2On"),
            new("MATCAP 2ND / EXTRA LAYERS", "MatCap 2 Texture", "_Matcap2", "_MatCap2ndTex", "_Matcap2Tex"),
            new("MATCAP 2ND / EXTRA LAYERS", "MatCap 2 Mask", "_Matcap2Mask", "_MatCap2ndBlendMask", "_Matcap2MaskTex"),
            new("RIM LIGHT", "Rim Light Toggle", "_EnableRimLighting", "_UseRim", "_Rim1On"),
            new("RIM LIGHT", "Rim Light Color", "_RimLightColor", "_RimColor", "_Rim1Color"),
            new("RIM LIGHT", "Rim Light Mask", "_RimMask", "_RimColorTex", "_Rim1MaskTex"),
            new("RIM LIGHT", "Rim Width / Border", "_RimWidth", "_RimBorder", "_Rim1Width"),
            new("EMISSION (LAYER 1)", "Emission 1 Toggle", "_EnableEmission", "_UseEmission", "_EmissionOn"),
            new("EMISSION (LAYER 1)", "Emission 1 Color", "_EmissionColor", "_EmissionColor", "_EmissionColor"),
            new("EMISSION (LAYER 1)", "Emission 1 Map", "_EmissionMap", "_EmissionMap", "_EmissionMap"),
            new("EMISSION (LAYER 1)", "Emission 1 Mask", "_EmissionMask", "_EmissionBlendMask", "_EmissionMaskTex"),
            new("EMISSION (LAYER 1)", "Emission 1 Strength", "_EmissionStrength", "_EmissionBlend", "_EmissionStrength"),
            new("EMISSION 2ND / EXTRA LAYERS", "Emission 2 Toggle", "_EnableEmission1", "_UseEmission2nd", "_Emission2On"),
            new("EMISSION 2ND / EXTRA LAYERS", "Emission 2 Color", "_EmissionColor1", "_Emission2ndColor", "_Emission2Color"),
            new("EMISSION 2ND / EXTRA LAYERS", "Emission 2 Map", "_EmissionMap1", "_Emission2ndMap", "_Emission2Map"),
            new("EMISSION 2ND / EXTRA LAYERS", "Emission 2 Mask", "_EmissionMask1", "_Emission2ndBlendMask", "_Emission2MaskTex"),
            new("EMISSION 2ND / EXTRA LAYERS", "Emission 2 Strength", "_EmissionStrength1", "_Emission2ndBlend", "_Emission2Strength"),
            new("AUDIOLINK", "AudioLink Toggle", "_EnableAudioLink", "_UseAudioLink", "_AudioLinkAmount"),
            new("OUTLINE", "Outline Toggle", "_EnableOutlines", "_UseOutline", "_OutlineOn"),
            new("OUTLINE", "Outline Width", "_LineWidth", "_OutlineWidth", "_OutlineWidth"),
            new("OUTLINE", "Outline Color", "_LineColor", "_OutlineColor", "_OutlineColor"),
            new("OUTLINE", "Outline Mask", "_OutlineMask", "_OutlineWidthMask", "_OutlineMaskTex"),
            new("STENCIL & RENDERING PIPELINE", "Cull Mode", "_Cull", "_Cull", "_Cull"),
            new("STENCIL & RENDERING PIPELINE", "ZWrite", "_ZWrite", "_ZWrite", "_ZWrite"),
            new("STENCIL & RENDERING PIPELINE", "ZTest", "_ZTest", "_ZTest", "_ZTest"),
            new("STENCIL & RENDERING PIPELINE", "Stencil Ref", "_StencilRef", "_StencilRef", "_StencilRef")
        };
    }

    public static void Load()
    {
        string path = JsonPath;
        if (File.Exists(path))
        {
            var w = JsonUtility.FromJson<Wrapper>(File.ReadAllText(path));
            if (w != null && w.Items != null && w.Items.Count > 0) { _map = w.Items; return; }
        }
        ResetDefaults();
    }

    public static string ResolveSource(Material m, MappingEntry e) =>
        m.HasProperty(e.Poiyomi) ? e.Poiyomi : (m.HasProperty(e.LilToon) ? e.LilToon : (m.HasProperty(e.Hibiki) ? e.Hibiki : ""));

    public static int FamilyOf(Shader shader)
    {
        string name = shader.name;
        if (name.IndexOf("Poiyomi", StringComparison.OrdinalIgnoreCase) >= 0) return 0;
        if (name.IndexOf("lilToon", StringComparison.OrdinalIgnoreCase) >= 0) return 1;
        if (name.IndexOf("Hibiki", StringComparison.OrdinalIgnoreCase) >= 0) return 2;
        return -1;
    }

    public static string ResolveTarget(int targetFamily, MappingEntry e) =>
        targetFamily == 0 ? e.Poiyomi : targetFamily == 1 ? e.LilToon : targetFamily == 2 ? e.Hibiki : "";

    public static bool IsMappedProperty(string propName) =>
        Map.Any(x => x.Poiyomi == propName || x.LilToon == propName || x.Hibiki == propName);
}

