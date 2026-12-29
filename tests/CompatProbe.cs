#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Collections.Generic;
using HarmonyLib;

internal static class CompatProbe
{
    private static int Main(string[] args)
    {
        string game = args[0], modPath = args[1], ritsu = args[2];
        string profile = args.Length > 3 ? args[3] : "0.107.1";
        Console.WriteLine("RITSU_COMPAT_PROBE_PROFILE="+profile);
        string[] dirs = [game, Path.Combine(ritsu, "shared"), Path.Combine(ritsu, "compat", profile), ritsu];
        AssemblyLoadContext.Default.Resolving += (_, name) => {
            foreach (string d in dirs) {
                var file = Path.Combine(d, name.Name + ".dll");
                if (File.Exists(file)) return AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
            }
            return null;
        };
        var godot = Assembly.LoadFrom(Path.Combine(game,"GodotSharp.dll"));
        Type G(string name) => godot.GetType("Godot." + name, true)!;
        var a = Assembly.LoadFrom(modPath);
        var mod = a.GetType("CjkPopupFontFix.PopupFontFix",true)!;
        const BindingFlags privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        var h = new Harmony("CjkPopupFontFix.Probe");
        int passed=0, total=0;
        void Patch(MethodInfo m, string? pre, string? post)
        {
            total++;
            try {
                HarmonyMethod? Hook(string? n) => n==null ? null : new HarmonyMethod(mod.GetMethod(n,privateStatic)!);
                h.Patch(m,prefix:Hook(pre),postfix:Hook(post));
                var info=Harmony.GetPatchInfo(m);
                if (info.Owners.Contains(h.Id)) { passed++; Console.WriteLine("PASS "+m.DeclaringType!.Name+"."+m.Name+"#"+m.GetParameters().Length); }
                else Console.WriteLine("FAIL not registered "+m);
            } catch(Exception ex) { Console.WriteLine("FAIL "+m.DeclaringType!.Name+"."+m.Name+": "+ex.GetBaseException().Message); }
        }
        void Exact(string t,string n,Type[] p,string? pre,string? post=null) {
            var m=G(t).GetMethod(n,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static,null,p,null);
            if(m==null){total++;Console.WriteLine("FAIL absent "+t+"."+n);return;} Patch(m,pre,post);
        }
        void Group(string t,string[] names,string? prefix,string? postfix=null,Func<MethodInfo,bool>? filter=null) {
            foreach(var m in G(t).GetMethods(BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly))
                if(names.Contains(m.Name)&&!m.IsGenericMethod&&(filter==null||filter(m))) Patch(m,prefix,postfix);
        }
        Exact("FontVariation","SetBaseFont",[G("Font")],"GuardBaseFont","VariationBaseChanged");
        Exact("Font","SetFallbacks",[G("Collections.Array`1").MakeGenericType(G("Font"))],"GuardFallbackList","FallbackListChanged");
        Exact("Control","AddThemeFontOverride",[G("StringName"),G("Font")],"FontArgument1");
        Exact("Window","AddThemeFontOverride",[G("StringName"),G("Font")],"FontArgument1");
        Exact("LabelSettings","SetFont",[G("Font")],"FontArgument0");
        Exact("Label3D","SetFont",[G("Font")],"FontArgument0");
        Exact("Theme","SetFont",[G("StringName"),G("StringName"),G("Font")],"FontArgument2");
        Exact("Theme","SetDefaultFont",[G("Font")],"FontArgument0");
        Exact("ThemeDB","SetFallbackFont",[G("Font")],"FontArgument0");
        Exact("Control","SetTheme",[G("Theme")],"ThemeArgument");
        Exact("Window","SetTheme",[G("Theme")],"ThemeArgument");
        Exact("Label","SetLabelSettings",[G("LabelSettings")],"SettingsArgument");
        Exact("TreeItem","SetCustomFont",[typeof(int),G("Font")],"FontArgument1");
        Exact("RichTextLabel","PushFont",[G("Font"),typeof(int)],"FontArgument0");
        Exact("GodotObject","Set",[G("StringName"),G("Variant")],"GenericPropertySet","GenericPropertySetCompleted");
        string[] draw=["DrawString","DrawStringOutline","DrawMultilineString","DrawMultilineStringOutline","DrawChar","DrawCharOutline"];
        Group("CanvasItem",draw,"FontArgument0",filter:m=>m.GetParameters().FirstOrDefault()?.ParameterType==G("Font"));
        Group("Font",[..draw,"GetStringSize","GetMultilineStringSize","GetCharSize","GetRids"],"FontInstance");
        Exact("TextLine","AddString",[typeof(string),G("Font"),typeof(int),typeof(string),G("Variant")],"FontArgument1");
        Exact("TextParagraph","AddString",[typeof(string),G("Font"),typeof(int),typeof(string),G("Variant")],"FontArgument1");
        Group("Control",["GetThemeFont","GetThemeDefaultFont"],null,"FontResult");
        Group("Window",["GetThemeFont","GetThemeDefaultFont"],null,"FontResult");
        Exact("RichTextLabel","SetText",[typeof(string)],"RichTextSet");
        Exact("RichTextLabel","AppendText",[typeof(string)],"RichTextAppend");
        Exact("RichTextLabel","ParseBbcode",[typeof(string)],"RichTextAppend");
        Exact("RichTextLabel","SetUseBbcode",[typeof(bool)],"RichTextBbcodeEnabled");
        Group("FontFile",["LoadDynamicFont","LoadBitmapFont","SetData"],null,"FontDataChanged");
        var load=G("ResourceLoader").GetMethods(BindingFlags.Public|BindingFlags.Static).Single(m=>m.Name=="Load"&&!m.IsGenericMethod&&m.GetParameters().Select(p=>p.ParameterType).SequenceEqual([typeof(string),typeof(string),G("ResourceLoader+CacheMode")]));
        Patch(load,null,"LoadedResource");
        Exact("ResourceLoader","LoadThreadedGet",[typeof(string)],null,"LoadedResource");
        Console.WriteLine("GODOT_HOOKS="+passed+"/"+total);
        bool godotOk=passed==total;
        var r=Assembly.LoadFrom(Path.Combine(ritsu,"shared","STS2-RitsuLib.Ui.dll"));
        var t=r.GetType("STS2RitsuLib.Ui.Shell.Theme.RitsuShellThemeValueCoerce",true)!;
        var apply=t.GetMethod("ApplyGameFallbacks",privateStatic,null,[G("Font")],null)!;
        var locale=t.GetMethods(privateStatic).Single(m=>m.Name=="ApplyLocaleFallbackPriority"&&m.ReturnType==G("Font")&&m.GetParameters().Length==3&&m.GetParameters()[0].ParameterType==G("Font")&&m.GetParameters()[1].ParameterType==typeof(string)&&m.GetParameters()[2].ParameterType.FullName=="MegaCrit.Sts2.Core.Localization.Fonts.FontType");
        int old=passed; Patch(apply,"RitsuApplyFallback",null); Patch(locale,"RitsuLocaleFallback",null);
        Console.WriteLine("RITSU_FONT_ONLY_HOOKS="+(passed-old)+"/2");
        // Also execute production hook installation itself. The mirrored
        // checks above prove signatures; this verifies the real setup path.
        h.UnpatchAll(h.Id);
        int actual = (int)mod.GetMethod("InstallFontHooks",privateStatic)!.Invoke(null, null)!;
        int actualRegistered = Harmony.GetAllPatchedMethods().Count(m =>
            Harmony.GetPatchInfo(m).Owners.Contains("CjkPopupFontFix.EffectiveFonts"));
        Console.WriteLine("PRODUCTION_HOOKS="+actual+"/"+actualRegistered);
        // Exercise actual production graph-check algorithm with synthetic
        // object identities, no native Godot object access.
        var guard=a.GetType("CjkPopupFontFix.FontGraphGuard",true)!.GetMethod("IsSafe",privateStatic)!.MakeGenericMethod(typeof(Fake));
        bool Safe(Fake root,ulong forbidden=0) => (bool)guard.Invoke(null,[root,forbidden,(Func<Fake,ulong>)(f=>f.Id),(Func<Fake,IEnumerable<Fake>>)(f=>f.Children)])!;
        int tests=0, success=0;
        void Assert(bool condition,string name) { tests++; if(condition)success++; Console.WriteLine((condition?"PASS ":"FAIL ")+name); }
        var sc=new Fake(1); var basis=new Fake(2); var tc=new Fake(3); var other=new Fake(4);
        sc.Children.Add(basis); tc.Children.Add(sc);
        Assert(!Safe(tc,basis.Id),"reject indirect TC->SC->base cycle before native SetFallbacks");
        Assert(!Safe(sc,sc.Id),"reject self fallback");
        Assert(Safe(other,basis.Id),"allow unrelated font edge");
        var diamond=new Fake(5); diamond.Children.Add(sc); diamond.Children.Add(tc);
        Assert(Safe(diamond),"allow shared dependency DAG");
        basis.Children.Add(tc);
        Assert(!Safe(sc),"reject preexisting indirect cycle");
        basis.Children.Clear();
        Assert(Safe(sc),"allow graph after removal");
        var invalid=new Fake(0);
        Assert(!Safe(invalid),"reject invalid resource");
        var large=new Fake(100); for(ulong i=101;i<800;i++)large.Children.Add(new Fake(i));
        Assert(!Safe(large),"limit pathological graph");
        Console.WriteLine("GRAPH_GUARD_TESTS="+success+"/"+tests);
        bool graphOk = tests == success;
        tests=0; success=0;
        var parse=a.GetType("CjkPopupFontFix.InlineFontTags",true)!.GetMethod("Read",privateStatic)!;
        List<string>? Paths(string x) => (List<string>?)parse.Invoke(null,[x]);
        Assert(Paths("ordinary battle text") == null,"ordinary text no parser allocations");
        Assert(Paths("[font=res://a.tres]中文[/font]")!.SequenceEqual(["res://a.tres"]),"direct BBCode path");
        Assert(Paths("[font name=\"res://a b.tres\" size=22]中文[/font]")!.SequenceEqual(["res://a b.tres"]),"quoted font option");
        Assert(Paths("[font otv=\"wght=200,wdth=400\" n=uid://abc]中文[/font]")!.SequenceEqual(["uid://abc"]),"short option and quoted unrelated value");
        Assert(Paths("[dropcap font=user://a.ttf]字[/dropcap]")!.SequenceEqual(["user://a.ttf"]),"drop-cap path");
        Assert(Paths("[font_size=20]hello[/font_size]") == null,"size-only tag ignored");
        Assert(Paths("[font=https://example.org/a.ttf]hello[/font]") == null,"external URL ignored");
        Assert(Paths("[font=res://a.tres]x[/font][font n=res://a.tres]y[/font]")!.Count==1,"same resource deduplicated");
        Assert(Paths("[font name=]x[/font]") == null,"malformed empty path ignored");
        Assert(Paths(string.Concat(Enumerable.Repeat("[font_size=20]x[/font_size]", 64))+"[font=res://late.tres]字[/font]")!.SequenceEqual(["res://late.tres"]),"size tags do not exhaust inline-font limit");
        Assert(Paths("[font_size=20]x[FONT n=res://mixed.tres]字[/FONT][dropcap font=res://a.tres]")!.SequenceEqual(["res://mixed.tres","res://a.tres"]),"mixed tags remain in document order");
        Assert(Paths(string.Concat(Enumerable.Repeat("[font=res://same.tres]x[/font]", 64))+"[font=res://late.tres]字[/font]")!.SequenceEqual(["res://same.tres","res://late.tres"]),"repeated paths do not exhaust distinct resource budget");
        Console.WriteLine("INLINE_TAG_TESTS="+success+"/"+tests);
        bool parseOk=tests==success;
        var refs=a.GetReferencedAssemblies();
        bool optional=refs.All(x=>x.Name?.StartsWith("STS2-RitsuLib",StringComparison.Ordinal)!=true);
        Console.WriteLine("NO_HARD_RITSU_DEPENDENCY="+optional);
        // Do not invoke native Godot callbacks in a plain .NET process:
        // even Godot.StringName static initialization requires the engine.
        return godotOk && passed-old==2 && actual==old && actual==actualRegistered &&
            graphOk && parseOk && optional ? 0 : 1;
    }
    private sealed class Fake(ulong id) { public ulong Id {get;}=id; public List<Fake> Children {get;}=[]; }
}
