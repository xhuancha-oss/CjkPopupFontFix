using System;
using System.Reflection;
using Godot;
[assembly: AssemblyHasScripts(new Type[]{typeof(Probe)})]
[ScriptPath("res://Probe.cs")]
public partial class Probe : Node {
    public Probe() { Callable.From(Run).CallDeferred(); }
    private Label label;
    private OptionButton option;
    private Font selector;
    private Font combat;
    private Font inlineFont;
    private Node native;
    private string selectorLatin, combatLatin;
    private Type mod;
    private Type ritsuType;
    private int passed,total;
    private int baselineUs;
    private bool Resolves(Font f,string text) => native.Call("resolves",f,text).AsBool();
    private string Signature(Font f,string text) => native.Call("signature",f,text).ToString();
    private Font Effective(GodotObject c,string key="font") => (Font)native.Call("effective_font",c,key).AsGodotObject();
    private void Check(bool ok,string name) {
        total++; if(ok) passed++;
        GD.Print((ok?"PASS ":"FAIL ")+name);
    }
    private static int Workload(Font font) {
        var sw=System.Diagnostics.Stopwatch.StartNew();
        for(int i=0;i<3000;i++) {
            using var line=new TextLine();
            line.AddString("Attack + Block "+i,font,24,"en");
            _=line.GetLineWidth();
        }
        return (int)(sw.Elapsed.TotalMilliseconds*1000);
    }
    private void Run(){
        GD.Print("C# PROBE RUNNING");
        native=GetNode("NativeProbe");
        var args=OS.GetCmdlineUserArgs();
        GD.Print("MOUNT="+ProjectSettings.LoadResourcePack(args[0],false));
        var font=ResourceLoader.Load<Font>("res://themes/fonts/zhs/noto_sans_mono_cjksc_regular_shared.tres");
        if(args.Length>3 && args[3]=="poison") {
            // Reproduce startup rejection: an earlier mod has changed the
            // shared CJK variation; keep the actual raw CJK font intact.
            ((FontVariation)font).BaseFont=ResourceLoader.Load<Font>("res://fonts/kreon_regular.ttf");
            font.Fallbacks=new Godot.Collections.Array<Font>();
        }
        GD.Print($"PRIMARY: HasChar={font.HasChar('猪')},{font.HasChar('煲')}, shapes={Resolves(font,"猪煲Q版绝望生命")}");
        selector=ResourceLoader.Load<Font>("res://themes/kreon_bold_glyph_space_one.tres");
        combat=ResourceLoader.Load<Font>("res://themes/source_code_pro_medium_shared.tres");
        option=new OptionButton(); option.AddThemeFontOverride("font",selector); option.AddItem("猪煲Q版"); AddChild(option);
        label=new Label(); label.AddThemeFontOverride("font",combat); label.Text="绝望变化·战斗"; AddChild(label);
        GD.Print($"BEFORE: selector={Resolves(selector,"猪煲Q版")} combat={Resolves(combat,label.Text)}");
        inlineFont=ResourceLoader.Load<Font>("res://themes/bitter_medium_italic_glyph_space_one.tres");
        selectorLatin=Signature(selector,"AbQ123");
        combatLatin=Signature(combat,"AbQ123");
        Check(!Resolves(selector,"猪煲Q版") && !Resolves(combat,label.Text),"reproduce missing Han before installing actual mod");
        _=Workload(combat);
        baselineUs=Workload(combat);
        if(args.Length>2 && args[2]!="-") {
            var root=args[2];
            System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(Probe).Assembly).Resolving+=(_,n)=>{
                foreach(var dir in new[]{root, System.IO.Path.Combine(root,"shared"), System.IO.Path.Combine(root,"compat","0.107.1")}) {
                    string file=System.IO.Path.Combine(dir,n.Name+".dll");
                    if(System.IO.File.Exists(file)) return System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(Probe).Assembly).LoadFromAssemblyPath(file);
                }
                return null;
            };
            var ritsuAsm=System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(Probe).Assembly).LoadFromAssemblyPath(System.IO.Path.Combine(root,"shared","STS2-RitsuLib.Ui.dll"));
            ritsuType=ritsuAsm.GetType("STS2RitsuLib.Ui.Shell.Theme.RitsuShellThemeValueCoerce",true);
        }
        mod=System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(Probe).Assembly).LoadFromAssemblyPath(args[1]).GetType("CjkPopupFontFix.PopupFontFix");
        mod.GetMethod("Initialize").Invoke(null,null);
        Callable.From(Verify).CallDeferred();
    }
    private void Verify(){
        try {
            label.Text="战斗中途动态文字";
            Check(Effective(option)==selector && Resolves(selector,option.GetItemText(0)), "actual OptionButton original font resolves Han (native shaping)");
            Check(Effective(label)==combat && Resolves(combat,label.Text), "actual combat Label text changes without font assignment (native shaping)");
            Check(Signature(selector,"AbQ123")==selectorLatin && Signature(combat,"AbQ123")==combatLatin, "original Latin glyph RID/index/advance unchanged");
            Check(Resolves(Effective(option.GetPopup()),"猪煲Q版"),"actual popup effective font resolves Han");
            var floating=new Label { Text="战斗中途飘字" };
            AddChild(floating);
            var dynamicFont= new FontVariation {
                BaseFont=ResourceLoader.Load<Font>("res://fonts/kreon_regular.ttf"),
                SpacingGlyph=2
            };
            floating.LabelSettings=new LabelSettings{Font=dynamicFont};
            Check(floating.LabelSettings.Font==dynamicFont && Resolves(dynamicFont,floating.Text),"runtime LabelSettings and new FontVariation");
            var defaultLabel=new Label {Text="属性变化"};
            AddChild(defaultLabel);
            Check(Resolves(Effective(defaultLabel),defaultLabel.Text),"new native default-font Label");
            var rich=new RichTextLabel {BbcodeEnabled=true};
            AddChild(rich);
            rich.Set("text","[font=res://themes/bitter_medium_italic_glyph_space_one.tres]中文[/font]");
            Check(rich.GetParsedText()=="中文" && Resolves(inlineFont,"中文"),"generic Set rich text inline custom font");
            var manual=new FontVariation {BaseFont=ResourceLoader.Load<Font>("res://fonts/kreon_bold.ttf")};
            using(var line=new TextLine()) {
                line.AddString("抽牌动态提示",manual,30,"zh_CN");
                _=line.GetLineWidth();
            }
            Check(Resolves(manual,"抽牌动态提示"),"actual TextLine managed hook prepares unattached font");
            var middle=new FontVariation {BaseFont=combat};
            var outer=new FontVariation{BaseFont=middle};
            var dependent=new Label {Text="中间变体"}; dependent.AddThemeFontOverride("font",outer); AddChild(dependent);
            Check(Resolves(outer,dependent.Text),"nested variation before dependency change");
            middle.BaseFont=ResourceLoader.Load<Font>("res://fonts/kreon_bold.ttf");
            Callable.From(()=>Finish(outer,dependent)).CallDeferred();
        } catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
    }
    private void Finish(Font outer, Label dependent){
        try{
            Check(Resolves(outer,dependent.Text),"nested variation after dependency change (deferred)");
            if(ritsuType!=null) {
                const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
                var f=new FontVariation{BaseFont=ResourceLoader.Load<Font>("res://fonts/kreon_regular.ttf")};
                ritsuType.GetMethod("ApplyGameFallbacks",flags).Invoke(null,new object[]{f});
                Check(Resolves(f,"运行中中文"),"actual Ritsu ApplyGameFallbacks intercepted and resolves Chinese");
                var locale=ritsuType.GetMethod("ApplyLocaleFallbackPriority",flags);
                var fontType=Enum.Parse(locale.GetParameters()[2].ParameterType,"Bold");
                var result=locale.Invoke(null,new object[]{f,"jpn",fontType});
                Check(ReferenceEquals(result,f) && Resolves(f,"中文かな"),"Ritsu locale fallback preserves original object and resolves Chinese/Japanese");
            }
            var safeBase=ResourceLoader.Load<Font>("res://fonts/kreon_regular.ttf");
            var parent=new FontVariation{BaseFont=safeBase};
            var child=new FontVariation{BaseFont=parent};
            parent.BaseFont=child;
            Check(parent.BaseFont==safeBase,"actual managed guard rejects indirect BaseFont cycle");
            parent.Set("base_font",child);
            Check(parent.BaseFont==safeBase,"actual generic Set guard rejects indirect BaseFont cycle");
            var old=parent.Fallbacks.Count;
            parent.Fallbacks=new Godot.Collections.Array<Font>{child};
            Check(parent.Fallbacks.Count==old,"actual managed guard rejects indirect fallback cycle");
            const BindingFlags priv=BindingFlags.NonPublic|BindingFlags.Static;
            var field=mod.GetField("_patchedFonts",priv);
            int first=(int)field.GetValue(null);
            _=Workload(combat);
            int afterUs=Workload(combat);
            int last=(int)field.GetValue(null);
            Check(first==last,"6000 managed TextLine calls perform zero redundant fallback writes");
            GD.Print($"MANAGED_TEXTLINE_3000_US_BEFORE={baselineUs} AFTER={afterUs}");
            var state=(int)mod.GetField("_ritsuState",priv).GetValue(null);
            Check(state==(ritsuType==null?0:1),"expected Ritsu takeover state");
            GD.Print($"ACTUAL PRODUCTION CHECKS={passed}/{total}");
            GetTree().Quit(passed==total?0:1);
        }catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
    }

}
namespace GodotPlugins.Game {
    public static class Main {
        [System.Runtime.InteropServices.UnmanagedCallersOnly]
        public static Godot.NativeInterop.godot_bool InitializeFromGameProject(IntPtr dll, IntPtr managed, IntPtr unmanaged, int size) {
            try {
                System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(GodotObject).Assembly, new Godot.NativeInterop.GodotDllImportResolver(dll).OnResolveDllImport);
                Godot.NativeInterop.NativeFuncs.Initialize(unmanaged, size);
                Godot.Bridge.ManagedCallbacks.Create(managed);
                Godot.Bridge.ScriptManagerBridge.LookupScriptsInAssembly(typeof(Main).Assembly);
                return Godot.NativeInterop.godot_bool.True;
            } catch (Exception ex) { Console.Error.WriteLine(ex); return Godot.NativeInterop.godot_bool.False; }
        }
    }
}
