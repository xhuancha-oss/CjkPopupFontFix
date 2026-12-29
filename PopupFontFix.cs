using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;

namespace CjkPopupFontFix;

[ModInitializer(nameof(Initialize))]
public static class PopupFontFix
{
    private const string FallbackPath =
        "res://themes/fonts/zhs/noto_sans_mono_cjksc_regular_shared.tres";
    private const string HarmonyId = "CjkPopupFontFix.EffectiveFonts";
    private const string TraditionalFallbackPath =
        "res://themes/fonts/zht/noto_sans_mono_cjktc_regular_shared.tres";
    private const string RawSimplifiedFontPath = "res://fonts/zhs/NotoSansMonoCJKsc-Regular.otf";
    private const string RawTraditionalFontPath = "res://fonts/zht/NotoSansMonoCJKtc-Regular.otf";
    private const string HanStartupSample = "中文猪煲版绝望生命";
    private const string RitsuFontType = "STS2RitsuLib.Ui.Shell.Theme.RitsuShellThemeValueCoerce";
    private const string RitsuHarmonyId = HarmonyId + ".RitsuFontOnly";
    private const string CombatTextFontPath = "res://themes/source_code_pro_medium_shared.tres";
    private const int BatchSize = 128;
    private const double BatchBudgetMs = 1.5;

    // Preload only the two confirmed problem fonts, to avoid holding
    // unnecessary Latin font resources for the lifetime of the game.
    // All other effective fonts are handled as they are actually used.
    private static readonly string[] SharedFontPaths =
    [
        "res://themes/kreon_bold_glyph_space_one.tres",
        CombatTextFontPath
    ];

    private static readonly StringName FontKey = "font";
    private static readonly StringName[] RichTextFontKeys =
        ["normal_font", "bold_font", "italics_font", "bold_italics_font", "mono_font"];
    private static readonly StringName SeparatorFontKey = "font_separator";
    private static readonly StringName TitleFontKey = "title_font";
    private static readonly StringName TreeTitleFontKey = "title_button_font";

    // Only the fixed startup resources are pinned. Dynamically created fonts
    // and themes are weakly tracked, rather than retained across battles.
    private static readonly List<Font> SharedFonts = [];
    private static readonly ConditionalWeakTable<Font, object> SeenFonts = new();
    private static readonly ConditionalWeakTable<Theme, object> SeenThemes = new();
    private static readonly object Seen = new();
    private static readonly HashSet<ulong> FallbackDependencies = [];
    private static readonly Queue<ulong> PendingNodes = [];
    private static readonly HashSet<ulong> PendingIds = [];
    private static readonly Queue<TreeCursor> PendingTreeCells = [];
    private static readonly Queue<ulong> PendingFonts = [];
    private static readonly HashSet<ulong> PendingFontIds = [];
    // A variation that relies on an inherited native RID chain must be
    // revisited if that chain changes. Only track such dependencies.
    private static readonly ConditionalWeakTable<Font, HashSet<ulong>> InheritedSources = new();
    private static readonly ConditionalWeakTable<Font, ConditionalWeakTable<Font, object>> InheritedUsers = new();
    private static readonly HashSet<ulong> PendingTrees = [];
    private static int _peakPendingNodes;

    private readonly record struct TreeCursor(ulong TreeId, ulong ItemId, int Column);
    private static bool HasPendingWork => PendingNodes.Count > 0 || PendingTreeCells.Count > 0 || PendingFonts.Count > 0;

    private static Font? _fallback;
    private static SceneTree? _tree;
    private static bool _scheduled;
    private static bool _batchScheduled;
    private static bool _writingFallback;
    private static int _mainThread;
    private static int _patchedFonts;
    private static int _warnings;
    private static int _guardRejections;
    private static int _ritsuState; // 0: not found, 1: installed, -1: incompatible
    private static int _ritsuPending;
    private static int _fallbackGraphDirty;
    // Logical locale is separate from the actual backup resource path:
    // a clean raw FontFile and its shared variation represent the same locale.
    private static string _activeFallbackPath = FallbackPath;
    private static string _fallbackSource = "";
    private static string _fallbackValidation = "not-tested";
    private static readonly Dictionary<string, WeakReference<Font>> LocaleBackups = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<Font, HashSet<string>> SeenLocaleBackups = new();
    private static readonly ConditionalWeakTable<Font, object> AddedPrimaryFallback = new();
    [ThreadStatic] private static bool _loadingLocaleBackup;
    private static readonly Dictionary<string, WeakReference<Font>> InlineFonts = new(StringComparer.Ordinal);
    private static readonly StringName BaseFontProperty = "base_font";
    private static readonly StringName FallbacksProperty = "fallbacks";
    private static readonly StringName TextProperty = "text";
    private static readonly StringName BbcodeProperty = "bbcode_enabled";
    [ThreadStatic] private static bool _validatingGraph;

    public static void Initialize()
    {
        if (_scheduled)
            return;
        _scheduled = true;
        Callable.From(Install).CallDeferred();
    }

    private static void Install()
    {
        var stopwatch = Stopwatch.StartNew();
        _mainThread = System.Environment.CurrentManagedThreadId;
        try
        {
            // A shared game font can already have been used or modified by
            // another mod. A failed shaping diagnostic must not disable the
            // whole patch. Recover using a clean, same-family FontFile first.
            bool traditional = string.Equals(LocManager.Instance?.Language, "zht",
                StringComparison.OrdinalIgnoreCase);
            _fallback = SelectStartupFallback(traditional);
            if (_fallback is null)
            {
                GD.PushWarning("[CjkPopupFontFix] No safe Chinese fallback with Han coverage; no fonts modified.");
                return;
            }
            CollectDependencies(_fallback, FallbackDependencies);
            // Install cycle guards and the optional, font-only RitsuLib
            // takeover BEFORE touching any other shared resource.
            int hooks = InstallFontHooks();
            if (hooks < 0)
            {
                _fallback = null;
                GD.PushWarning("[CjkPopupFontFix] Required cycle guards unavailable; no fonts modified.");
                return;
            }
            TryInstallRitsuFontHooks();
            if (_ritsuState == 0)
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoaded;

            Font? selectorFont = null;
            Font? combatTextFont = null;
            foreach (var path in SharedFontPaths)
            {
                if (!ResourceLoader.Exists(path))
                    continue;
                var font = ResourceLoader.Load<Font>(path);
                if (font is null)
                    continue;

                SharedFonts.Add(font);
                EnsureFallback(font);
                if (path == SharedFontPaths[0])
                    selectorFont = font;
                if (path == CombatTextFontPath)
                    combatTextFont = font;
            }

            EnsureFallback(ThemeDB.FallbackFont);
            ObserveTheme(ThemeDB.GetDefaultTheme());
            ObserveTheme(ThemeDB.GetProjectTheme());

            // v1.1's broad control coverage, without replacing its font or
            // periodically traversing the whole UI during combat.
            if (Engine.GetMainLoop() is SceneTree tree)
            {
                _tree = tree;
                tree.NodeAdded += OnNodeAdded;
                InspectExistingNodes(tree.Root);
            }

            // A Node (unlike a RefCounted) needs an explicit native Free
            // when used outside the scene tree for a one-time diagnostic.
            var sampleLabel = new Label();
            Font? defaultLabelFont;
            try { defaultLabelFont = sampleLabel.GetThemeFont(FontKey); }
            finally { sampleLabel.Free(); }
            EnsureFallback(defaultLabelFont);
            GD.Print($"[CjkPopupFontFix] 1.6.2 ready: exact_fonts_patched={_patchedFonts}, " +
                     $"font_hooks={hooks}, ritsulib={RitsuStatus}, fallback={_fallbackSource}, validation={_fallbackValidation}, cycle_rejections={_guardRejections}, selector={CheckSample(selectorFont, "猪煲Q版")}, " +
                     $"combat_fullscreen={CheckSample(combatTextFont, "绝望变化·战斗")}, " +
                     $"combat_floating={CheckSample(defaultLabelFont, "生命回复·属性变化")}, " +
                     $"elapsed_ms={stopwatch.ElapsedMilliseconds}; no font replacement or periodic scans.");
        }
        catch (Exception exception)
        {
            Warn(exception);
        }
    }

    private static Font? SelectStartupFallback(bool traditional)
    {
        string shared = traditional ? TraditionalFallbackPath : FallbackPath;
        string raw = traditional ? RawTraditionalFontPath : RawSimplifiedFontPath;
        string otherShared = traditional ? FallbackPath : TraditionalFallbackPath;
        string otherRaw = traditional ? RawSimplifiedFontPath : RawTraditionalFontPath;

        Font? unverified = null;
        string unverifiedLocale = shared, unverifiedSource = "";
        foreach (var candidate in new (string Path, string Locale, ResourceLoader.CacheMode Mode)[]
        {
            (shared, shared, ResourceLoader.CacheMode.Reuse),
            (raw, shared, ResourceLoader.CacheMode.Reuse),
            (raw, shared, ResourceLoader.CacheMode.IgnoreDeep),
            (otherShared, otherShared, ResourceLoader.CacheMode.Reuse),
            (otherRaw, otherShared, ResourceLoader.CacheMode.IgnoreDeep)
        })
        {
            try
            {
                if (!ResourceLoader.Exists(candidate.Path, "Font"))
                    continue;
                var font = ResourceLoader.Load<Font>(candidate.Path, "", candidate.Mode);
                if (font is null || !GraphIsSafe(font) || !HasHanCoverage(font))
                {
                    GD.Print($"[CjkPopupFontFix] Startup candidate rejected (unsafe or missing Han): {candidate.Path} ({candidate.Mode}).");
                    continue;
                }
                // Check exclusively the Han glyphs supplied by this backup.
                // Latin, punctuation and style remain the original font's job.
                bool shapes = false;
                try { shapes = ResolvesGlyphs(font, HanStartupSample); }
                catch (Exception exception) { Warn(exception); }
                if (shapes)
                {
                    _activeFallbackPath = candidate.Locale;
                    _fallbackSource = $"{candidate.Path} ({candidate.Mode})";
                    _fallbackValidation = "han-shaped";
                    return font;
                }
                // HasChar verifies actual font repertoire; native shaping
                // can be temporarily unavailable during startup. Retain one
                // safe candidate, rather than disabling all font hooks.
                if (unverified is null)
                {
                    unverified = font;
                    unverifiedLocale = candidate.Locale;
                    unverifiedSource = $"{candidate.Path} ({candidate.Mode})";
                }
                GD.Print($"[CjkPopupFontFix] Startup Han shaping unverified: {candidate.Path} ({candidate.Mode}); trying another resource.");
            }
            catch (Exception exception) { Warn(exception); }
        }
        if (unverified is not null)
        {
            _activeFallbackPath = unverifiedLocale;
            _fallbackSource = unverifiedSource;
            _fallbackValidation = "han-coverage-only";
            GD.PushWarning("[CjkPopupFontFix] Startup shaping diagnostic unavailable; safe Han-capable fallback enabled.");
        }
        return unverified;
    }

    private static bool HasHanCoverage(Font font)
    {
        foreach (char character in HanStartupSample)
            if (!font.HasChar(character))
                return false;
        return true;
    }

    private static int InstallFontHooks()
    {
        var harmony = new Harmony(HarmonyId);
        int count = 0;

        // These two prefixes are safety-critical. A postfix alone is too
        // late: a BaseFont/fallback cycle can crash the engine inside its
        // native setter. Roll back if either guard cannot be installed.
        try
        {
            var baseSetter = AccessTools.Method(typeof(FontVariation), "SetBaseFont", [typeof(Font)])
                ?? throw new MissingMethodException("FontVariation.SetBaseFont");
            var fallbackSetter = AccessTools.Method(typeof(Font), "SetFallbacks",
                [typeof(Godot.Collections.Array<Font>)])
                ?? throw new MissingMethodException("Font.SetFallbacks");
            harmony.Patch(baseSetter, prefix: GuardHook(nameof(GuardBaseFont)),
                postfix: Hook(nameof(VariationBaseChanged)));
            harmony.Patch(fallbackSetter, prefix: GuardHook(nameof(GuardFallbackList)),
                postfix: Hook(nameof(FallbackListChanged)));
            count += 2;
        }
        catch (Exception exception)
        {
            harmony.UnpatchAll(HarmonyId);
            Warn(exception);
            return -1;
        }

        // Catch new font assignments even after a control was added to the
        // scene. Prefixes never change the incoming font argument.
        Patch(typeof(Control), nameof(Control.AddThemeFontOverride),
            [typeof(StringName), typeof(Font)], nameof(FontArgument1));
        Patch(typeof(Window), nameof(Window.AddThemeFontOverride),
            [typeof(StringName), typeof(Font)], nameof(FontArgument1));
        Patch(typeof(LabelSettings), "SetFont", [typeof(Font)], nameof(FontArgument0));
        Patch(typeof(Label3D), "SetFont", [typeof(Font)], nameof(FontArgument0));
        Patch(typeof(Theme), nameof(Theme.SetFont),
            [typeof(StringName), typeof(StringName), typeof(Font)], nameof(FontArgument2));
        Patch(typeof(Theme), "SetDefaultFont", [typeof(Font)], nameof(FontArgument0));
        Patch(typeof(ThemeDB), "SetFallbackFont", [typeof(Font)], nameof(FontArgument0));
        Patch(typeof(Control), "SetTheme", [typeof(Theme)], nameof(ThemeArgument));
        Patch(typeof(Window), "SetTheme", [typeof(Theme)], nameof(ThemeArgument));
        Patch(typeof(Label), "SetLabelSettings", [typeof(LabelSettings)], nameof(SettingsArgument));
        Patch(typeof(TreeItem), nameof(TreeItem.SetCustomFont),
            [typeof(int), typeof(Font)], nameof(FontArgument1));
        Patch(typeof(RichTextLabel), nameof(RichTextLabel.PushFont),
            [typeof(Font), typeof(int)], nameof(FontArgument0));

        // Some mods use Object.Set instead of typed assignments. Ignore
        // ordinary numeric/color/text writes in the fast path; for fonts
        // also guard the native property setter before it can make a cycle.
        try
        {
            var setter = AccessTools.Method(typeof(GodotObject), nameof(GodotObject.Set),
                [typeof(StringName), typeof(Variant)])
                ?? throw new MissingMethodException("GodotObject.Set");
            harmony.Patch(setter, prefix: GuardHook(nameof(GenericPropertySet)),
                postfix: Hook(nameof(GenericPropertySetCompleted)));
            count++;
        }
        catch (Exception exception) { Warn(exception); }

        // Manual drawing and layout can use unattached fonts. Patch both
        // native-wrapper overloads (neither delegates to the other on 4.5.1).
        string[] drawNames = ["DrawString", "DrawStringOutline", "DrawMultilineString",
            "DrawMultilineStringOutline", "DrawChar", "DrawCharOutline"];
        PatchMethods(typeof(CanvasItem), drawNames, nameof(FontArgument0),
            m => m.GetParameters().FirstOrDefault()?.ParameterType == typeof(Font));
        PatchMethods(typeof(Font), [.. drawNames, "GetStringSize", "GetMultilineStringSize",
            "GetCharSize", "GetRids"], nameof(FontInstance));
        Patch(typeof(TextLine), nameof(TextLine.AddString),
            [typeof(string), typeof(Font), typeof(int), typeof(string), typeof(Variant)], nameof(FontArgument1));
        Patch(typeof(TextParagraph), nameof(TextParagraph.AddString),
            [typeof(string), typeof(Font), typeof(int), typeof(string), typeof(Variant)], nameof(FontArgument1));

        // Catch inherited fonts returned without a new assignment. Only
        // C# calls enter these hooks; native rendering does not.
        foreach (var type in new[] { typeof(Control), typeof(Window) })
            PatchMethods(type, ["GetThemeFont", "GetThemeDefaultFont"],
                nameof(FontResult), m => m.ReturnType == typeof(Font), postfix: true);

        // RichTextLabel parses font tags natively, bypassing ResourceLoader's
        // C# wrapper. Ordinary strings incur just a single tag search.
        Patch(typeof(RichTextLabel), "SetText", [typeof(string)], nameof(RichTextSet));
        Patch(typeof(RichTextLabel), nameof(RichTextLabel.AppendText), [typeof(string)], nameof(RichTextAppend));
        Patch(typeof(RichTextLabel), nameof(RichTextLabel.ParseBbcode), [typeof(string)], nameof(RichTextAppend));
        Patch(typeof(RichTextLabel), "SetUseBbcode", [typeof(bool)], nameof(RichTextBbcodeEnabled));

        // When raw font files are reloaded, invalidate only that font.
        PatchMethods(typeof(FontFile), ["LoadDynamicFont", "LoadBitmapFont", "SetData"],
            nameof(FontDataChanged), postfix: true);

        // Fonts used in manual drawing may never be assigned to a Control.
        // For ordinary resource loads this postfix is just a type check.
        try
        {
            var load = typeof(ResourceLoader).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(method => method.Name == nameof(ResourceLoader.Load) &&
                                  !method.IsGenericMethod &&
                                  method.GetParameters().Select(p => p.ParameterType).SequenceEqual(
                                      [typeof(string), typeof(string), typeof(ResourceLoader.CacheMode)]));
            harmony.Patch(load, postfix: Hook(nameof(LoadedResource)));
            count++;
            var threadedGet = AccessTools.Method(typeof(ResourceLoader),
                nameof(ResourceLoader.LoadThreadedGet), [typeof(string)]);
            if (threadedGet is not null)
            {
                harmony.Patch(threadedGet, postfix: Hook(nameof(LoadedResource)));
                count++;
            }
        }
        catch (Exception exception)
        {
            Warn(exception);
        }

        return count;

        void Patch(Type target, string name, Type[] parameters, string prefix)
        {
            try
            {
                var method = AccessTools.Method(target, name, parameters);
                if (method is null)
                    throw new MissingMethodException(target.FullName, name);
                harmony.Patch(method, prefix: Hook(prefix));
                count++;
            }
            catch (Exception exception)
            {
                Warn(exception);
            }
        }

        void PatchMethods(Type type, string[] names, string hook,
            Func<MethodInfo, bool>? filter = null, bool postfix = false)
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (!names.Contains(method.Name) || method.IsGenericMethod ||
                    (filter != null && !filter(method)))
                    continue;
                try
                {
                    harmony.Patch(method, prefix: postfix ? null : Hook(hook),
                        postfix: postfix ? Hook(hook) : null);
                    count++;
                }
                catch (Exception exception)
                {
                    Warn(exception);
                }
            }
        }

        static HarmonyMethod Hook(string name) =>
            new(AccessTools.Method(typeof(PopupFontFix), name));
        static HarmonyMethod GuardHook(string name) =>
            new(AccessTools.Method(typeof(PopupFontFix), name)) { priority = Priority.Last };
    }

    private static void FontArgument0(Font? __0) => EnsureFallback(__0);
    private static void FontArgument1(Font? __1) => EnsureFallback(__1);
    private static void FontArgument2(Font? __2) => EnsureFallback(__2);
    private static void ThemeArgument(Theme? __0) => ObserveTheme(__0);
    private static void SettingsArgument(LabelSettings? __0)
    {
        if (System.Environment.CurrentManagedThreadId == _mainThread)
            EnsureFallback(__0?.Font);
    }

    private static bool GenericPropertySet(GodotObject __instance, StringName __0, Variant __1, out bool __state)
    {
        __state = false;
        if (_fallback is null)
            return true;
        bool graphWrite = false;
        try
        {
            if (__instance is Font font)
            {
                if (__instance is FontVariation variation && __0 == BaseFontProperty)
                {
                    graphWrite = true;
                    if (__1.VariantType == Variant.Type.Object && __1.AsGodotObject() is Font candidate &&
                        !GuardBaseFont(variation, candidate))
                        return false;
                    __state = true;
                }
                else if (__0 == FallbacksProperty && __1.VariantType == Variant.Type.Array)
                {
                    graphWrite = true;
                    // Untyped Variant arrays may still contain typed Font
                    // entries; validate without converting to an incompatible
                    // typed array or changing other mods' valid values.
                    foreach (var entry in __1.AsGodotArray())
                        if (entry.VariantType == Variant.Type.Object &&
                            entry.AsGodotObject() is Font candidate && !CanAttach(font, candidate))
                            return false;
                    __state = true;
                }
                return true;
            }
            // Generic Set bypasses the typed RichTextLabel wrappers.
            if (__instance is RichTextLabel rich && System.Environment.CurrentManagedThreadId == _mainThread)
            {
                if (__1.VariantType == Variant.Type.String && __0 == TextProperty && rich.BbcodeEnabled)
                    ObserveInlineFonts(__1.AsString());
                else if (__1.VariantType == Variant.Type.Bool && __0 == BbcodeProperty && __1.AsBool())
                    ObserveInlineFonts(rich.Text);
            }
            if (__1.VariantType != Variant.Type.Object ||
                __instance is not (Control or Window or Theme or LabelSettings or Label3D or TreeItem))
                return true;
            switch (__1.AsGodotObject())
            {
                case Font assigned: EnsureFallback(assigned); break;
                case Theme theme: ObserveTheme(theme); break;
                case LabelSettings settings: SettingsArgument(settings); break;
            }
            return true;
        }
        catch (Exception exception)
        {
            Warn(exception);
            return !graphWrite; // Fail closed only for font graph writes.
        }
    }

    private static void GenericPropertySetCompleted(GodotObject __instance, bool __state, bool __runOriginal)
    {
        if (__state && __runOriginal && __instance is Font font)
            RecheckChangedFont(font);
    }

    private static void FontInstance(Font __instance) => EnsureFallback(__instance);
    private static void FontResult(Font? __result) => EnsureFallback(__result);

    // Validate all edges against the target before entering the native setter.
    // This is also used for external C# writes, without scanning unrelated UI.
    private static bool GuardBaseFont(FontVariation __instance, Font? __0)
    {
        if (_fallback is null || __0 is null)
            return true;
        return CanAttach(__instance, __0);
    }

    private static bool GuardFallbackList(Font __instance, Godot.Collections.Array<Font>? __0)
    {
        if (_fallback is null || __0 is null)
            return true;
        try
        {
            foreach (var candidate in __0)
                if (candidate is not null && !CanAttach(__instance, candidate))
                    return false; // Keep the previous valid list intact.
            return true;
        }
        catch (Exception exception)
        {
            Warn(exception);
            return false;
        }
    }

    private static bool CanAttach(Font target, Font candidate)
    {
        try
        {
            if (GodotObject.IsInstanceValid(target) &&
                GraphIsSafe(candidate, target.GetInstanceId()))
                return true;
        }
        catch (Exception exception) { Warn(exception); }
        int rejected = Interlocked.Increment(ref _guardRejections);
        if (rejected <= 3)
            GD.PushWarning("[CjkPopupFontFix] Prevented an unsafe font dependency write (cycle or invalid graph).");
        return false;
    }

    private static bool GraphIsSafe(Font font, ulong forbidden = 0)
    {
        bool wasValidating = _validatingGraph;
        try
        {
            _validatingGraph = true;
            return FontGraphGuard.IsSafe(font, forbidden,
                f => GodotObject.IsInstanceValid(f) ? f.GetInstanceId() : 0,
                FontDependencies);
        }
        catch (Exception exception)
        {
            Warn(exception);
            return false;
        }
        finally
        {
            _validatingGraph = wasValidating;
        }
    }

    private static IEnumerable<Font> FontDependencies(Font font)
    {
        if (font is FontVariation { BaseFont: { } baseFont })
            yield return baseFont;
        foreach (var child in font.Fallbacks)
            if (child is not null)
                yield return child;
    }

    private static void VariationBaseChanged(FontVariation __instance, bool __runOriginal)
    {
        if (__runOriginal)
            RecheckChangedFont(__instance);
    }

    private static void FallbackListChanged(Font __instance, bool __runOriginal)
    {
        if (__runOriginal)
            RecheckChangedFont(__instance);
    }

    private static void FontDataChanged(FontFile __instance) => RecheckChangedFont(__instance);

    private static void RecheckChangedFont(Font font)
    {
        try
        {
            if (_fallback is not { } fallback || !GodotObject.IsInstanceValid(font))
                return;

            if (System.Environment.CurrentManagedThreadId != _mainThread)
            {
                // Hand off resource invalidation to the main thread rather than
                // mutating native font resources from a loading worker.
                Interlocked.Exchange(ref _fallbackGraphDirty, 1);
                if (SeenFonts.TryGetValue(font, out _) || InheritedUsers.TryGetValue(font, out _))
                    Callable.From(() => RecheckChangedFont(font)).CallDeferred();
                return;
            }

            if (FallbackDependencies.Contains(font.GetInstanceId()))
            {
                FallbackDependencies.Clear();
                CollectDependencies(fallback, FallbackDependencies);
                return;
            }
            if (_writingFallback)
                return;
            InvalidateInheritedUsers(font);
            InheritedSources.Remove(font);
            SeenLocaleBackups.Remove(font);
            AddedPrimaryFallback.Remove(font);
            if (SeenFonts.Remove(font))
                EnsureFallback(font);
        }
        catch (Exception exception) { Warn(exception); }
    }

    private static void RememberInheritedSources(Font font)
    {
        // A native RID can be inherited through intermediate variations OR
        // another fallback resource. Record the actual graph only on first
        // observation, and never retain the dependent font strongly.
        var ids = new HashSet<ulong>();
        var pending = new Stack<Font>();
        foreach (var source in FontDependencies(font))
            pending.Push(source);
        while (pending.TryPop(out var source))
        {
            if (!GodotObject.IsInstanceValid(source))
                continue;
            ulong id = source.GetInstanceId();
            if (FallbackDependencies.Contains(id) || !ids.Add(id))
                continue;
            InheritedUsers.GetOrCreateValue(source).GetValue(font, _ => Seen);
            foreach (var nested in FontDependencies(source))
                pending.Push(nested);
        }
        InheritedSources.Remove(font);
        if (ids.Count > 0)
            InheritedSources.Add(font, ids);
    }

    private static void InvalidateInheritedUsers(Font source)
    {
        if (!InheritedUsers.TryGetValue(source, out var users))
            return;
        InheritedUsers.Remove(source);
        ulong sourceId = source.GetInstanceId();
        foreach (var entry in users)
        {
            var dependent = entry.Key;
            if (!GodotObject.IsInstanceValid(dependent) ||
                !InheritedSources.TryGetValue(dependent, out var observed) || !observed.Contains(sourceId))
                continue;
            InheritedSources.Remove(dependent);
            SeenFonts.Remove(dependent);
            SeenLocaleBackups.Remove(dependent);
            ulong id = dependent.GetInstanceId();
            if (PendingFontIds.Add(id))
            {
                PendingFonts.Enqueue(id);
                _peakPendingNodes = Math.Max(_peakPendingNodes, PendingNodes.Count + PendingFonts.Count);
            }
        }
        SchedulePendingNodes();
    }

    private static string RitsuStatus => _ritsuState switch
    {
        1 => "font-fallback-takeover",
        -1 => "unrecognized-font-api",
        _ => "not-loaded"
    };

    private static void OnAssemblyLoaded(object? sender, AssemblyLoadEventArgs args)
    {
        // The event can run on a loader thread. Do not call any Godot
        // methods or patch code under the CLR assembly loader's lock.
        if (args.LoadedAssembly.GetName().Name?.StartsWith("STS2-RitsuLib", StringComparison.Ordinal) == true)
            Interlocked.Exchange(ref _ritsuPending, 1);
    }

    private static void TryInstallRitsuFontHooks()
    {
        if (_ritsuState != 0 || _fallback is null)
            return;
        Type? type = null;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name?.StartsWith("STS2-RitsuLib", StringComparison.Ordinal) != true)
                continue;
            try { type = assembly.GetType(RitsuFontType, throwOnError: false); }
            catch (Exception exception) { Warn(exception); }
            if (type is not null)
                break;
        }
        if (type is null)
            return;

        var harmony = new Harmony(RitsuHarmonyId);
        try
        {
            // Only these two internal font-fallback helpers are replaced.
            // Do NOT patch localization, external substitution, resource
            // loading, settings, gameplay, or RitsuLib's initializer.
            var apply = AccessTools.Method(type, "ApplyGameFallbacks", [typeof(Font)]);
            var locale = type.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
                .SingleOrDefault(m => m.Name == "ApplyLocaleFallbackPriority" &&
                    m.ReturnType == typeof(Font) && m.GetParameters().Length == 3 &&
                    m.GetParameters()[0].ParameterType == typeof(Font) &&
                    m.GetParameters()[1].ParameterType == typeof(string) &&
                    m.GetParameters()[2].ParameterType.FullName == "MegaCrit.Sts2.Core.Localization.Fonts.FontType");
            if (apply is null || !apply.IsStatic || apply.ReturnType != typeof(void) || locale is null)
                throw new MissingMethodException("RitsuLib known font fallback API");
            harmony.Patch(apply, prefix: new HarmonyMethod(
                AccessTools.Method(typeof(PopupFontFix), nameof(RitsuApplyFallback))) { priority = Priority.First });
            harmony.Patch(locale, prefix: new HarmonyMethod(
                AccessTools.Method(typeof(PopupFontFix), nameof(RitsuLocaleFallback))) { priority = Priority.First });
            _ritsuState = 1;
            GD.Print("[CjkPopupFontFix] RitsuLib: font fallback only taken over; other functions unchanged.");
        }
        catch (Exception exception)
        {
            harmony.UnpatchAll(RitsuHarmonyId);
            _ritsuState = -1;
            Warn(exception);
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoaded;
        }
    }

    private static void MaybeInstallRitsu()
    {
        if (Volatile.Read(ref _ritsuPending) == 0 ||
            System.Environment.CurrentManagedThreadId != _mainThread)
            return;
        Interlocked.Exchange(ref _ritsuPending, 0);
        TryInstallRitsuFontHooks();
    }

    private static bool RitsuApplyFallback(Font __0)
    {
        if (_ritsuState != 1 || _fallback is null)
            return true;
        EnsureFallback(__0);
        return false;
    }

    private static bool RitsuLocaleFallback(Font __0, string? __1, FontType __2, ref Font __result)
    {
        if (_ritsuState != 1 || _fallback is null)
            return true;
        EnsureFallback(__0);
        EnsureRitsuLocaleBackup(__0, __1, __2);
        __result = __0;
        return false;
    }

    private static void EnsureRitsuLocaleBackup(Font font, string? language, FontType fontType)
    {
        if (_fallback is not { } primary || System.Environment.CurrentManagedThreadId != _mainThread ||
            !GodotObject.IsInstanceValid(font) || FallbackDependencies.Contains(font.GetInstanceId()))
            return;
        string? path = language?.ToLowerInvariant() switch
        {
            "zhs" => FallbackPath,
            "zht" => TraditionalFallbackPath,
            "jpn" => fontType == FontType.Bold
                ? "res://themes/fonts/jpn/noto_sans_cjkjp_bold_shared.tres"
                : "res://themes/fonts/jpn/noto_sans_cjkjp_regular_shared.tres",
            "kor" => "res://themes/fonts/kor/gyeonggi_cheonnyeon_batang_bold_shared.tres",
            "ara" => fontType == FontType.Bold
                ? "res://themes/fonts/ara/alyamama_bold_shared.tres"
                : "res://themes/fonts/ara/alyamama_regular_shared.tres",
            "tha" => "res://themes/fonts/tha/cs_chat_thai_ui_shared.tres",
            "rus" or "pol" => fontType == FontType.Bold
                ? "res://themes/fonts/rus/fira_sans_extra_condensed_bold_shared.tres"
                : "res://themes/fonts/rus/fira_sans_extra_condensed_regular_shared.tres",
            _ => null
        };
        if (path is null || path == _activeFallbackPath)
            return;
        try
        {
            var seen = SeenLocaleBackups.GetOrCreateValue(font);
            if (!seen.Add(path))
                return;
            if (!LocaleBackups.TryGetValue(path, out var weak) ||
                !weak.TryGetTarget(out var locale) || !GodotObject.IsInstanceValid(locale))
            {
                if (!ResourceLoader.Exists(path))
                    return;
                bool wasLoading = _loadingLocaleBackup;
                _loadingLocaleBackup = true;
                try { locale = ResourceLoader.Load<Font>(path); }
                finally { _loadingLocaleBackup = wasLoading; }
                if (locale is null)
                    return;
                LocaleBackups[path] = new WeakReference<Font>(locale);
            }
            if (font == locale || !GraphIsSafe(font) || HasNativeFallback(font, locale) || !CanAttach(font, locale))
                return;
            var source = font;
            var inherited = source.Fallbacks;
            for (int depth = 0; inherited.Count == 0 && depth < 64 &&
                 source is FontVariation { BaseFont: { } baseFont }; depth++)
            {
                source = baseFont;
                inherited = source.Fallbacks;
            }
            var updated = new Godot.Collections.Array<Font>();
            bool inserted = false;
            foreach (var existing in inherited)
            {
                if (existing is null)
                    continue;
                // Only place a locale ahead of OUR backup, never ahead of
                // the mod's original primary or existing fallback chain.
                if (!inserted && existing == primary && AddedPrimaryFallback.TryGetValue(source, out _))
                {
                    updated.Add(locale);
                    inserted = true;
                }
                updated.Add(existing);
            }
            if (!inserted)
                updated.Add(locale);
            bool wasWriting = _writingFallback;
            _writingFallback = true;
            try { font.Fallbacks = updated; }
            finally { _writingFallback = wasWriting; }
        }
        catch (Exception exception) { Warn(exception); }
    }

    private static void RichTextSet(RichTextLabel __instance, string? __0)
    {
        if (System.Environment.CurrentManagedThreadId == _mainThread && __instance.BbcodeEnabled)
            ObserveInlineFonts(__0);
    }

    private static void RichTextAppend(string? __0) => ObserveInlineFonts(__0);

    private static void RichTextBbcodeEnabled(RichTextLabel __instance, bool __0)
    {
        if (__0 && System.Environment.CurrentManagedThreadId == _mainThread)
            ObserveInlineFonts(__instance.Text);
    }

    private static void ObserveInlineFonts(string? text)
    {
        if (_fallback is null || System.Environment.CurrentManagedThreadId != _mainThread ||
            string.IsNullOrEmpty(text))
            return;
        var paths = InlineFontTags.Read(text);
        if (paths is null)
            return;
        foreach (string path in paths)
        {
            try
            {
                if (!InlineFonts.TryGetValue(path, out var weak) ||
                    !weak.TryGetTarget(out var font) || !GodotObject.IsInstanceValid(font))
                {
                    if (ResourceLoader.Exists(path, "Font"))
                    {
                        font = ResourceLoader.Load<Font>(path);
                        if (font is not null)
                        {
                            if (InlineFonts.Count >= 128)
                                InlineFonts.Clear();
                            InlineFonts[path] = new WeakReference<Font>(font);
                        }
                    }
                    else
                        font = null;
                }
                EnsureFallback(font);
            }
            catch (Exception exception) { Warn(exception); }
        }
    }

    private static void LoadedResource(Resource? __result)
    {
        MaybeInstallRitsu();
        if (__result is Font font)
        {
            if (!_loadingLocaleBackup)
                EnsureFallback(font);
        }
        else if (__result is Theme theme)
            ObserveTheme(theme);
        else if (__result is LabelSettings settings)
            SettingsArgument(settings);
    }

    private static bool IsTextNode(Node node) => node is
        Label or RichTextLabel or Button or LineEdit or TextEdit or ItemList or
        TabBar or TabContainer or Tree or Window or Label3D or GraphNode or GraphFrame or LinkButton or MenuBar;

    private static void OnNodeAdded(Node node)
    {
        if (!IsTextNode(node))
            return;

        ulong id = node.GetInstanceId();
        if (!PendingIds.Add(id))
            return;
        PendingNodes.Enqueue(id);
        _peakPendingNodes = Math.Max(_peakPendingNodes, PendingNodes.Count);
        SchedulePendingNodes();
    }

    private static void SchedulePendingNodes()
    {
        if (_batchScheduled || _tree is null || !HasPendingWork)
            return;
        _batchScheduled = true;
        Callable.From(InspectPendingNodes).CallDeferred();
    }

    private static void InspectPendingNodes()
    {
        // Wait until _Ready has set the font. Bound by elapsed time AND
        // work count, and split large Tree controls into units of one cell.
        long started = Stopwatch.GetTimestamp();
        int remaining = BatchSize;
        try
        {
            while (remaining-- > 0 && HasPendingWork &&
                   Stopwatch.GetElapsedTime(started).TotalMilliseconds < BatchBudgetMs)
            {
                try
                {
                    // Round-robin when multiple queues contain work.
                    if (PendingFonts.Count > 0 &&
                        (remaining % 3 == 0 || (PendingNodes.Count == 0 && PendingTreeCells.Count == 0)))
                    {
                        ulong fontId = PendingFonts.Dequeue();
                        PendingFontIds.Remove(fontId);
                        if (GodotObject.IsInstanceIdValid(fontId) &&
                            GodotObject.InstanceFromId(fontId) is Font font)
                        {
                            InvalidateInheritedUsers(font);
                            EnsureFallback(font);
                        }
                    }
                    else if (PendingTreeCells.Count > 0 &&
                        (PendingNodes.Count == 0 || remaining % 3 == 1))
                        InspectTreeCell();
                    else if (PendingNodes.TryDequeue(out ulong id))
                    {
                        PendingIds.Remove(id);
                        if (GodotObject.IsInstanceIdValid(id) &&
                            GodotObject.InstanceFromId(id) is Node node &&
                            node.IsInsideTree() && !node.IsQueuedForDeletion())
                            InspectTextNode(node);
                    }
                }
                catch (Exception exception)
                {
                    Warn(exception);
                }
            }
        }
        finally
        {
            if (HasPendingWork && _tree is not null && GodotObject.IsInstanceValid(_tree))
            {
                // No recurring timer: the frame signal is disconnected
                // again as soon as it wakes this particular batch.
                _tree.ProcessFrame += ResumePendingNodes;
            }
            else
            {
                _batchScheduled = false;
                if (_peakPendingNodes > 1024)
                {
                    PendingNodes.TrimExcess();
                    PendingIds.TrimExcess();
                    PendingFonts.TrimExcess();
                    PendingFontIds.TrimExcess();
                    _peakPendingNodes = 0;
                }
            }
        }
    }

    private static void ResumePendingNodes()
    {
        if (_tree is not null && GodotObject.IsInstanceValid(_tree))
            _tree.ProcessFrame -= ResumePendingNodes;
        Callable.From(InspectPendingNodes).CallDeferred();
    }

    private static void EnqueueTreeCells(Tree tree)
    {
        if (tree.GetRoot() is not { } root)
            return;
        ulong id = tree.GetInstanceId();
        if (!PendingTrees.Add(id))
            return;
        PendingTreeCells.Enqueue(new TreeCursor(id, root.GetInstanceId(), 0));
        SchedulePendingNodes();
    }

    private static void InspectTreeCell()
    {
        if (!PendingTreeCells.TryDequeue(out var cursor))
            return;
        bool continued = false;
        try
        {
            if (!GodotObject.IsInstanceIdValid(cursor.TreeId) ||
                GodotObject.InstanceFromId(cursor.TreeId) is not Tree tree ||
                !tree.IsInsideTree() || tree.IsQueuedForDeletion() ||
                !GodotObject.IsInstanceIdValid(cursor.ItemId) ||
                GodotObject.InstanceFromId(cursor.ItemId) is not TreeItem item ||
                item.GetTree() != tree)
                return;

            int columns = tree.Columns;
            if (cursor.Column < columns)
                EnsureFallback(item.GetCustomFont(cursor.Column));

            if (cursor.Column + 1 < columns)
            {
                PendingTreeCells.Enqueue(cursor with { Column = cursor.Column + 1 });
                continued = true;
            }
            else if (item.GetNextInTree() is { } next)
            {
                PendingTreeCells.Enqueue(new TreeCursor(cursor.TreeId, next.GetInstanceId(), 0));
                continued = true;
            }
        }
        finally
        {
            if (!continued)
                PendingTrees.Remove(cursor.TreeId);
        }
    }

    private static void InspectExistingNodes(Node root)
    {
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
                continue;
            if (IsTextNode(node))
                InspectTextNode(node);
            for (int i = 0; i < node.GetChildCount(includeInternal: true); i++)
                pending.Push(node.GetChild(i, includeInternal: true));
        }
    }

    private static void InspectTextNode(Node node)
    {
        try
        {
            switch (node)
            {
                case Label label:
                    EnsureFallback(label.LabelSettings?.Font ?? label.GetThemeFont(FontKey));
                    break;
                case RichTextLabel rich:
                    foreach (var key in RichTextFontKeys)
                        EnsureFallback(rich.GetThemeFont(key));
                    if (rich.BbcodeEnabled)
                        ObserveInlineFonts(rich.Text);
                    break;
                case PopupMenu menu:
                    EnsureFallback(menu.GetThemeFont(FontKey));
                    EnsureFallback(menu.GetThemeFont(SeparatorFontKey));
                    break;
                case Tree tree:
                    EnsureFallback(tree.GetThemeFont(FontKey));
                    EnsureFallback(tree.GetThemeFont(TreeTitleFontKey));
                    EnqueueTreeCells(tree);
                    break;
                case Button or LineEdit or TextEdit or ItemList or TabBar or TabContainer or LinkButton or MenuBar:
                    EnsureFallback(((Control)node).GetThemeFont(FontKey));
                    break;
                case GraphNode or GraphFrame:
                    EnsureFallback(((Control)node).GetThemeFont(TitleFontKey));
                    break;
                case Window window:
                    EnsureFallback(window.GetThemeFont(TitleFontKey));
                    break;
                case Label3D label3D:
                    EnsureFallback(label3D.Font ?? ThemeDB.FallbackFont);
                    break;
            }
        }
        catch (Exception exception)
        {
            Warn(exception);
        }
    }

    private static void ObserveTheme(Theme? theme)
    {
        if (theme is null || System.Environment.CurrentManagedThreadId != _mainThread ||
            SeenThemes.TryGetValue(theme, out _))
            return;
        try
        {
            if (!GodotObject.IsInstanceValid(theme))
                return;
            SeenThemes.Add(theme, Seen);
            EnsureFallback(theme.DefaultFont);
            foreach (var type in theme.GetFontTypeList())
                foreach (var key in theme.GetFontList(type))
                    EnsureFallback(theme.GetFont(key, type));
        }
        catch (Exception exception)
        {
            Warn(exception);
        }
    }

    private static void EnsureFallback(Font? font)
    {
        if (font is null || _fallback is not { } fallback ||
            System.Environment.CurrentManagedThreadId != _mainThread ||
            _validatingGraph)
            return;

        try
        {
            if (Volatile.Read(ref _fallbackGraphDirty) != 0)
            {
                Interlocked.Exchange(ref _fallbackGraphDirty, 0);
                FallbackDependencies.Clear();
                CollectDependencies(fallback, FallbackDependencies);
            }
            if (SeenFonts.TryGetValue(font, out _) || !GodotObject.IsInstanceValid(font))
                return;
            // Mark before setting a resource property that emits changed.
            SeenFonts.Add(font, Seen);
            if (FallbackDependencies.Contains(font.GetInstanceId()))
                return;

            // Refuse a preexisting unsafe graph before native GetRids or
            // trying to attach another edge. Protect all game locale-font
            // resources from automatic mutation when already used as a
            // fallback for our own root.
            if (!GraphIsSafe(font) || !CanAttach(font, fallback))
                return;

            var own = font.Fallbacks;
            // Preserve inherited fallback order before writing an explicit
            // list. Crucially, write to 'font', NOT its base FontFile.
            // Godot 4.5.1 caches the RIDs on the effective FontVariation;
            // mutating only its base can leave already used variations stale.
            var source = font;
            var inherited = own;
            int depth = 0;
            while (inherited.Count == 0 &&
                   source is FontVariation { BaseFont: not null } variation)
            {
                if (++depth > 64)
                    return;
                source = variation.BaseFont;
                inherited = source.Fallbacks;
            }

            // If a newly created variation really inherited the Chinese
            // fallback, leave it alone. Merely finding the fallback on the
            // base is NOT sufficient: the native RID list must contain it.
            if (inherited.Count > 0 && HasNativeFallback(font, fallback))
            {
                // A direct primary fallback does not need a dependency
                // subscription: its own list setter already invalidates it.
                if (!ContainsDirectFallback(own, fallback))
                    RememberInheritedSources(font);
                return;
            }

            var updated = new Godot.Collections.Array<Font>();
            foreach (var existing in inherited)
                if (existing is not null)
                    updated.Add(existing);
            bool added = !ContainsDirectFallback(updated, fallback);
            if (added)
                updated.Add(fallback);

            bool wasWriting = _writingFallback;
            _writingFallback = true;
            try
            {
                font.Fallbacks = updated;
                if (ContainsDirectFallback(font.Fallbacks, fallback))
                {
                    _patchedFonts++;
                    if (added)
                        AddedPrimaryFallback.GetValue(font, _ => Seen);
                }
            }
            finally
            {
                _writingFallback = wasWriting;
            }
        }
        catch (Exception exception)
        {
            Warn(exception);
        }
    }

    private static bool HasNativeFallback(Font font, Font fallback)
    {
        bool wasValidating = _validatingGraph;
        _validatingGraph = true;
        try
        {
            var fallbackRids = fallback.GetRids();
            if (fallbackRids.Count == 0 || !fallbackRids[0].IsValid)
                return false;
            var primaryRid = fallbackRids[0];
            foreach (var actualRid in font.GetRids())
                if (actualRid == primaryRid)
                    return true;
            return false;
        }
        finally { _validatingGraph = wasValidating; }
    }

    private static bool ContainsDirectFallback(Godot.Collections.Array<Font> fonts, Font target)
    {
        foreach (var item in fonts)
            if (item == target)
                return true;
        return false;
    }

    private static void CollectDependencies(Font root, HashSet<ulong> ids)
    {
        var pending = new Stack<Font>();
        pending.Push(root);
        while (pending.TryPop(out var font))
        {
            if (!GodotObject.IsInstanceValid(font) || !ids.Add(font.GetInstanceId()))
                continue;
            if (font is FontVariation { BaseFont: not null } variation)
                pending.Push(variation.BaseFont);
            foreach (var child in font.Fallbacks)
                if (child is not null)
                    pending.Push(child);
        }
    }

    private static string CheckSample(Font? font, string sample)
    {
        try { return font is not null && ResolvesGlyphs(font, sample) ? "ok" : "FAILED"; }
        catch (Exception exception) { Warn(exception); return "unverified"; }
    }

    // Only used by startup diagnostics. Runtime inspection never shapes text
    // or checks individual characters. A missing glyph has RID(0), even if
    // its index is the non-zero Unicode code point printed in a hex box.
    private static bool ResolvesGlyphs(Font font, string text)
    {
        using var line = new TextLine();
        if (!line.AddString(text, font, 30, "zh_CN"))
            return false;
        _ = line.GetLineWidth();
        var glyphs = TextServerManager.GetPrimaryInterface().ShapedTextGetGlyphs(line.GetRid());
        if (glyphs.Count == 0)
            return false;
        foreach (var glyph in glyphs)
            if (!glyph["font_rid"].AsRid().IsValid || glyph["index"].AsInt32() == 0)
                return false;
        return true;
    }

    private static void Warn(Exception exception)
    {
        if (Interlocked.Increment(ref _warnings) <= 3)
            GD.PushWarning($"[CjkPopupFontFix] Font fallback operation incomplete: {exception.Message}");
    }
}
