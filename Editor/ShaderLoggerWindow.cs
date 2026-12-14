using System.Collections.Generic;using System.IO;using System.Linq;using System.Text;using UnityEditor;using UnityEngine;using UnityEngine.Rendering;
public class ShaderLoggerWindow:EditorWindow{
public enum Mode{PerMaterial,PerShaderName,Combined}
[SerializeField]List<Material> mats=new();[SerializeField]List<GameObject> roots=new();Material diffA,diffB;Mode mode=Mode.Combined;
bool modOnly=false,hideNull=false,disKw=true,globKw=false,showTexPaths=true,autoUnlock=true,hideUiProps=true,relockAfter=false;string outDir,search="",status="";
SerializedObject so;SerializedProperty mp,rp;Vector2 sp;
[MenuItem("Tools/Keegan's Shader Tools/Open Shader Tools")]public static void Open()=>GetWindow<ShaderLoggerWindow>("Keegan's Shader Tools");
void OnEnable(){so=new(this);mp=so.FindProperty("mats");rp=so.FindProperty("roots");outDir=Path.Combine(Application.dataPath,"Shader Helper/Editor/ShaderLogs");RefreshProjectShaders();}
int tab=0,convTarget=2,vTargetFilter=0,convShaderIdx=0,convInputMode=0,convSelIdx=0;
List<Shader> GetAllTargetShaders(){return projShaders.Where(x=>x.shader&&!x.shader.name.StartsWith("Hidden/")&&(x.shader.name.ToLower().Contains("poiyomi")||x.shader.name.ToLower().Contains("liltoon")||x.shader.name.ToLower().Contains("hibiki"))).Select(x=>x.shader).OrderBy(s=>s.name.TrimStart('!')=="Hibiki/Toon"?0:s.name=="lilToon"?1:s.name==".poiyomi/Poiyomi Toon"?2:3).ThenBy(s=>s.name.Length).ThenBy(s=>s.name).ToList();}Shader customTargetSh;GameObject convAvatar;[SerializeField]List<Material> convMats=new();Material convSrcMat,convDstMat;bool convAssistive=true,convStrugglesOnly=false;Dictionary<Material,Material> convDstMap=new();List<Material> cachedOutMats=new();string[] cachedOutNames=new string[0];string lastOutDir="";double lastCacheTime=0;GUIStyle convRichStyle,convLineStyle;
class CRow{public string p,w;public ShaderPropertyType t;}List<CRow> cR=new();List<string> cLeftLines=new(),cRightLines=new(),cInNames=new();List<Material> cInputs=new();
Material lSrc,lDst;int lPlanCnt=-1,lMode=-1,lMatCnt=-1;bool lStrug=false;GameObject lAv;
void BuildAssistiveCache(){cR.Clear();cLeftLines.Clear();cRightLines.Clear();var sbL=new StringBuilder();var sbR=new StringBuilder();
if(convSrcMat){var wm=convPlan.Where(x=>x.source==convSrcMat&&x.isWarn).GroupBy(x=>x.srcProp).ToDictionary(g=>g.Key,g=>g.First().warnMsg);
for(int i=0;i<convSrcMat.shader.GetPropertyCount();i++){string n=convSrcMat.shader.GetPropertyName(i);if(hideUiProps&&IsUiNoiseProp(n))continue;var t=convSrcMat.shader.GetPropertyType(i);bool w=wm.TryGetValue(n,out var m);if(convStrugglesOnly&&!w)continue;string v=t==ShaderPropertyType.Texture?(convSrcMat.GetTexture(n)?convSrcMat.GetTexture(n).name:"None"):Val(convSrcMat,n,t);if(t==ShaderPropertyType.Texture&&v=="None"&&!w)continue;if(w){sbL.AppendLine($"<color=#FF4C4C><b>[STRUGGLE] {n}: {v}</b></color>");sbL.AppendLine($"<color=#FF9999>  -> {m}</color>");}else sbL.AppendLine($"<b>{n}:</b> {v}");}}
if(convDstMat){if(convSrcMat){foreach(var mi in convPlan.Where(x=>x.source==convSrcMat&&x.isWarn&&(string.IsNullOrEmpty(x.dstProp)||convDstMat.shader.FindPropertyIndex(x.dstProp)<0))){sbR.AppendLine($"<color=#FF4C4C><b>[MISSING] {mi.srcProp}</b></color>");sbR.AppendLine($"<color=#FF9999>  -> {mi.warnMsg}</color>");}if(sbR.Length>0)sbR.AppendLine("");}
var wd=convPlan.Where(x=>convSrcMat&&x.source==convSrcMat&&x.isWarn&&!string.IsNullOrEmpty(x.dstProp)).GroupBy(x=>x.dstProp).ToDictionary(g=>g.Key,g=>g.First().warnMsg);
for(int i=0;i<convDstMat.shader.GetPropertyCount();i++){string n=convDstMat.shader.GetPropertyName(i);if(hideUiProps&&IsUiNoiseProp(n))continue;var t=convDstMat.shader.GetPropertyType(i);string y=wd.TryGetValue(n,out var pw)?pw:"";if(y==""&&t==ShaderPropertyType.Texture){var tx=convDstMat.GetTexture(n);if(tx&&tx.name.ToLower().Contains("mask")&&!n.ToLower().Contains("mask")&&!n.ToLower().Contains("packed"))y=$"Mask '{tx.name}' in non-mask slot '{n}'!";}if(y!="")cR.Add(new CRow{p=n,t=t,w=y});else if(!convStrugglesOnly){string v=t==ShaderPropertyType.Texture?(convDstMat.GetTexture(n)?convDstMat.GetTexture(n).name:"None"):Val(convDstMat,n,t);sbR.AppendLine($"<b>{n}:</b> {v}");}}}
cLeftLines=sbL.ToString().Replace("\r","").Split('\n').ToList();cRightLines=sbR.ToString().Replace("\r","").Split('\n').ToList();lSrc=convSrcMat;lDst=convDstMat;lPlanCnt=convPlan.Count;lStrug=convStrugglesOnly;}
Shader FindTargetShader(){if(customTargetSh)return customTargetSh;var fams=GetAllTargetShaders();if(fams.Count>0)return fams[Mathf.Clamp(convShaderIdx,0,fams.Count-1)];return null;}Vector2 convLeftScroll,convRightScroll;bool convBackup=true,convDebugMode=true,convAudited=false,convIssuesOnly=false;string convStatus="",convOutDir="Assets/Converted_Hibiki";Vector2 mainScroll,convScroll,dictScroll,shadScroll;float shadHeight=160f;bool dragShad=false;string dictSearch="",shadSearch="",dictStatus="";class ShadEntry{public bool sel;public Shader shader;public string path;}List<ShadEntry> projShaders=new();bool dictIssuesOnly=false,dPoi=true,dLil=true,dHib=true;class ConvItem{public bool approved=true,isWarn;public Material source;public string mat,label,srcProp,dstProp,valStr,warnMsg;}List<ConvItem> convPlan=new();List<string> vLines=new();bool foldAvs=true,foldMats=true,foldShad=false,foldSet=true,foldDiff=false,foldMcp=false,vWarn=true,vTex=true,vMatcap=true,vSem=true,vKw=false,vOther=false,dirtyView=true;string previewTxt="",cachedRich="";Vector2 vScroll;
void OnGUI(){
so.Update();
EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
tab=GUILayout.Toolbar(tab,new[]{"Scanner & Export","Log Viewer","Material Converter","Namespace Dictionary"},EditorStyles.toolbarButton,GUILayout.ExpandWidth(true));
EditorGUILayout.EndHorizontal();
if(tab==1){DrawViewerTab();so.ApplyModifiedProperties();return;}if(tab==2){DrawConverterTab();so.ApplyModifiedProperties();return;}if(tab==3){DrawDictionaryTab();so.ApplyModifiedProperties();return;}mainScroll=EditorGUILayout.BeginScrollView(mainScroll);

foldMats=EditorGUILayout.Foldout(foldMats,$"Scan Targets ({mats.Count} Mats | {roots.Count} Avatars)",true);
if(foldMats){
EditorGUILayout.BeginVertical("box");
EditorGUILayout.PropertyField(mp,new GUIContent("Target Materials"),true);
EditorGUILayout.BeginHorizontal();
if(GUILayout.Button("Add Selected Mats"))foreach(var o in Selection.objects)if(o is Material m&&!mats.Contains(m))mats.Add(m);
if(GUILayout.Button("Grab Scene Mats"))foreach(var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))foreach(var m in r.sharedMaterials)if(m&&!mats.Contains(m))mats.Add(m);
if(GUILayout.Button("Clear Mats",GUILayout.Width(100)))mats.Clear();
EditorGUILayout.EndHorizontal();
EditorGUILayout.Space(4);
foldAvs=EditorGUILayout.Foldout(foldAvs,$"Avatars / Prefabs ({roots.Count})",true);
if(foldAvs){
EditorGUILayout.PropertyField(rp,new GUIContent("Avatars List"),true);
EditorGUILayout.BeginHorizontal();
if(GUILayout.Button("Add Selected Avatars"))foreach(var g in Selection.gameObjects)if(g&&!roots.Contains(g))roots.Add(g);
GUI.backgroundColor=new Color(0.4f,0.75f,1f);
if(GUILayout.Button("Grab All Mats"))foreach(var g in roots.Where(x=>x))foreach(var r in g.GetComponentsInChildren<Renderer>(true))foreach(var m in r.sharedMaterials)if(m&&!mats.Contains(m))mats.Add(m);
GUI.backgroundColor=Color.white;
if(GUILayout.Button("Clear Avatars",GUILayout.Width(100)))roots.Clear();
EditorGUILayout.EndHorizontal();
}
EditorGUILayout.EndVertical();
}

foldShad=EditorGUILayout.Foldout(foldShad,$"Project Shader Scanner ({projShaders.Count} found | {projShaders.Count(x=>x.sel)} checked)",true);
if(foldShad){
EditorGUILayout.BeginVertical("box");
EditorGUILayout.BeginHorizontal();
GUI.backgroundColor=new Color(0.35f,0.75f,1f);
if(GUILayout.Button("Begin Scan",GUILayout.Width(110)))RefreshProjectShaders();
GUI.backgroundColor=Color.white;
if(GUILayout.Button("All",GUILayout.Width(38)))projShaders.ForEach(x=>x.sel=true);
if(GUILayout.Button("None",GUILayout.Width(46)))projShaders.ForEach(x=>x.sel=false);
shadSearch=EditorGUILayout.TextField(shadSearch);
EditorGUILayout.EndHorizontal();

if(projShaders.Count==0)EditorGUILayout.HelpBox("Click 'Begin Scan' to find all Poiyomi, lilToon, Hibiki, and Assets shaders.",MessageType.None);else{
shadScroll=EditorGUILayout.BeginScrollView(shadScroll,GUILayout.Height(shadHeight));
string sf=shadSearch.ToLower();
foreach(var se in projShaders){
if(sf!=""&&!se.shader.name.ToLower().Contains(sf)&&!se.path.ToLower().Contains(sf))continue;
EditorGUILayout.BeginHorizontal();
se.sel=EditorGUILayout.Toggle(se.sel,GUILayout.Width(18));
GUILayout.Label($"{se.shader.name}  ({se.path})",EditorStyles.miniLabel);
EditorGUILayout.EndHorizontal();
}
EditorGUILayout.EndScrollView();
Rect dragR=GUILayoutUtility.GetRect(10,8,GUILayout.ExpandWidth(true));
EditorGUIUtility.AddCursorRect(dragR,MouseCursor.ResizeVertical);
GUI.Box(new Rect(dragR.x+dragR.width*0.35f,dragR.y+3,dragR.width*0.3f,2),"");
if(Event.current.type==EventType.MouseDown&&dragR.Contains(Event.current.mousePosition)){dragShad=true;Event.current.Use();}
if(dragShad&&Event.current.type==EventType.MouseDrag){shadHeight=Mathf.Clamp(shadHeight+Event.current.delta.y,80f,500f);Repaint();}
if(Event.current.type==EventType.MouseUp)dragShad=false;
EditorGUILayout.BeginHorizontal();
GUI.backgroundColor=new Color(0.4f,0.75f,1f);
if(GUILayout.Button("Scan Checked Shaders to Log"))ScanShadersToLog();
GUI.backgroundColor=new Color(0.35f,0.85f,0.45f);
if(GUILayout.Button("Add Unmapped Props to Dictionary"))AddShadersToDictionary();
GUI.backgroundColor=Color.white;
EditorGUILayout.EndHorizontal();
}
EditorGUILayout.EndVertical();
}
foldSet=EditorGUILayout.Foldout(foldSet,"Export & Filter Settings",true,EditorStyles.foldoutHeader);
if(foldSet){
EditorGUILayout.BeginVertical("box");
EditorGUILayout.BeginHorizontal();
GUILayout.Label("Scan Presets:",EditorStyles.miniBoldLabel,GUILayout.Width(85));
if(GUILayout.Button("Full Scan (Everything)",EditorStyles.miniButton)){modOnly=false;hideNull=false;disKw=true;globKw=false;}
if(GUILayout.Button("Changes Only (Compact)",EditorStyles.miniButton)){modOnly=true;hideNull=true;disKw=false;globKw=false;}
EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();
mode=(Mode)EditorGUILayout.EnumPopup("Group Output By",mode);
bool comb=EditorGUILayout.ToggleLeft("Combined",mode==Mode.Combined,GUILayout.Width(85));
if(comb)mode=Mode.Combined;else if(mode==Mode.Combined)mode=Mode.PerMaterial;
EditorGUILayout.EndHorizontal();
search=EditorGUILayout.TextField("Search Filter",search);
EditorGUILayout.BeginHorizontal();
modOnly=EditorGUILayout.ToggleLeft("Only Modified Values",modOnly,GUILayout.Width(160));
hideNull=EditorGUILayout.ToggleLeft("Hide Empty Textures",hideNull);
EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();
disKw=EditorGUILayout.ToggleLeft("List ALL Keywords",disKw,GUILayout.Width(160));
showTexPaths=EditorGUILayout.ToggleLeft("Show Texture Paths",showTexPaths);
EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();
globKw=EditorGUILayout.ToggleLeft("Include Global Keywords",globKw,GUILayout.Width(160));
autoUnlock=EditorGUILayout.ToggleLeft("Auto-Unlock Before Scan",autoUnlock);
EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();
hideUiProps=EditorGUILayout.ToggleLeft("Hide UI/Internal Props",hideUiProps,GUILayout.Width(160));
relockAfter=EditorGUILayout.ToggleLeft("Re-Lock After Scan",relockAfter);
EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();outDir=EditorGUILayout.TextField("Output Folder",outDir);
if(GUILayout.Button("...",GUILayout.Width(30))){var s=EditorUtility.OpenFolderPanel("Folder",outDir,"");if(s!="")outDir=s;}
EditorGUILayout.EndHorizontal();
EditorGUILayout.EndVertical();
}

EditorGUILayout.Space(4);
EditorGUILayout.BeginHorizontal();
GUI.backgroundColor=new Color(0.35f,0.85f,0.45f);
if(GUILayout.Button("Export Logs",GUILayout.Height(30)))Export();
GUI.backgroundColor=Color.white;
if(GUILayout.Button("Export CSV Map",GUILayout.Height(30),GUILayout.Width(115)))ExportCSV();if(GUILayout.Button("Open Folder",GUILayout.Height(30),GUILayout.Width(90))){Directory.CreateDirectory(outDir);EditorUtility.RevealInFinder(outDir);}
EditorGUILayout.EndHorizontal();
if(status!="")EditorGUILayout.HelpBox(status,MessageType.Info);
EditorGUILayout.Space(4);

foldDiff=EditorGUILayout.Foldout(foldDiff,"Quick Material Diff (Compare 2)");
if(foldDiff){
EditorGUILayout.BeginVertical("box");
diffA=(Material)EditorGUILayout.ObjectField("Material A",diffA,typeof(Material),false);
diffB=(Material)EditorGUILayout.ObjectField("Material B",diffB,typeof(Material),false);
GUI.enabled=diffA&&diffB;
if(GUILayout.Button("Export Diff Log"))ExportDiff();
GUI.enabled=true;EditorGUILayout.EndVertical();
}
foldMcp=EditorGUILayout.Foldout(foldMcp,"Integration & MCP Settings",true);
if(foldMcp){
EditorGUILayout.BeginVertical("box");
string mcpScript=Path.Combine(Application.dataPath,"Shader Helper/Settings/shader_tools_mcp.py").Replace("\\","/");
string stateFile=Path.Combine(outDir,"ShaderTools_State.json").Replace("\\","/");
string mcpJson=$"{{\n  \"mcpServers\": {{\n    \"keegans-shader-tools\": {{\n      \"command\": \"python\",\n      \"args\": [\"{mcpScript}\"]\n    }}\n  }}\n}}";
EditorGUILayout.LabelField("MCP Server Script:",mcpScript,EditorStyles.miniLabel);
EditorGUILayout.LabelField("AI State JSON:",File.Exists(stateFile)?"Synced & Ready":"Not Exported Yet (Click Export Logs)",EditorStyles.miniLabel);
EditorGUILayout.BeginHorizontal();
GUI.backgroundColor=new Color(0.4f,0.75f,1f);
GUI.backgroundColor=new Color(0.95f,0.75f,0.3f);if(GUILayout.Button("Auto-Register Clients",GUILayout.Height(25))){status=ShaderAIStateExporter.RegisterAllProviders();EditorUtility.DisplayDialog("AI Auto-Registration Complete",status,"OK");}
GUI.backgroundColor=new Color(0.4f,0.75f,1f);if(GUILayout.Button("Copy MCP Config JSON",GUILayout.Height(25))){EditorGUIUtility.systemCopyBuffer=mcpJson;status="Copied MCP Server JSON config to clipboard!";}
GUI.backgroundColor=new Color(0.35f,0.85f,0.45f);
if(GUILayout.Button("Build Settings",GUILayout.Height(25),GUILayout.Width(115))){
string setDir=Path.Combine(Application.dataPath,"Shader Helper/Settings");Directory.CreateDirectory(setDir);
string baseDir=Path.Combine(Application.dataPath,"Shader Helper").Replace("\\","/");
string outB=Path.Combine(setDir,"keegans-shader-tools.mcpb");
string tmp=Path.Combine(Path.GetTempPath(),"mcpb_unity");if(Directory.Exists(tmp))Directory.Delete(tmp,true);Directory.CreateDirectory(tmp);
File.Copy(mcpScript,Path.Combine(tmp,"shader_tools_mcp.py"));
string man=$"{{\"manifest_version\":\"0.1\",\"name\":\"keegans-shader-tools\",\"display_name\":\"Keegan's Shader Tools\",\"version\":\"1.0.0\",\"description\":\"Unity Poiyomi, lilToon & Hibiki diagnostics.\",\"author\":{{\"name\":\"Keegan\"}},\"server\":{{\"type\":\"python\",\"entry_point\":\"shader_tools_mcp.py\",\"mcp_config\":{{\"command\":\"python\",\"args\":[\"${{__dirname}}/shader_tools_mcp.py\"],\"env\":{{\"SHADER_TOOLS_DIR\":\"{baseDir}\"}}}}}}}}";
File.WriteAllText(Path.Combine(tmp,"manifest.json"),man);
File.WriteAllText(Path.Combine(setDir,"mcp_config.json"),mcpJson);
string agPath=Path.Combine(baseDir,"AGENTS.md");
string agBody=File.Exists(agPath)?File.ReadAllText(agPath):"";
File.WriteAllText(Path.Combine(setDir,"SKILL.md"),$"---\nname: keegans-shader-tools\ndescription: Inspect Unity Poiyomi, lilToon, and Hibiki shader diagnostics, VRAM, and cross-shader namespace mappings.\n---\n\n{agBody}");
if(File.Exists(outB))File.Delete(outB);System.IO.Compression.ZipFile.CreateFromDirectory(tmp,outB);
AssetDatabase.Refresh();
var obj=AssetDatabase.LoadAssetAtPath<UnityEngine.Object>("Assets/Shader Helper/Settings");if(obj)EditorGUIUtility.PingObject(obj);
status="Assembled Settings/ (keegans-shader-tools.mcpb + mcp_config.json)!";
}
if(GUILayout.Button("Test Tunnel",GUILayout.Height(25),GUILayout.Width(115))){
var l=mats.Where(m=>m).Distinct().ToList();
string sf=ShaderAIStateExporter.WriteState(l,outDir);
bool pyOk=File.Exists(mcpScript)&&File.Exists(sf);
status=pyOk?$"Tunnel Verified! Synced {l.Count} mat(s) -> {Path.GetFileName(sf)}":"Missing shader_tools_mcp.py!";
}
GUI.backgroundColor=Color.white;
EditorGUILayout.EndHorizontal();
EditorGUILayout.EndVertical();
}EditorGUILayout.EndScrollView();so.ApplyModifiedProperties();}
void RebuildCache(){
dirtyView=false;vLines.Clear();if(string.IsNullOrEmpty(previewTxt))return;
string sec="",f=search.ToLower();
foreach(var raw in previewTxt.Split('\n')){
string line=raw.TrimEnd('\r');
if(line.StartsWith("[ ")&&line.EndsWith(" ]")){sec=line;vLines.Add($"<color=#8CE99A><b>{line}</b></color>");continue;}
if(line.StartsWith("===")){vLines.Add($"<b><color=#7CC7FF>{line}</color></b>");continue;}
if(line.StartsWith("Material:")||line.StartsWith("Shader:")){vLines.Add($"<b>{line}</b>");continue;}
if(hideUiProps&&(line.Contains("_Hibiki")||line.Contains("_DriveFrom")||line.Contains("_DriveRange")||line.Contains("_Slice (")||line.Contains("_Array (")||System.Text.RegularExpressions.Regex.IsMatch(line,"_(Slot[0-3]|(Alpha)?Key[0-7]|Settings)\\s*\\(")))continue;
if(f!=""&&!line.ToLower().Contains(f))continue;
bool isCrit=sec.Contains("CRITICAL")||line.Contains("[CRITICAL")||line.Contains("[!]");bool isWarn=sec.Contains("WARNINGS & UNTOGGLED")||line.Contains("[WARNING")||line.Contains("[~]");
bool isComp=sec.Contains("COMPATIBLE")||line.Contains("[COMPATIBLE]");
bool isKw=sec.Contains("KEYWORDS");
bool isSem=sec.Contains("SEMANTIC");
bool isTex=line.Contains("[Tex]")||line.Contains("[Mask]")||sec.Contains("TEXTURE")||sec.Contains("NORMAL")||sec.Contains("ALPHA");
bool isMc=sec.Contains("MATCAP")||line.Contains("Hex:#");
if(isCrit){if(vWarn)vLines.Add($"<color=#FF4C4C><b>{line}</b></color>");continue;}if(isWarn){if(vWarn)vLines.Add($"<color=#FFD43B><b>{line}</b></color>");continue;}
if(isComp){if(vWarn)vLines.Add($"<color=#51CF66><b>{line}</b></color>");continue;}
if(isKw){if(vKw)vLines.Add(line);continue;}
if(isSem){if(vSem)vLines.Add(line);continue;}
if((isTex&&vTex)||(isMc&&vMatcap)||(!isTex&&!isMc&&vOther))vLines.Add(line);
}}
void DrawViewerTab(){
EditorGUILayout.BeginVertical("box");
EditorGUILayout.BeginHorizontal();
if(GUILayout.Button("Generate Preview",GUILayout.Height(24))){var list=mats.Where(m=>m).Distinct().ToList();previewTxt=list.Count>0?Build(list,"Live Diagnostic Preview"):"No materials loaded!";dirtyView=true;}
if(GUILayout.Button("Load Last Log",GUILayout.Height(24))){string f=$"{outDir}/Combined_Log.txt";if(File.Exists(f)){previewTxt=File.ReadAllText(f);dirtyView=true;}}
if(GUILayout.Button("Copy",GUILayout.Height(24),GUILayout.Width(50)))EditorGUIUtility.systemCopyBuffer=previewTxt;
if(GUILayout.Button("Next Issue",GUILayout.Height(24),GUILayout.Width(80))){int cur=Mathf.FloorToInt(vScroll.y/16f)+1;int nxt=vLines.FindIndex(Mathf.Clamp(cur,0,vLines.Count),l=>l.Contains("#FF4C4C")||l.Contains("#FFD43B"));if(nxt>=0)vScroll.y=nxt*16f;}
EditorGUILayout.EndHorizontal();
EditorGUI.BeginChangeCheck();
EditorGUILayout.BeginHorizontal();
vWarn=EditorGUILayout.ToggleLeft("Conflicts (Red)",vWarn,GUILayout.Width(115));
vTex=EditorGUILayout.ToggleLeft("Textures/Masks",vTex,GUILayout.Width(115));
vMatcap=EditorGUILayout.ToggleLeft("MatCaps/Colors",vMatcap,GUILayout.Width(115));
vSem=EditorGUILayout.ToggleLeft("Semantic Map",vSem,GUILayout.Width(105));
EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();
vKw=EditorGUILayout.ToggleLeft("Keywords",vKw,GUILayout.Width(115));
vOther=EditorGUILayout.ToggleLeft("Other Props",vOther,GUILayout.Width(115));
hideUiProps=EditorGUILayout.ToggleLeft("Hide Hibiki/UI Slots",hideUiProps);
EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();
GUILayout.Label("Search:",GUILayout.Width(48));search=EditorGUILayout.TextField(search);
if(GUILayout.Button("X",GUILayout.Width(24)))search="";
EditorGUILayout.EndHorizontal();
if(EditorGUI.EndChangeCheck()||dirtyView)RebuildCache();
EditorGUILayout.EndVertical();

var rich=new GUIStyle(EditorStyles.label){richText=true,wordWrap=false,fontSize=11};
float lh=16f;
vScroll=EditorGUILayout.BeginScrollView(vScroll,"box",GUILayout.ExpandHeight(true));
if(vLines.Count==0)EditorGUILayout.HelpBox("Click 'Generate Preview' to inspect loaded materials.",MessageType.Info);
else{
Rect total=GUILayoutUtility.GetRect(10,vLines.Count*lh,GUILayout.ExpandWidth(true));
int first=Mathf.Max(0,Mathf.FloorToInt(vScroll.y/lh)-2);
int last=Mathf.Min(vLines.Count-1,first+Mathf.CeilToInt(position.height/lh)+6);
for(int i=first;i<=last;i++)GUI.Label(new Rect(total.x,total.y+i*lh,total.width,lh),vLines[i],rich);
}
EditorGUILayout.EndScrollView();
}
void ScanLogForMappings(){
string f=EditorUtility.OpenFilePanel("Select Shader or Material Log",outDir,"txt");
if(string.IsNullOrEmpty(f)||!File.Exists(f))return;
int fam=-1,added=0;
foreach(var raw in File.ReadAllLines(f)){
string l=raw.Trim();
if(l.StartsWith("Shader:")||l.Contains("FAMILY (")){string lo=l.ToLower();fam=lo.Contains("poiyomi")?0:lo.Contains("liltoon")?1:lo.Contains("hibiki")?2:-1;continue;}
if(fam<0||!l.StartsWith("- "))continue;
var m=System.Text.RegularExpressions.Regex.Match(l,@"^-\s*(?:\[[^\]]+\]\s*)*(_[A-Za-z0-9_]+)\s*\(""([^""]*)""");
if(!m.Success)m=System.Text.RegularExpressions.Regex.Match(l,@"^-\s*(?:\[[^\]]+\]\s*)*(_[A-Za-z0-9_]+)\s*\(([^)]*)\)");
if(!m.Success)continue;
string prop=m.Groups[1].Value,desc=CleanDesc(m.Groups[2].Value);
if(IsUiNoiseProp(prop))continue;
if(ShaderNamespaceRegistry.IsMappedProperty(prop))continue;
ShaderNamespaceRegistry.Map.Add(new(GetCat(prop,desc),string.IsNullOrWhiteSpace(desc)?prop:desc,fam==0?prop:"",fam==1?prop:"",fam==2?prop:""));
added++;
}
if(added>0)ShaderNamespaceRegistry.Save();
EditorUtility.DisplayDialog("Log Mapping Scan",$"Scanned '{Path.GetFileName(f)}' and added {added} new unmapped properties to the Dictionary!","OK");
}
void DrawDictionaryTab(){
EditorGUILayout.BeginVertical("box");
GUILayout.Label("Cross-Shader Namespace Dictionary (Poiyomi <-> lilToon <-> Hibiki)",EditorStyles.boldLabel);
EditorGUILayout.BeginHorizontal();
GUI.backgroundColor=new Color(0.35f,0.85f,0.45f);
if(GUILayout.Button("+ Add Mapping",GUILayout.Height(25),GUILayout.Width(105)))ShaderNamespaceRegistry.Map.Insert(0,new("OTHER / INTERNAL","New Feature","_PropPoi","_PropLil","_PropHib"));
GUI.backgroundColor=new Color(0.95f,0.75f,0.3f);
if(GUILayout.Button("Scan Log for Mappings",GUILayout.Height(25),GUILayout.Width(150)))ScanLogForMappings();
GUI.backgroundColor=new Color(0.4f,0.75f,1f);
if(GUILayout.Button("Save Dictionary",GUILayout.Height(25),GUILayout.Width(120))){GUI.FocusControl(null);ShaderNamespaceRegistry.Save();AssetDatabase.Refresh();dictStatus=$"Saved {ShaderNamespaceRegistry.Map.Count} entries to Settings/ShaderNamespaceDictionary.json ({System.DateTime.Now:HH:mm:ss})";}
GUI.backgroundColor=Color.white;
if(GUILayout.Button("Reload",GUILayout.Height(25),GUILayout.Width(65)))ShaderNamespaceRegistry.Load();if(GUILayout.Button("Purge Noise",GUILayout.Height(25),GUILayout.Width(85))){int b=ShaderNamespaceRegistry.Map.Count;ShaderNamespaceRegistry.Map.RemoveAll(x=>IsUiNoiseProp(x.Poiyomi)||IsUiNoiseProp(x.LilToon)||IsUiNoiseProp(x.Hibiki)||x.Label.Contains("--{")||x.Label.Contains("<size"));ShaderNamespaceRegistry.Save();EditorUtility.DisplayDialog("Purged",$"Removed {b-ShaderNamespaceRegistry.Map.Count} UI noise entries.","OK");}
if(GUILayout.Button("Reset Defaults",GUILayout.Height(25),GUILayout.Width(105))&&EditorUtility.DisplayDialog("Reset Dictionary","Restore default mappings?","Reset","Cancel")){ShaderNamespaceRegistry.ResetDefaults();ShaderNamespaceRegistry.Save();}
EditorGUILayout.EndHorizontal();

var map=ShaderNamespaceRegistry.Map;
var dupPoi=new HashSet<string>(map.Select(x=>x.Poiyomi).Where(s=>!string.IsNullOrWhiteSpace(s)).GroupBy(s=>s).Where(g=>g.Count()>1).Select(g=>g.Key));
var dupLil=new HashSet<string>(map.Select(x=>x.LilToon).Where(s=>!string.IsNullOrWhiteSpace(s)).GroupBy(s=>s).Where(g=>g.Count()>1).Select(g=>g.Key));
var dupHib=new HashSet<string>(map.Select(x=>x.Hibiki).Where(s=>!string.IsNullOrWhiteSpace(s)).GroupBy(s=>s).Where(g=>g.Count()>1).Select(g=>g.Key));
int conflicts=0,gaps=0,okCount=0;
foreach(var e in map){
bool c=(dupPoi.Contains(e.Poiyomi)&&e.Poiyomi!="_BumpMap")||dupLil.Contains(e.LilToon)||(dupHib.Contains(e.Hibiki)&&e.Hibiki!="_BumpMap");
bool g=string.IsNullOrWhiteSpace(e.Poiyomi)||string.IsNullOrWhiteSpace(e.LilToon)||string.IsNullOrWhiteSpace(e.Hibiki)||e.Poiyomi.StartsWith("_Prop")||e.LilToon.StartsWith("_Prop")||e.Hibiki.StartsWith("_Prop");
if(c)conflicts++;else if(g)gaps++;else okCount++;
}

var rich=new GUIStyle(EditorStyles.helpBox){richText=true,fontSize=11};
GUILayout.Label($"<b>Dictionary Health:</b>  <color=#51CF66><b>{okCount} Complete</b></color>   |   <color=#FFD43B><b>{gaps} Missing Gaps</b></color>   |   <color=#FF4C4C><b>{conflicts} Conflicts</b></color>",rich);

EditorGUILayout.BeginHorizontal();
GUILayout.Label("Filter:",GUILayout.Width(42));dictSearch=EditorGUILayout.TextField(dictSearch);
if(GUILayout.Button("X",GUILayout.Width(24)))dictSearch="";
EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();
dPoi=EditorGUILayout.ToggleLeft("Poiyomi",dPoi,GUILayout.Width(75));
dLil=EditorGUILayout.ToggleLeft("lilToon",dLil,GUILayout.Width(70));
dHib=EditorGUILayout.ToggleLeft("Hibiki",dHib,GUILayout.Width(65));
dictIssuesOnly=EditorGUILayout.ToggleLeft("Gaps & Conflicts Only",dictIssuesOnly);
EditorGUILayout.EndHorizontal();
EditorGUILayout.EndVertical();

EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
GUILayout.Label("Status",EditorStyles.miniBoldLabel,GUILayout.Width(58));
GUILayout.Label("Feature Label",EditorStyles.miniBoldLabel,GUILayout.MinWidth(115),GUILayout.ExpandWidth(true));
if(dPoi)GUILayout.Label("Poiyomi",EditorStyles.miniBoldLabel,GUILayout.MinWidth(105),GUILayout.ExpandWidth(true));
if(dLil)GUILayout.Label("lilToon",EditorStyles.miniBoldLabel,GUILayout.MinWidth(105),GUILayout.ExpandWidth(true));
if(dHib)GUILayout.Label("Hibiki",EditorStyles.miniBoldLabel,GUILayout.MinWidth(105),GUILayout.ExpandWidth(true));
GUILayout.Label("Del",EditorStyles.miniBoldLabel,GUILayout.Width(26));
EditorGUILayout.EndHorizontal();

dictScroll=EditorGUILayout.BeginScrollView(dictScroll,"box",GUILayout.ExpandHeight(true));
string f=dictSearch.ToLower();int delIdx=-1;
var badgeStyle=new GUIStyle(EditorStyles.miniBoldLabel){richText=true};
for(int i=0;i<map.Count;i++){
var e=map[i];
bool cPoi=dupPoi.Contains(e.Poiyomi)&&e.Poiyomi!="_BumpMap";bool cLil=dupLil.Contains(e.LilToon);bool cHib=dupHib.Contains(e.Hibiki)&&e.Hibiki!="_BumpMap";
bool gPoi=string.IsNullOrWhiteSpace(e.Poiyomi)||e.Poiyomi.StartsWith("_Prop");
bool gLil=string.IsNullOrWhiteSpace(e.LilToon)||e.LilToon.StartsWith("_Prop");
bool gHib=string.IsNullOrWhiteSpace(e.Hibiki)||e.Hibiki.StartsWith("_Prop");
bool hasConflict=cPoi||cLil||cHib;bool hasGap=gPoi||gLil||gHib;
bool isBlankRow=gPoi&&gLil&&gHib;bool hasChecked=(dPoi&&!gPoi)||(dLil&&!gLil)||(dHib&&!gHib);if(!isBlankRow&&!hasChecked)continue;int checkedCount=(dPoi?1:0)+(dLil?1:0)+(dHib?1:0);bool selConflict=(dPoi&&cPoi)||(dLil&&cLil)||(dHib&&cHib);bool selGap=checkedCount>1?((dPoi&&gPoi)||(dLil&&gLil)||(dHib&&gHib)):(gPoi||gLil||gHib);if(dictIssuesOnly&&!selConflict&&!selGap)continue;
if(f!=""&&!e.Label.ToLower().Contains(f)&&!e.Poiyomi.ToLower().Contains(f)&&!e.LilToon.ToLower().Contains(f)&&!e.Hibiki.ToLower().Contains(f))continue;

EditorGUILayout.BeginHorizontal();
string badge=hasConflict?"<color=#FF4C4C>[CONF]</color>":hasGap?"<color=#FFD43B>[GAP]</color>":"<color=#51CF66>[OK]</color>";
GUILayout.Label(badge,badgeStyle,GUILayout.Width(58));
e.Label=EditorGUILayout.TextField(e.Label,GUILayout.MinWidth(115),GUILayout.ExpandWidth(true));

GUI.backgroundColor=cPoi?new Color(1f,0.4f,0.4f):gPoi?new Color(1f,0.85f,0.35f):Color.white;
if(dPoi)e.Poiyomi=EditorGUILayout.TextField(e.Poiyomi,GUILayout.MinWidth(105),GUILayout.ExpandWidth(true));

GUI.backgroundColor=cLil?new Color(1f,0.4f,0.4f):gLil?new Color(1f,0.85f,0.35f):Color.white;
if(dLil)e.LilToon=EditorGUILayout.TextField(e.LilToon,GUILayout.MinWidth(105),GUILayout.ExpandWidth(true));

GUI.backgroundColor=cHib?new Color(1f,0.4f,0.4f):gHib?new Color(1f,0.85f,0.35f):Color.white;
if(dHib)e.Hibiki=EditorGUILayout.TextField(e.Hibiki,GUILayout.MinWidth(105),GUILayout.ExpandWidth(true));

GUI.backgroundColor=new Color(1f,0.45f,0.45f);
if(GUILayout.Button("X",GUILayout.Width(24)))delIdx=i;
GUI.backgroundColor=Color.white;
EditorGUILayout.EndHorizontal();
}
if(delIdx>=0)map.RemoveAt(delIdx);
EditorGUILayout.EndScrollView();
}
void DrawConverterTab(){
if(convRichStyle==null)convRichStyle=new GUIStyle(EditorStyles.label){richText=true,wordWrap=true,fontSize=11};if(convLineStyle==null)convLineStyle=new GUIStyle(EditorStyles.label){richText=true,wordWrap=false,clipping=TextClipping.Clip,fontSize=11};var rich=convRichStyle;
EditorGUILayout.BeginVertical("box");GUILayout.Label("Cross-Shader Material Converter",EditorStyles.boldLabel);
convInputMode=GUILayout.Toolbar(convInputMode,new[]{"Target Avatar (All Mats)","Target Material List (+ / -)"});
if(convInputMode==0)convAvatar=(GameObject)EditorGUILayout.ObjectField("Target Avatar",convAvatar,typeof(GameObject),true);
else{EditorGUILayout.PropertyField(so.FindProperty("convMats"),new GUIContent("Target Materials"),true);EditorGUILayout.BeginHorizontal();if(GUILayout.Button("+ Add Selected Mats",EditorStyles.miniButton))foreach(var o in Selection.objects)if(o is Material m&&!convMats.Contains(m))convMats.Add(m);if(GUILayout.Button("Clear List",EditorStyles.miniButton,GUILayout.Width(80))){convMats.Clear();convSrcMat=null;convDstMat=null;}EditorGUILayout.EndHorizontal();}
if(lAv!=convAvatar||lMode!=convInputMode||lMatCnt!=convMats.Count||lPlanCnt!=convPlan.Count){lAv=convAvatar;lMode=convInputMode;lMatCnt=convMats.Count;cInputs=GetConverterInputs();cInNames=cInputs.Select(x=>{int w=convPlan.Count(p=>p.source==x&&p.isWarn);return w>0?$"{x.name} ({w} RED)":x.name;}).ToList();}
if(cInputs.Count>0){convSelIdx=Mathf.Clamp(convSelIdx,0,cInputs.Count-1);EditorGUI.BeginChangeCheck();convSelIdx=EditorGUILayout.Popup($"Inspect Material ({cInputs.Count})",convSelIdx,cInNames.ToArray());convSrcMat=cInputs[convSelIdx];if(EditorGUI.EndChangeCheck()||convDstMat==null){if(convDstMap.TryGetValue(convSrcMat,out var mapped)&&mapped)convDstMat=mapped;else{var match=cachedOutMats.FirstOrDefault(m=>m&&m.name.StartsWith(convSrcMat.name,System.StringComparison.OrdinalIgnoreCase));if(match)convDstMat=match;}}}else convSrcMat=null;
var allShaders=GetAllTargetShaders();
if(allShaders.Count>0){
convShaderIdx=Mathf.Clamp(convShaderIdx,0,allShaders.Count-1);
EditorGUI.BeginChangeCheck();
convShaderIdx=EditorGUILayout.Popup("Target Shader",convShaderIdx,allShaders.Select(s=>s.name).ToArray());
string sn=(customTargetSh?customTargetSh.name:allShaders[convShaderIdx].name).ToLower();
convTarget=sn.Contains("poiyomi")?0:sn.Contains("liltoon")?1:2;
if(EditorGUI.EndChangeCheck()||convOutDir=="Assets/Converted_Materials")convOutDir=$"Assets/Converted_{(convTarget==0?"Poiyomi":convTarget==1?"lilToon":"Hibiki")}";
}
customTargetSh=(Shader)EditorGUILayout.ObjectField("Override Shader (Opt.)",customTargetSh,typeof(Shader),false);
EditorGUILayout.BeginHorizontal();convOutDir=EditorGUILayout.TextField("Output Folder",convOutDir);if(GUILayout.Button("Browse",GUILayout.Width(58))){var s=EditorUtility.OpenFolderPanel("Select Output Folder",Application.dataPath,"");if(!string.IsNullOrEmpty(s)){int idx=s.IndexOf("Assets");convOutDir=idx>=0?s.Substring(idx).Replace("\\","/"):convOutDir;}}if(GUILayout.Button("Create",GUILayout.Width(55))){string dir=string.IsNullOrWhiteSpace(convOutDir)?"Assets/Converted_Materials":convOutDir.TrimEnd('/','\\');if(!dir.StartsWith("Assets"))dir="Assets/"+dir.TrimStart('/','\\');if(!AssetDatabase.IsValidFolder(dir)){Directory.CreateDirectory(Path.Combine(Directory.GetParent(Application.dataPath).FullName,dir));AssetDatabase.Refresh();}convStatus=$"Folder ready: {dir}";}EditorGUILayout.EndHorizontal();
EditorGUILayout.BeginHorizontal();convAssistive=EditorGUILayout.ToggleLeft("Assistive Mode (Side-by-Side)",convAssistive,GUILayout.Width(205));convDebugMode=EditorGUILayout.ToggleLeft("Debug Audit",convDebugMode,GUILayout.Width(95));convBackup=EditorGUILayout.ToggleLeft("Save Copy",convBackup,GUILayout.Width(85));convStrugglesOnly=EditorGUILayout.ToggleLeft("Struggles Only",convStrugglesOnly);EditorGUILayout.EndHorizontal();
EditorGUILayout.Space(3);EditorGUILayout.BeginHorizontal();GUI.backgroundColor=new Color(0.35f,0.72f,0.95f);if(GUILayout.Button("1. Run Pre-Conversion Audit",GUILayout.Height(26)))RunConversionAudit();GUI.backgroundColor=new Color(0.35f,0.85f,0.45f);GUI.enabled=!convDebugMode||convAudited;if(GUILayout.Button("2. Approve & Create Materials",GUILayout.Height(26))){ExecuteConversion();}GUI.enabled=true;GUI.backgroundColor=new Color(0.95f,0.75f,0.3f);if(GUILayout.Button("3. Export Audit Report",GUILayout.Height(26),GUILayout.Width(160))){if(!convAudited)RunConversionAudit();ExportConversionAudit();}GUI.backgroundColor=Color.white;EditorGUILayout.EndHorizontal();
if(convStatus!="")EditorGUILayout.HelpBox(convStatus,MessageType.Info);EditorGUILayout.EndVertical();
if(convAssistive&&(convSrcMat||convDstMat)){
if(lSrc!=convSrcMat||lDst!=convDstMat||lPlanCnt!=convPlan.Count||lStrug!=convStrugglesOnly)BuildAssistiveCache();
float paneH=Mathf.Max(220f,position.height-295f);EditorGUILayout.BeginHorizontal();
EditorGUILayout.BeginVertical("box",GUILayout.Width(position.width*0.48f));GUILayout.Label($"<b><color=#7CC7FF>ORIGINAL: {(convSrcMat?convSrcMat.name:"None")}</color></b>",rich);
if(convSrcMat){GUILayout.Label($"Shader: {convSrcMat.shader.name}",EditorStyles.miniLabel);convLeftScroll=EditorGUILayout.BeginScrollView(convLeftScroll,GUILayout.Height(paneH));if(cLeftLines.Count>0){Rect lTot=GUILayoutUtility.GetRect(10,cLeftLines.Count*18f,GUILayout.ExpandWidth(true));int lF=Mathf.Max(0,Mathf.FloorToInt(convLeftScroll.y/18f)-2);int lL=Mathf.Min(cLeftLines.Count-1,lF+Mathf.CeilToInt(paneH/18f)+6);for(int i=lF;i<=lL;i++)GUI.Label(new Rect(lTot.x,lTot.y+i*18f,lTot.width,18f),cLeftLines[i],convLineStyle);}EditorGUILayout.EndScrollView();}EditorGUILayout.EndVertical();
EditorGUILayout.BeginVertical("box",GUILayout.ExpandWidth(true));EditorGUILayout.BeginHorizontal();GUILayout.Label("<b><color=#51CF66>TARGET:</color></b>",rich,GUILayout.Width(55));convDstMat=(Material)EditorGUILayout.ObjectField(convDstMat,typeof(Material),false);EditorGUILayout.EndHorizontal();
if(AssetDatabase.IsValidFolder(convOutDir)&&(lastOutDir!=convOutDir||EditorApplication.timeSinceStartup-lastCacheTime>4.0)){lastOutDir=convOutDir;lastCacheTime=EditorApplication.timeSinceStartup;cachedOutMats=AssetDatabase.FindAssets("t:Material",new[]{convOutDir}).Select(g=>AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g))).Where(m=>m).OrderBy(m=>m.name).ToList();cachedOutNames=cachedOutMats.Select(m=>m.name).ToArray();}
if(cachedOutMats.Count>0){int cur=Mathf.Max(0,cachedOutMats.IndexOf(convDstMat));EditorGUI.BeginChangeCheck();int nxt=EditorGUILayout.Popup($"Folder Mats ({cachedOutMats.Count})",cur,cachedOutNames);if(EditorGUI.EndChangeCheck()||convDstMat==null){convDstMat=cachedOutMats[nxt];int sIdx=cInputs.FindIndex(m=>convDstMat.name.StartsWith(m.name,System.StringComparison.OrdinalIgnoreCase));if(sIdx>=0){convSelIdx=sIdx;convSrcMat=cInputs[sIdx];}}}
if(convDstMat){GUILayout.Label($"Shader: {convDstMat.shader.name}",EditorStyles.miniLabel);foreach(var r in cR){string pn=r.p;var pt=r.t;GUI.backgroundColor=new Color(1f,0.35f,0.35f);EditorGUILayout.BeginVertical("box");GUILayout.Label($"<color=#FF4C4C><b>[STRUGGLE] {pn}</b> -> {r.w}</color>",rich);EditorGUILayout.BeginHorizontal();GUILayout.Label($"<color=#FF4C4C><b>{pn}</b></color>",rich,GUILayout.Width(135));EditorGUI.BeginChangeCheck();if(pt==ShaderPropertyType.Color){var v=EditorGUILayout.ColorField(convDstMat.GetColor(pn));if(EditorGUI.EndChangeCheck()){Undo.RecordObject(convDstMat,"Edit Mat");convDstMat.SetColor(pn,v);}}else if(pt==ShaderPropertyType.Texture){var v=(Texture)EditorGUILayout.ObjectField(convDstMat.GetTexture(pn),typeof(Texture),false);if(EditorGUI.EndChangeCheck()){Undo.RecordObject(convDstMat,"Edit Mat");convDstMat.SetTexture(pn,v);lDst=null;}}else if(pt==ShaderPropertyType.Float||pt==ShaderPropertyType.Range){float v=EditorGUILayout.FloatField(convDstMat.GetFloat(pn));if(EditorGUI.EndChangeCheck()){Undo.RecordObject(convDstMat,"Edit Mat");convDstMat.SetFloat(pn,v);}}EditorGUILayout.EndHorizontal();EditorGUILayout.EndVertical();GUI.backgroundColor=Color.white;}
float rH=Mathf.Max(140f,position.height-320f-(cR.Count*48f));convRightScroll=EditorGUILayout.BeginScrollView(convRightScroll,GUILayout.Height(rH));
if(cRightLines.Count>0){Rect rTot=GUILayoutUtility.GetRect(10,cRightLines.Count*18f,GUILayout.ExpandWidth(true));int rF=Mathf.Max(0,Mathf.FloorToInt(convRightScroll.y/18f)-2);int rL=Mathf.Min(cRightLines.Count-1,rF+Mathf.CeilToInt(rH/18f)+6);for(int i=rF;i<=rL;i++)GUI.Label(new Rect(rTot.x,rTot.y+i*18f,rTot.width,18f),cRightLines[i],convLineStyle);}
EditorGUILayout.EndScrollView();}else EditorGUILayout.HelpBox("Click '2. Approve & Create Materials' to generate Target Material.",MessageType.None);EditorGUILayout.EndVertical();EditorGUILayout.EndHorizontal();}}
List<Material> GetConverterInputs(){
var l=new List<Material>();
if(convInputMode==0&&convAvatar){foreach(var r in convAvatar.GetComponentsInChildren<Renderer>(true))foreach(var m in r.sharedMaterials)if(m&&!l.Contains(m))l.Add(m);}
else if(convInputMode==1)l.AddRange(convMats.Where(m=>m).Distinct());
return l;
}
void ExportConversionAudit(){
if(convPlan.Count==0){convStatus="Nothing to export—run Pre-Conversion Audit first!";return;}
Directory.CreateDirectory(outDir);
var issues=convPlan.Where(x=>x.isWarn).ToList();
var sb=new StringBuilder($"=== CROSS-SHADER CONVERSION AUDIT REPORT ===\nGenerated: {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}\nTarget Family: {(convTarget==0?"Poiyomi":convTarget==1?"lilToon":"Hibiki")} | Total Audited: {convPlan.Count} | Total Issues/Gaps: {issues.Count}\n\n");
var csv=new StringBuilder("Material,Category,Source_Property,Target_Property,Value,Issue_Reason\n");
foreach(var grp in issues.GroupBy(x=>x.mat)){
sb.AppendLine($"============================================================\nMaterial: {grp.Key} ({grp.Count()} issues/gaps)\n============================================================");
foreach(var it in grp){
sb.AppendLine($"  [!] {it.srcProp} -> {(string.IsNullOrEmpty(it.dstProp)?"(Unmapped)":it.dstProp)} [{it.label}]");
sb.AppendLine($"      Reason: {it.warnMsg}");
csv.AppendLine($"\"{grp.Key}\",\"{it.label}\",\"{it.srcProp}\",\"{it.dstProp}\",\"{(it.valStr??"").Replace("\"","'")}\",\"{it.warnMsg.Replace("\"","'")}\"");
}
sb.AppendLine("");
}
string txtPath=Path.Combine(outDir,"Conversion_Audit_Report.txt").Replace("\\","/");
string csvPath=Path.Combine(outDir,"Conversion_Audit_Report.csv").Replace("\\","/");
File.WriteAllText(txtPath,sb.ToString());
File.WriteAllText(csvPath,csv.ToString());
AssetDatabase.Refresh();
convStatus=$"Exported {issues.Count} issues/gaps across {issues.GroupBy(x=>x.mat).Count()} material(s) -> Conversion_Audit_Report.txt & .csv";
EditorUtility.RevealInFinder(txtPath);
}
Shader auditedTarget;
Dictionary<Material, Shader> auditedInputs = new();

void RunConversionAudit()
{
    convPlan.Clear();
    convAudited = false;
    lSrc = null;
    lPlanCnt = -1;
    var inputs = GetConverterInputs();
    var target = FindTargetShader();
    if (inputs.Count == 0 || !target)
    {
        convStatus = "Assign source materials and a target shader before auditing.";
        return;
    }

    auditedTarget = target;
    auditedInputs = inputs.ToDictionary(material => material, material => material.shader);
    int targetFamily = ShaderNamespaceRegistry.FamilyOf(target);
    var preview = new Material(target);
    string targetRenderType = preview.GetTag("RenderType", false, "Opaque");
    DestroyImmediate(preview);
    foreach (var source in inputs)
    {
        var shader = source.shader;
        if (shader.name.StartsWith("Hidden/Locked/", System.StringComparison.OrdinalIgnoreCase))
        {
            AddConversionItem(source, "Locked Shader", shader.name, "", "", "Unlock this material before conversion.");
            continue;
        }

        if (shader != target && source.GetTag("RenderType", false, "Opaque") != targetRenderType)
            AddConversionItem(source, "Render Type", "", "RenderType", targetRenderType,
                "Target shader defaults to a different render type. Check its rendering mode and alpha behavior.");

        int sourceFamily = ShaderNamespaceRegistry.FamilyOf(shader);
        var rows = ShaderNamespaceRegistry.Map
            .Where(row => !string.IsNullOrWhiteSpace(ShaderNamespaceRegistry.ResolveTarget(sourceFamily, row)))
            .ToLookup(row => ShaderNamespaceRegistry.ResolveTarget(sourceFamily, row));
        var claimed = new HashSet<string>();
        for (int index = 0; index < shader.GetPropertyCount(); index++)
        {
            string property = shader.GetPropertyName(index);
            if (IsUiNoiseProp(property)) continue;
            var type = shader.GetPropertyType(index);
            if (type == ShaderPropertyType.Texture && !source.GetTexture(property)) continue;

            var candidates = rows[property]
                .Select(row => (property: ShaderNamespaceRegistry.ResolveTarget(targetFamily, row), label: row.Label))
                .Where(row => !string.IsNullOrWhiteSpace(row.property))
                .ToList();
            if (sourceFamily == targetFamily || sourceFamily < 0 || targetFamily < 0)
                candidates.Insert(0, (property, property));

            var match = candidates.FirstOrDefault(row => CompatibleProperty(source, index, target, row.property));
            if (match.property == null)
            {
                if (ConversionValueIsSet(source, index, property, type))
                    AddConversionItem(source, candidates.FirstOrDefault().label ?? property, "", property,
                        Val(source, property, type), "No compatible destination property.");
                continue;
            }
            if (!claimed.Add(match.property))
            {
                if (ConversionValueIsSet(source, index, property, type))
                    AddConversionItem(source, match.label, "", property, Val(source, property, type),
                        $"Another source property already maps to {match.property}.");
                continue;
            }

            string warning = "";
            if (MaterialCompareWindow.IsSaturationTransfer(property, match.property))
                warning = "Transfers global saturation only. Check color-adjust masks and other color controls separately.";
            if (type == ShaderPropertyType.Texture && sourceFamily != targetFamily)
            {
                if (match.label.IndexOf("mask", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    warning = "Verify mask channels and blending in the target preview.";
                if ((target.GetPropertyFlags(target.FindPropertyIndex(match.property)) & ShaderPropertyFlags.NoScaleOffset) != 0 &&
                    (source.GetTextureScale(property) != Vector2.one || source.GetTextureOffset(property) != Vector2.zero))
                    warning += " Target slot may ignore tiling and offset.";
            }
            AddConversionItem(source, match.label, match.property, property, Val(source, property, type), warning.Trim());
        }
    }

    ShaderAIStateExporter.WriteState(inputs, outDir);
    convAudited = true;
    convStatus = $"Audit complete. {convPlan.Count(item => item.approved)} properties ready, {convPlan.Count(item => item.isWarn)} to review.";
}

void AddConversionItem(Material source, string label, string destination, string property, string value, string warning)
{
    convPlan.Add(new ConvItem
    {
        source = source, mat = source.name, label = label, srcProp = property, dstProp = destination,
        valStr = value, warnMsg = warning, isWarn = warning != "", approved = destination != ""
    });
}

static bool ConversionValueIsSet(Material material, int index, string property, ShaderPropertyType type)
{
    switch (type)
    {
        case ShaderPropertyType.Texture: return material.GetTexture(property) != null;
        case ShaderPropertyType.Int: return material.GetInt(property) != material.shader.GetPropertyDefaultIntValue(index);
        case ShaderPropertyType.Color: return (Vector4)material.GetColor(property) != material.shader.GetPropertyDefaultVectorValue(index);
        case ShaderPropertyType.Vector: return material.GetVector(property) != material.shader.GetPropertyDefaultVectorValue(index);
        default: return !Mathf.Approximately(material.GetFloat(property), material.shader.GetPropertyDefaultFloatValue(index));
    }
}

static bool CompatibleProperty(Material material, int sourceIndex, Shader target, string destination)
{
    var source = material.shader;
    int targetIndex = target.FindPropertyIndex(destination);
    if (targetIndex < 0) return false;
    var from = source.GetPropertyType(sourceIndex);
    var to = target.GetPropertyType(targetIndex);
    string property = source.GetPropertyName(sourceIndex);
    if (MaterialCompareWindow.IsSaturationTransfer(property, destination))
        return (property == "_MainTexHSVG" ? from == ShaderPropertyType.Vector : from == ShaderPropertyType.Range) &&
            (destination == "_MainTexHSVG" ? to == ShaderPropertyType.Vector : to == ShaderPropertyType.Range);
    if (from == ShaderPropertyType.Texture && to == ShaderPropertyType.Texture)
        return source.GetPropertyTextureDimension(sourceIndex) == target.GetPropertyTextureDimension(targetIndex);
    if (IsChannelConversion(property, from, destination, to))
        return Mathf.Approximately(material.GetFloat(property), Mathf.Round(material.GetFloat(property))) &&
               material.GetFloat(property) >= 0 && material.GetFloat(property) <= 3;
    if (IsChannelConversion(destination, to, property, from))
        return OneHotChannel(material.GetVector(property)) >= 0;
    return from == to ||
        ((from == ShaderPropertyType.Float || from == ShaderPropertyType.Range) &&
         (to == ShaderPropertyType.Float || to == ShaderPropertyType.Range));
}

static bool IsChannelConversion(string scalar, ShaderPropertyType scalarType, string vector, ShaderPropertyType vectorType)
{
    return (scalarType == ShaderPropertyType.Float || scalarType == ShaderPropertyType.Range) &&
        vectorType == ShaderPropertyType.Vector && scalar.EndsWith("Channel") && vector.EndsWith("MaskTex_Channel");
}

static int OneHotChannel(Vector4 value)
{
    for (int channel = 0; channel < 4; channel++)
    {
        Vector4 selector = Vector4.zero;
        selector[channel] = 1;
        if (value == selector) return channel;
    }
    return -1;
}

void ExecuteConversion()
{
    var inputs = GetConverterInputs();
    var target = FindTargetShader();
    if (!convAudited || target != auditedTarget || inputs.Count != auditedInputs.Count ||
        inputs.Any(source => !auditedInputs.TryGetValue(source, out var shader) || shader != source.shader))
    {
        bool hadAudit = convAudited;
        RunConversionAudit();
        if (!convAudited || hadAudit) return;
    }

    string directory = string.IsNullOrWhiteSpace(convOutDir) ? "Assets/Converted_Materials" : convOutDir.Trim().Replace('\\', '/').TrimEnd('/');
    if (directory != "Assets" && !directory.StartsWith("Assets/")) directory = "Assets/" + directory.TrimStart('/');
    if (convBackup && !AssetDatabase.IsValidFolder(directory))
    {
        Directory.CreateDirectory(Path.Combine(Directory.GetParent(Application.dataPath).FullName, directory));
        AssetDatabase.Refresh();
    }

    int count = 0;
    foreach (var source in inputs)
    {
        var items = convPlan.Where(item => item.source == source && item.approved).ToList();
        if (items.Count == 0) continue;

        var destination = source.shader == target ? new Material(source) : new Material(target);
        destination.name = source.name;
        if (ShaderNamespaceRegistry.FamilyOf(target) == 2 && ShaderNamespaceRegistry.FamilyOf(source.shader) != 2)
        {
            foreach (var item in items.Where(item => item.dstProp.EndsWith("MaskTex")))
            {
                string strength = item.dstProp.Substring(0, item.dstProp.Length - 3) + "_Strength";
                if (destination.HasFloat(strength)) destination.SetFloat(strength, 1);
            }
        }
        foreach (var item in items) CopyConversionProperty(source, destination, item);
        MaterialCompareWindow.ConvertPoiyomiLayers(source, destination);
        if (source.GetTag("RenderType", false, "Opaque") == destination.GetTag("RenderType", false, "Opaque"))
            destination.renderQueue = source.renderQueue;
        if (ShaderNamespaceRegistry.FamilyOf(target) == 2)
            MaterialCompareWindow.SyncAllToggles(destination);

        if (convBackup)
        {
            string name = string.Concat(source.name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
            string path = AssetDatabase.GenerateUniqueAssetPath($"{directory}/{name}_{target.name.Split('/').Last()}.mat");
            AssetDatabase.CreateAsset(destination, path);
        }
        else
        {
            Undo.RecordObject(source, "Convert Shader");
            EditorUtility.CopySerialized(destination, source);
            DestroyImmediate(destination);
            destination = source;
            EditorUtility.SetDirty(destination);
        }
        convDstMap[source] = destination;
        if (source == convSrcMat || !convDstMat) convDstMat = destination;
        count++;
    }
    AssetDatabase.SaveAssets();
    lastCacheTime = 0;
    convAudited = false;
    convStatus = $"Converted {count} of {inputs.Count} materials.";
}

static void CopyConversionProperty(Material source, Material destination, ConvItem item)
{
    string from = item.srcProp;
    string to = item.dstProp;
    if (MaterialCompareWindow.CopySaturation(source, from, destination, to)) return;
    var sourceType = source.shader.GetPropertyType(source.shader.FindPropertyIndex(from));
    var destinationType = destination.shader.GetPropertyType(destination.shader.FindPropertyIndex(to));
    if (IsChannelConversion(from, sourceType, to, destinationType))
    {
        int channel = Mathf.RoundToInt(source.GetFloat(from));
        if (channel >= 0 && channel < 4)
        {
            Vector4 selector = Vector4.zero;
            selector[channel] = 1;
            destination.SetVector(to, selector);
        }
        return;
    }
    if (IsChannelConversion(to, destinationType, from, sourceType))
    {
        int channel = OneHotChannel(source.GetVector(from));
        if (channel >= 0) destination.SetFloat(to, channel);
        return;
    }
    switch (sourceType)
    {
        case ShaderPropertyType.Texture:
            destination.SetTexture(to, source.GetTexture(from));
            destination.SetTextureScale(to, source.GetTextureScale(from));
            destination.SetTextureOffset(to, source.GetTextureOffset(from));
            MaterialCompareWindow.SyncHibikiTextureSlot(source, from, destination, to);
            break;
        case ShaderPropertyType.Color: destination.SetColor(to, source.GetColor(from)); break;
        case ShaderPropertyType.Vector: destination.SetVector(to, source.GetVector(from)); break;
        case ShaderPropertyType.Int: destination.SetInt(to, source.GetInt(from)); break;
        default: destination.SetFloat(to, source.GetFloat(from)); break;
    }
}

void ExportCSV(){
var list=mats.Where(m=>m).Distinct().ToList();if(list.Count==0)return;if(autoUnlock)UnlockMaterials(list);Directory.CreateDirectory(outDir);
var rows=new Dictionary<string,Dictionary<string,string>>();
foreach(var m in list){var s=m.shader;
for(int i=0;i<s.GetPropertyCount();i++){
var n=s.GetPropertyName(i);var desc=CleanDesc(s.GetPropertyDescription(i));
if(n.StartsWith("m_")||n.StartsWith("s_")||n.StartsWith("footer_")||n=="_DummyProperty"||n.StartsWith("_ShaderUIWarning"))continue;
var key=$"[{GetCat(n,desc)}] {n} ({desc})";
if(!rows.ContainsKey(key))rows[key]=new();
rows[key][m.name]=Val(m,n,s.GetPropertyType(i)).Replace(",",";");
}}
var sb=new StringBuilder("Category & Property,"+string.Join(",",list.Select(m=>m.name))+"\n");
foreach(var r in rows.OrderBy(x=>x.Key))sb.AppendLine($"\"{r.Key}\","+string.Join(",",list.Select(m=>r.Value.ContainsKey(m.name)?$"\"{r.Value[m.name]}\"":"\"-\"")));
string f=$"{outDir}/CrossShader_Map.csv";File.WriteAllText(f,sb.ToString());AssetDatabase.Refresh();
status=$"Saved CSV Map -> {f}";EditorUtility.RevealInFinder(f);
}
void UnlockMaterials(List<Material> list){
var locked=list.Where(m=>m&&m.shader&&(m.shader.name.StartsWith("Hidden/Locked/")||m.HasProperty("_ShaderOptimizerEnabled")&&m.GetFloat("_ShaderOptimizerEnabled")>0.5f||m.shader.name.Contains("lilToon")&&m.shader.name.StartsWith("Hidden/"))).ToList();
if(locked.Count==0)return;
var poiType=System.AppDomain.CurrentDomain.GetAssemblies().SelectMany(a=>{try{return a.GetTypes();}catch{return new System.Type[0];}}).FirstOrDefault(t=>t.FullName=="Thry.ShaderOptimizer");
var poiMethod=poiType?.GetMethod("UnlockMaterials",System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static);
if(poiMethod!=null){try{poiMethod.Invoke(null,new object[]{locked});}catch{}}
var lilType=System.AppDomain.CurrentDomain.GetAssemblies().SelectMany(a=>{try{return a.GetTypes();}catch{return new System.Type[0];}}).FirstOrDefault(t=>t.Name=="lilMaterialUtils"||t.Name=="lilToonInspector");
var lilMethod=lilType?.GetMethod("UnlockMaterial",System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
if(lilMethod!=null){foreach(var m in locked)try{lilMethod.Invoke(null,new object[]{m});}catch{}}
AssetDatabase.SaveAssets();AssetDatabase.Refresh();
Debug.Log($"[ShaderLogger] Attempted auto-unlock on {locked.Count} material(s).");
}
void RefreshProjectShaders(){
projShaders.Clear();
foreach(var guid in AssetDatabase.FindAssets("t:Shader")){
string sp=AssetDatabase.GUIDToAssetPath(guid);
if(!sp.StartsWith("Assets/")&&!sp.StartsWith("Packages/"))continue;
var sh=AssetDatabase.LoadAssetAtPath<Shader>(sp);
if(sh&&!sh.name.StartsWith("Hidden/")&&(sh.name.ToLower().Contains("poiyomi")||sh.name.ToLower().Contains("liltoon")||sh.name.ToLower().Contains("hibiki")||sp.StartsWith("Assets/")))
projShaders.Add(new ShadEntry{shader=sh,path=sp});
}projShaders=projShaders.OrderBy(x=>x.shader.name).ToList();
}
void ScanShadersToLog(){
var sel=projShaders.Where(x=>x.sel&&x.shader).ToList();if(sel.Count==0){status="Check at least one shader first!";return;}
Directory.CreateDirectory(outDir);var sb=new StringBuilder($"=== GROUPED SHADER FAMILY SCHEMA SCAN ({sel.Count} Shaders Checked) ===\n");
var fams=sel.GroupBy(x=>{string n=x.shader.name.ToLower();return n.Contains("poiyomi")?"POIYOMI FAMILY":n.Contains("liltoon")?"LILTOON FAMILY":n.Contains("hibiki")?"HIBIKI FAMILY":"OTHER SHADERS";});
foreach(var fam in fams){
sb.AppendLine($"\n============================================================\n{fam.Key} ({fam.Count()} Shader Variants Merged)\n============================================================");
foreach(var x in fam)sb.AppendLine($"  * {x.shader.name} [{x.path}]");
var kws=new SortedSet<string>();var props=new Dictionary<string,(string cat,string desc,string type,HashSet<string> variants)>();
foreach(var se in fam){
var s=se.shader;foreach(var k in s.keywordSpace.keywords)kws.Add(k.name);
for(int i=0;i<s.GetPropertyCount();i++){
string n=s.GetPropertyName(i);if(hideUiProps&&(n.StartsWith("m_")||n.StartsWith("s_")||n.StartsWith("footer_")||n.StartsWith("_Hibiki")))continue;
if(!props.ContainsKey(n))props[n]=(GetCat(n,s.GetPropertyDescription(i)),CleanDesc(s.GetPropertyDescription(i)),s.GetPropertyType(i).ToString(),new HashSet<string>());
props[n].variants.Add(s.name.Split('/').Last());
}}
sb.AppendLine($"\n[ UNIQUE KEYWORDS ({kws.Count}) ]");foreach(var k in kws)sb.AppendLine($"  - {k}");
sb.AppendLine($"\n[ MERGED UNIQUE PROPERTIES ({props.Count}) ]");
foreach(var kv in props.OrderBy(x=>x.Value.cat).ThenBy(x=>x.Key))sb.AppendLine($"  - [{kv.Value.cat}] {kv.Key} (\"{kv.Value.desc}\" | {kv.Value.type}) [In {kv.Value.variants.Count}/{fam.Count()} variants]");
}
string f=$"{outDir}/ShaderSchemas_Log.txt";previewTxt=sb.ToString();dirtyView=true;File.WriteAllText(f,previewTxt);AssetDatabase.Refresh();
status=$"Merged {sel.Count} shader(s) into {f}";EditorUtility.RevealInFinder(f);
}
void AddShadersToDictionary(){
var sel=projShaders.Where(x=>x.sel&&x.shader).ToList();if(sel.Count==0){status="Check at least one shader first!";return;}
int added=0;
foreach(var se in sel){
var s=se.shader;string sn=s.name.ToLower();
int fam=sn.Contains("poiyomi")?0:sn.Contains("liltoon")?1:sn.Contains("hibiki")?2:-1;
if(fam<0)continue;
for(int i=0;i<s.GetPropertyCount();i++){
string n=s.GetPropertyName(i);string d=CleanDesc(s.GetPropertyDescription(i));
if(IsUiNoiseProp(n))continue;
if(ShaderNamespaceRegistry.IsMappedProperty(n))continue;
ShaderNamespaceRegistry.Map.Add(new(GetCat(n,d),string.IsNullOrWhiteSpace(d)?n:d,fam==0?n:"",fam==1?n:"",fam==2?n:""));
added++;
}}
ShaderNamespaceRegistry.Save();
status=$"Added {added} new unmapped properties to Namespace Dictionary (marked as [GAP] for 3-way pairing)!";
}
void Export(){
var list=mats.Where(m=>m).Distinct().ToList();
if(list.Count==0){status="No materials in list! Click 'Grab All Mats' first.";Debug.LogWarning("[ShaderLogger] "+status);return;}
if(autoUnlock)UnlockMaterials(list);Directory.CreateDirectory(outDir);int files=0;string lastFile="";
if(mode==Mode.PerMaterial){foreach(var m in list){lastFile=$"{outDir}/Mat_{Clean(m.name)}.txt";File.WriteAllText(lastFile,Build(new[]{m},m.name));files++;}}
else if(mode==Mode.PerShaderName){foreach(var g in list.GroupBy(m=>m.shader)){lastFile=$"{outDir}/Shader_{Clean(g.Key.name)}.txt";File.WriteAllText(lastFile,Build(g,g.Key.name));files++;}}
else{var u=list.GroupBy(m=>$"{m.name}_{m.shader.name}_{string.Join(",",m.enabledKeywords.Select(k=>k.name).OrderBy(x=>x))}").Select(g=>g.First()).ToList();lastFile=$"{outDir}/Combined_Log.txt";previewTxt=Build(u,$"Combined ({u.Count} Unique)");dirtyView=true;File.WriteAllText(lastFile,previewTxt);files=1;}
status=$"Saved {files} file(s) at {System.DateTime.Now:HH:mm:ss} -> {(files==1?lastFile:outDir)}";
Debug.Log($"[ShaderLogger] {status}");
ShaderAIStateExporter.WriteState(list,outDir);AssetDatabase.Refresh();EditorUtility.RevealInFinder(files==1?lastFile:outDir);
}
void ExportDiff(){if(autoUnlock)UnlockMaterials(new List<Material>{diffA,diffB});
Directory.CreateDirectory(outDir);var sb=new StringBuilder($"=== CATEGORIZED DIFF: {diffA.name} vs {diffB.name} ===\nShaders: {diffA.shader.name} | {diffB.shader.name}\nQueue: {diffA.renderQueue} vs {diffB.renderQueue}\n\n[ KEYWORDS ]\n");
var kwA=new HashSet<string>(diffA.enabledKeywords.Select(k=>k.name));var kwB=new HashSet<string>(diffB.enabledKeywords.Select(k=>k.name));
foreach(var k in kwA.Except(kwB))sb.AppendLine($"  [Only in {diffA.name}] {k}");
foreach(var k in kwB.Except(kwA))sb.AppendLine($"  [Only in {diffB.name}] {k}");
var s=diffA.shader;var groups=new Dictionary<string,List<string>>();
for(int i=0;i<s.GetPropertyCount();i++){
var n=s.GetPropertyName(i);if(!diffB.HasProperty(n))continue;var t=s.GetPropertyType(i);
var vA=Val(diffA,n,t);var vB=Val(diffB,n,t);
if(vA!=vB){var cat=GetCat(n,CleanDesc(s.GetPropertyDescription(i)));if(!groups.ContainsKey(cat))groups[cat]=new();groups[cat].Add($"  - {n} ({CleanDesc(s.GetPropertyDescription(i))}):\n      A ({diffA.name}): {vA}\n      B ({diffB.name}): {vB}");}
}
foreach(var g in groups){sb.AppendLine($"\n[ {g.Key} ]");foreach(var line in g.Value)sb.AppendLine(line);}
File.WriteAllText($"{outDir}/Diff_{Clean(diffA.name)}_vs_{Clean(diffB.name)}.txt",sb.ToString());
EditorUtility.RevealInFinder(outDir);
}
string BuildConflictWarnings(Material m){
var crit=new List<string>();var warn=new List<string>();var comp=new List<string>();string sh=m.shader.name.ToLower();
bool isPoi=sh.Contains("poiyomi"),isLil=sh.Contains("liltoon"),isHib=sh.Contains("hibiki");
var kws=new HashSet<string>(m.enabledKeywords.Select(k=>k.name));
var allKws=new HashSet<string>(m.shader.keywordSpace.keywords.Select(k=>k.name));

// 1. Cross-Shader Naming & Indexing Advisories (Yellow Warning) vs Hard Collisions (Red Critical)
if(isPoi&&m.HasProperty("_Matcap2Enable"))warn.Add("[WARNING - Indexing Convention] Poiyomi uses 0-based indexing (_Matcap2 = Layer 2, _Emission1 = Layer 2) vs Hibiki 1-based.");
if(isHib&&m.HasProperty("_Matcap1On"))warn.Add("[WARNING - Indexing Convention] Hibiki uses 1-based indexing (_Matcap1 = Layer 1, _EmissionOn = Layer 1) vs Poiyomi 0-based.");
if(m.HasProperty("_Base1")||m.HasProperty("_BaseColor1")||m.HasProperty("_Main1Tex")||m.HasProperty("_Color1"))crit.Add("[CRITICAL - Misnamed Base] Uses 1-based Base/Main naming (_Base1 / _Main1 / _Color1) instead of (_MainTex / _Main2ndTex / _Main3rdTex).");
if((m.HasProperty("_Main2ndTex")||m.HasProperty("_Emission2ndColor"))&&(m.HasProperty("_Matcap1On")||m.HasProperty("_Emission2On")))crit.Add("[CRITICAL - Mixed Naming] Mixes ordinal suffixes (2nd/3rd) with numeric suffixes (1/2/3).");

// 2. Leftover Foreign Keywords (Red Critical)
if(!isLil&&kws.Any(k=>k.StartsWith("LIL_")))crit.Add("[CRITICAL - Leftover Keywords] Active LIL_ keywords found on a non-lilToon shader.");
if(!isPoi&&kws.Any(k=>k.StartsWith("POI_")))crit.Add("[CRITICAL - Leftover Keywords] Active POI_ keywords found on a non-Poiyomi shader.");
if(!isHib&&kws.Any(k=>k.StartsWith("HIBIKI_")))crit.Add("[CRITICAL - Leftover Keywords] Active HIBIKI_ keywords found on a non-Hibiki shader.");
if((isLil||isHib)&&kws.Any(k=>k=="_SUNDISK_SIMPLE"||k=="EFFECT_BUMP"||k=="_SPECGLOSSMAP"))warn.Add("[WARNING - Leftover Standard Keywords] Unity Standard keywords (_SUNDISK_SIMPLE / EFFECT_BUMP) left on material.");

// 3. Comprehensive Hibiki Audit
if(isHib){
if(m.HasProperty("_HibikiInitialised")&&m.GetFloat("_HibikiInitialised")<0.5f)crit.Add("[CRITICAL - Hibiki Uninitialized] _HibikiInitialised is 0; open material in Hibiki Inspector to initialize.");
for(int i=0;i<m.shader.GetPropertyCount();i++){
string pn=m.shader.GetPropertyName(i);
if(pn.StartsWith("_")&&pn.EndsWith("On")&&m.shader.GetPropertyType(i)!=ShaderPropertyType.Texture){
string leftOut="HIBIKI_LEFT_OUT_"+pn.Substring(1);
if(m.GetFloat(pn)>0.5f&&kws.Contains(leftOut))crit.Add($"[CRITICAL - Hibiki Feature Stripped] {pn} is ON (1.0), but '{leftOut}' is enabled (missing from compiled variant)!");
else if(m.GetFloat(pn)<=0.5f&&allKws.Contains(leftOut)&&!kws.Contains(leftOut))warn.Add($"[WARNING - Unused Variant Included] {pn} is OFF (0.0), but '{leftOut}' is disabled (compiled into shader unnecessarily).");
}}
if(m.HasProperty("_GrabPassOn")&&m.GetFloat("_GrabPassOn")>0.5f&&m.renderQueue<2500)crit.Add($"[CRITICAL - Queue Mismatch] _GrabPassOn is ON, but Render Queue is {m.renderQueue} (needs >= 2500).");
}

// 4. Comprehensive Poiyomi Audit
if(isPoi){
if(sh.StartsWith("hidden/locked/"))warn.Add("[WARNING - Locked Poiyomi Shader] Keywords are baked into static #defines; unlock to inspect/convert full keyword state.");
else{
(string prop,string[] reqKws)[] poiChecks={
("_EnableEmission",new[]{"_EMISSION","POI_EMISSION"}),("_EnableEmission1",new[]{"POI_EMISSION1","POI_EMISSION"}),
("_MatcapEnable",new[]{"POI_MATCAP"}),("_Matcap2Enable",new[]{"POI_MATCAP2"}),
("_EnableRimLighting",new[]{"POI_RIM"}),("_EnableAudioLink",new[]{"POI_AUDIOLINK"}),
("_EnableOutlines",new[]{"POI_OUTLINE"}),("_EnableGrabpass",new[]{"POI_GRABPASS"}),("_GlitterEnable",new[]{"POI_GLITTER"})
};
foreach(var pc in poiChecks){
if(!m.HasProperty(pc.prop)||!pc.reqKws.Any(rk=>allKws.Contains(rk)))continue;
bool on=m.GetFloat(pc.prop)>0.5f;bool kwOn=pc.reqKws.Any(rk=>kws.Contains(rk));
if(on&&!kwOn)crit.Add($"[CRITICAL - Poiyomi Keyword Missing] {pc.prop} is ON (1.0), but keyword ({string.Join("/",pc.reqKws)}) is disabled!");
else if(!on&&kwOn)warn.Add($"[WARNING - Untoggled Keyword Active] {pc.prop} is OFF (0.0), but keyword ({string.Join("/",pc.reqKws)}) is still enabled.");
}}
if(m.HasProperty("_EnableGrabpass")&&m.GetFloat("_EnableGrabpass")>0.5f&&m.renderQueue<2500)crit.Add($"[CRITICAL - Queue Mismatch] _EnableGrabpass is ON, but Render Queue is {m.renderQueue} (needs >= 2500).");
}

// 5. Texture & Mask Color Space Audit (Red if active layer, Yellow if untoggled layer)
for(int i=0;i<m.shader.GetPropertyCount();i++){
if(m.shader.GetPropertyType(i)!=ShaderPropertyType.Texture)continue;
string pn=m.shader.GetPropertyName(i);var tx=m.GetTexture(pn);if(!tx)continue;
string pl=pn.ToLower();
if(pl.Contains("mask")||pl.Contains("bump")||pl.Contains("normal")){
var imp=AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(tx)) as TextureImporter;
if(imp!=null&&imp.sRGBTexture){
string prefix=System.Text.RegularExpressions.Regex.Replace(pn,"(MaskTex|Mask|Map|Tex)$","");
bool layerOff=(m.HasProperty(prefix+"On")&&m.GetFloat(prefix+"On")<=0.5f)||(m.HasProperty("_Use"+prefix.TrimStart('_'))&&m.GetFloat("_Use"+prefix.TrimStart('_'))<=0.5f)||(m.HasProperty("_Enable"+prefix.TrimStart('_'))&&m.GetFloat("_Enable"+prefix.TrimStart('_'))<=0.5f);
if(layerOff)warn.Add($"[WARNING - Untoggled Mask sRGB] '{tx.name}' on {pn} is sRGB (layer currently OFF, switch to Linear if enabled).");
else crit.Add($"[CRITICAL - Active Mask/Normal sRGB] '{tx.name}' on {pn} is imported as sRGB instead of Linear!");
}}}

// 6. Compatible Cross-Shader Features (Green)
if(m.HasProperty("_MainTex")&&m.HasProperty("_Color"))comp.Add("[COMPATIBLE] Base Color & Main Texture (_MainTex, _Color) match universal standard.");
if(m.HasProperty("_BumpMap")&&m.HasProperty("_BumpScale"))comp.Add("[COMPATIBLE] Normal Map & Scale (_BumpMap, _BumpScale) use standard cross-shader naming.");
if(m.HasProperty("_EmissionColor")&&m.HasProperty("_EmissionMap"))comp.Add("[COMPATIBLE] Primary Emission Color & Map (_EmissionColor, _EmissionMap) align across Poiyomi/lilToon/Hibiki.");
if(m.HasProperty("_Cull")&&m.HasProperty("_ZWrite")&&m.HasProperty("_ZTest")&&m.HasProperty("_StencilRef"))comp.Add("[COMPATIBLE] Core Rendering & Stencil pipeline (_Cull, _ZWrite, _ZTest, _StencilRef) uses standard Unity naming.");

// 7. Cross-Shader Feature & Missing Property Audit (Poiyomi <-> lilToon <-> Hibiki)
string curFam=isPoi?"Poiyomi":isLil?"lilToon":isHib?"Hibiki":m.shader.name;
foreach(var row in ShaderNamespaceRegistry.Map){
string myProp=isPoi?row.Poiyomi:isLil?row.LilToon:isHib?row.Hibiki:ShaderNamespaceRegistry.ResolveSource(m,row);
bool hasOnThis= !string.IsNullOrWhiteSpace(myProp) && m.HasProperty(myProp);
if(!hasOnThis){
var others=new List<string>();
if(!isPoi&&!string.IsNullOrWhiteSpace(row.Poiyomi))others.Add($"Poiyomi: {row.Poiyomi}");
if(!isLil&&!string.IsNullOrWhiteSpace(row.LilToon))others.Add($"lilToon: {row.LilToon}");
if(!isHib&&!string.IsNullOrWhiteSpace(row.Hibiki))others.Add($"Hibiki: {row.Hibiki}");
if(others.Count>0)warn.Add($"[WARNING - Missing on {curFam}] Shader '{m.shader.name}' lacks '{row.Label}' ({(string.IsNullOrWhiteSpace(myProp)?"Dictionary [GAP]":myProp+" not in shader")}) — supported in [{string.Join(" | ",others)}].");
}else{
int pIdx=m.shader.FindPropertyIndex(myProp);
var pt=pIdx>=0?m.shader.GetPropertyType(pIdx):ShaderPropertyType.Float;
bool active=pt==ShaderPropertyType.Texture?m.GetTexture(myProp)!=null:(pt==ShaderPropertyType.Float||pt==ShaderPropertyType.Range)?!Mathf.Approximately(m.GetFloat(myProp),m.shader.GetPropertyDefaultFloatValue(pIdx)):false;
if(active){
var missTargets=new List<string>();
if(!isPoi&&string.IsNullOrWhiteSpace(row.Poiyomi))missTargets.Add("Poiyomi");
if(!isLil&&string.IsNullOrWhiteSpace(row.LilToon))missTargets.Add("lilToon");
if(!isHib&&string.IsNullOrWhiteSpace(row.Hibiki))missTargets.Add("Hibiki");
if(missTargets.Count>0)warn.Add($"[WARNING - Cross-Shader Gap] Active '{row.Label}' ({myProp}) on {curFam} is missing/unimplemented in [{string.Join(", ",missTargets)}].");
}}}

var sb=new StringBuilder();
if(crit.Count>0){sb.AppendLine("\n[ ! CRITICAL ERRORS & MISSING KEYWORDS ! ]");foreach(var item in crit)sb.AppendLine("  [!] "+item);}
if(warn.Count>0){sb.AppendLine("\n[ ~ WARNINGS & UNTOGGLED ADVISORIES ~ ]");foreach(var item in warn)sb.AppendLine("  [~] "+item);}
if(comp.Count>0){sb.AppendLine("\n[ COMPATIBLE CROSS-SHADER FEATURES ]");foreach(var item in comp)sb.AppendLine("  [+] "+item);}
return sb.ToString();
}
string BuildSemanticMap(Material m){
var sb=new StringBuilder("\n[ SEMANTIC FEATURE EQUIVALENCE MAP (POIYOMI <-> LILTOON <-> HIBIKI) ]\n");
foreach(var x in ShaderNamespaceRegistry.Map){
string prop=ShaderNamespaceRegistry.ResolveSource(m,x);if(prop=="")continue;
int idx=m.shader.FindPropertyIndex(prop);
string val=idx>=0?Val(m,prop,m.shader.GetPropertyType(idx)):"N/A";
sb.AppendLine($"  - {x.Label,-24} | {val,-35} [Poi:{x.Poiyomi} | lil:{x.LilToon} | Hib:{x.Hibiki}]");
}return sb.ToString();
}
string Build(IEnumerable<Material> ms,string title){
var sb=new StringBuilder($"=== {title} | Generated: {System.DateTime.Now:yyyy-MM-dd HH:mm:ss} ===\n");string f=search.ToLower();
if(globKw){sb.AppendLine("--- GLOBAL KEYWORDS ---");foreach(var k in Shader.globalKeywords)if(Shader.IsKeywordEnabled(k))sb.AppendLine($"  [G] {k.name}");}
foreach(var m in ms){
var s=m.shader;sb.AppendLine($"\n============================================================\nMaterial: {m.name} | Path: {AssetDatabase.GetAssetPath(m)}\nShader: {s.name} | Queue: {m.renderQueue} | GPU Instancing: {m.enableInstancing}\n============================================================");
sb.AppendLine("\n[ ENABLED KEYWORDS ]");
foreach(var k in m.enabledKeywords.OrderBy(x=>x.name))if(f==""||k.name.ToLower().Contains(f))sb.AppendLine($"  [+] {k.name}");
if(disKw){sb.AppendLine("\n[ DISABLED SHADER KEYWORDS ]");var set=new HashSet<string>(m.enabledKeywords.Select(x=>x.name));foreach(var k in s.keywordSpace.keywords.OrderBy(x=>x.name))if(!set.Contains(k.name)&&(f==""||k.name.ToLower().Contains(f)))sb.AppendLine($"  [-] {k.name}");}
var groups=new Dictionary<string,List<string>>();
for(int i=0;i<s.GetPropertyCount();i++){
var n=s.GetPropertyName(i);var desc=CleanDesc(s.GetPropertyDescription(i));var t=s.GetPropertyType(i);
if(hideUiProps&&IsUiNoiseProp(n))continue;if(f!=""&&!n.ToLower().Contains(f)&&!desc.ToLower().Contains(f))continue;
if(t==ShaderPropertyType.Texture){var tx=m.GetTexture(n);if((hideNull||modOnly)&&!tx)continue;}
else if(modOnly){
if((t==ShaderPropertyType.Float||t==ShaderPropertyType.Range)&&Mathf.Approximately(m.GetFloat(n),s.GetPropertyDefaultFloatValue(i)))continue;
if(t==ShaderPropertyType.Int&&m.GetInt(n)==s.GetPropertyDefaultIntValue(i))continue;
if((t==ShaderPropertyType.Color||t==ShaderPropertyType.Vector)&&m.GetVector(n)==s.GetPropertyDefaultVectorValue(i))continue;
}
var cat=GetCat(n,desc);if(!groups.ContainsKey(cat))groups[cat]=new();
string tag=t==ShaderPropertyType.Texture?(n.ToLower().Contains("mask")||desc.ToLower().Contains("mask")?"[Mask] ":"[Tex] "):"";
groups[cat].Add($"  - {tag}{n} ({desc}): {Val(m,n,t)}");
}
sb.Append(BuildConflictWarnings(m));foreach(var g in groups){sb.AppendLine($"\n[ {g.Key} ]");foreach(var line in g.Value)sb.AppendLine(line);}sb.Append(BuildSemanticMap(m));
}return sb.ToString();
}
bool IsUiNoiseProp(string n)=>n.StartsWith("m_")||n.StartsWith("s_")||n.StartsWith("footer_")||n=="_DummyProperty"||n.StartsWith("_ShaderUIWarning")||n.StartsWith("_Hibiki")||n.EndsWith("_DriveFrom")||n.EndsWith("_DriveRange")||n.EndsWith("_Slice")||n.EndsWith("_Array")||n.EndsWith("ThemeIndex")||n.StartsWith("_eg")||n.StartsWith("_e2g")||n.StartsWith("_UDIMDiscardRow")||n.StartsWith("_FFBF")||n.EndsWith("Help")||n.EndsWith("Help0")||n.EndsWith("Help1")||n=="_ForgotToLockMaterial"||n=="_ShaderOptimizerEnabled"||System.Text.RegularExpressions.Regex.IsMatch(n,"_(Slot[0-3]|(Alpha)?Key[0-7]|Settings)$");
string CleanDesc(string d){
int idx=d.IndexOf("--{");if(idx>=0)d=d.Substring(0,idx);
idx=d.IndexOf("{");if(idx>=0)d=d.Substring(0,idx);
d=System.Text.RegularExpressions.Regex.Replace(d,"<.*?>","").Replace(";","").Trim();
return d.StartsWith("s")&&d.Length>1&&char.IsUpper(d[1])?d.Substring(1):d;
}
string GetCat(string n,string d){
string l=n.ToLower();
if(l.Contains("outline")||l.StartsWith("_line"))return "OUTLINE";
if(l.Contains("fur")||l.Contains("tess")||l.Contains("refraction")||l.Contains("gem"))return "FUR / TESSELLATION / GEM / REFRACTION";
if(l.Contains("emission2nd")||l.Contains("emission1")||l.Contains("emissiveblink1")||l.Contains("emissivescroll1"))return "EMISSION 2ND / LAYER 2";
if(l.Contains("emission"))return "EMISSION (LAYER 1)";
if(l.Contains("main3rd")||l.Contains("color3rd"))return "MAIN COLOR 3RD";
if(l.Contains("main2nd")||l.Contains("color2nd"))return "MAIN COLOR 2ND";
if(l.Contains("alphamask"))return "ALPHA MASK";
if(l.Contains("maintex")||l=="_color"||l.Contains("maingradation")||l.Contains("maincoloradjust")||l=="_basemap"||l=="_basecolor"||l=="_basecolormap")return "MAIN COLOR (BASE)";
if(l.Contains("bump2nd"))return "NORMAL MAP 2ND";
if(l.Contains("bump"))return "NORMAL MAP";
if(l.Contains("anisotropy")||l.Contains("backlight"))return "ANISOTROPY & BACKLIGHT";
if(l.Contains("rimshade"))return "RIM SHADE";
if(l.Contains("shadow"))return "SHADOW & AO";
if(l.Contains("matcap2nd")||l.StartsWith("_matcap2")||l.StartsWith("_matcap3")||l.StartsWith("_matcap4"))return "MATCAP 2ND / EXTRA LAYERS";
if(l.Contains("matcap"))return "MATCAP (LAYER 1)";
if(l.Contains("reflection")||l.Contains("metallic")||l.Contains("smoothness")||l.Contains("specular"))return "REFLECTION & METALLIC";
if(l.Contains("rim"))return "RIM LIGHT";
if(l.Contains("glitter"))return "GLITTER";
if(l.Contains("parallax")||l.Contains("distancefade"))return "PARALLAX & DISTANCE FADE";
if(l.Contains("audiolink"))return "AUDIOLINK";
if(l.Contains("dissolve")||l.Contains("idmask")||l.Contains("udim"))return "DISSOLVE, ID MASK & UDIM";
if(l.Contains("stencil")||l.Contains("cull")||l.Contains("blend")||l.Contains("zwrite")||l.Contains("ztest")||l.Contains("colormask")||l.Contains("offsetfactor"))return "STENCIL & RENDERING PIPELINE";
if(l.Contains("cutoff")||l.Contains("light")||l.Contains("unlit")||l.Contains("alphaboost")||l.Contains("backfacecolor")||l.Contains("flipnormal")||l.Contains("precolor"))return "BASE & LIGHTING";
return "OTHER / INTERNAL";
}
string TexDetails(Material m,string n){
var tx=m.GetTexture(n);if(!tx)return "None";
string path=AssetDatabase.GetAssetPath(tx);
var imp=AssetImporter.GetAtPath(path) as TextureImporter;
string cs=imp!=null?(imp.sRGBTexture?"sRGB":"Linear"):(tx.isDataSRGB?"sRGB":"Linear");
string uv=m.HasProperty(n+"_UV")?$"{m.GetFloat(n+"_UV")}":m.HasProperty(n+"_UVMode")?$"{m.GetFloat(n+"_UVMode")}":m.HasProperty(n+"_Slot1")?$"Slot1:{m.GetVector(n+"_Slot1")}":"UV0";
string ch=m.HasVector(n+"_Channel")?$" | Ch:{m.GetVector(n+"_Channel")}":m.HasProperty(n+"Channel")?$" | Ch:{m.GetFloat(n+"Channel")}":"";
var sc=m.GetTextureScale(n);var of=m.GetTextureOffset(n);
string st=(sc!=Vector2.one||of!=Vector2.zero)?$" | Tiling:{sc} Off:{of}":"";
string pStr=showTexPaths?$" [{path}]":"";
return $"{tx.name} ({tx.width}x{tx.height}, {cs}, UV:{uv}{ch}{st}){pStr}";
}
string Val(Material m,string n,ShaderPropertyType t)=>t==ShaderPropertyType.Texture?TexDetails(m,n):t==ShaderPropertyType.Color?$"{m.GetColor(n).ToString("F3")} (Hex:#{ColorUtility.ToHtmlStringRGBA(m.GetColor(n))})":t==ShaderPropertyType.Vector?m.GetVector(n).ToString("F3"):t==ShaderPropertyType.Int?m.GetInt(n).ToString():m.GetFloat(n).ToString("F4");
string Clean(string s)=>string.Join("_",s.Split(Path.GetInvalidFileNameChars())).Replace('/','_');
}























































































