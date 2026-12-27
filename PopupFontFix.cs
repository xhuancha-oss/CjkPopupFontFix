using System.Diagnostics;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.CommonUi;

namespace CjkPopupFontFix;

[ModInitializer(nameof(Initialize))]
public static class PopupFontFix
{
    private const string FallbackPath =
        "res://themes/fonts/zhs/noto_sans_mono_cjksc_regular_shared.tres";

    private static SceneTree? _tree;
    private static bool _startupScheduled;
    private static bool _startupComplete;
    private static readonly Dictionary<ulong, PopupWatch> OpenTreePopups = [];

    public static void Initialize()
    {
        Callable.From(Install).CallDeferred();
    }

    private static void Install()
    {
        if (_tree is not null || Engine.GetMainLoop() is not SceneTree tree)
            return;

        _tree = tree;
        tree.NodeAdded += OnNodeAdded;
        if (NGame.Instance?.MainMenu is { } menu && GodotObject.IsInstanceValid(menu) && menu.IsInsideTree())
            ScheduleStartupScan();
    }

    private static void OnNodeAdded(Node node)
    {
        if (!_startupComplete)
        {
            if (node is NMainMenu)
                ScheduleStartupScan();
            return;
        }

        // This is only a constant-time popup-type check, not a scene scan.
        if (IsPopupRoot(node))
            WatchPopup(node, inspectOnShow: true);
    }

    private static void ScheduleStartupScan()
    {
        if (_startupScheduled)
            return;
        _startupScheduled = true;
        Callable.From(RunStartupScan).CallDeferred();
    }

    private static void RunStartupScan()
    {
        if (_tree is null || !GodotObject.IsInstanceValid(_tree.Root))
            return;

        RunScan(_tree.Root, startup: true);
        _startupComplete = true;
        GD.Print("[CjkPopupFontFix] 1.3.0 ready: startup once, popup-only on show; no polling.");
    }

    private static bool IsPopupRoot(Node node)
    {
        if (node is Window)
            return node != _tree?.Root;
        if (node is not Control || node is NModalContainer)
            return false;
        if (node.GetParent() is NModalContainer)
            return true;
        if (HasPopupName(node.GetType().Name))
            return true;

        // Mods can create a generic panel/container instead of a named C# popup class.
        return (node is Panel or PanelContainer or CenterContainer or MarginContainer ||
                node.GetType() == typeof(Control)) && HasPopupName(node.Name.ToString());
    }

    private static bool HasPopupName(string name) =>
        name.EndsWith("Popup", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("Dialog", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("Modal", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("PopupPanel", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("DialogPanel", StringComparison.OrdinalIgnoreCase);

    private static bool IsVisible(Node node) => node switch
    {
        Window window => window.Visible,
        Control control => control.IsVisibleInTree(),
        _ => false
    };

    private static void WatchPopup(Node node, bool inspectOnShow)
    {
        var id = node.GetInstanceId();
        if (OpenTreePopups.ContainsKey(id))
            return;

        var watch = new PopupWatch(id);
        OpenTreePopups.Add(id, watch);
        node.TreeExiting += watch.Detach;
        if (node is Window window)
            window.VisibilityChanged += watch.OnVisibilityChanged;
        else if (node is Control control)
            control.VisibilityChanged += watch.OnVisibilityChanged;

        if (inspectOnShow)
            watch.Schedule();
    }

    private sealed class PopupWatch(ulong id)
    {
        private bool _scheduled;
        private bool _detached;

        private Node? GetNode() => GodotObject.IsInstanceIdValid(id)
            ? GodotObject.InstanceFromId(id) as Node : null;

        public void OnVisibilityChanged()
        {
            if (GetNode() is { } node && IsVisible(node))
                Schedule();
        }

        public void Schedule()
        {
            if (_scheduled || _detached)
                return;
            _scheduled = true;
            Callable.From(InspectIfVisible).CallDeferred();
        }

        private void InspectIfVisible()
        {
            _scheduled = false;
            if (_detached || GetNode() is not { } node || !node.IsInsideTree() ||
                node.IsQueuedForDeletion() || !IsVisible(node))
                return;
            RunScan(node, startup: false);
        }

        public void Detach()
        {
            _detached = true;
            if (GetNode() is { } node)
            {
                node.TreeExiting -= Detach;
                if (node is Window window)
                    window.VisibilityChanged -= OnVisibilityChanged;
                else if (node is Control control)
                    control.VisibilityChanged -= OnVisibilityChanged;
            }
            OpenTreePopups.Remove(id);
        }
    }

    private static void RunScan(Node subtree, bool startup)
    {
        if (_tree is null || !GodotObject.IsInstanceValid(subtree))
            return;
        var fallback = ResourceLoader.Load<Font>(FallbackPath);
        if (fallback is null || !fallback.HasChar('中'))
        {
            GD.PushError($"[CjkPopupFontFix] Chinese fallback unavailable: {FallbackPath}");
            return;
        }

        // Temporary caches are scoped to a single scan, never held for a whole run.
        var watch = Stopwatch.StartNew();
        var scan = new FontScan(fallback, _tree.Root);
        scan.Run(subtree, startup);
        if (startup || scan.VariantCount > 0)
            GD.Print($"[CjkPopupFontFix] {(startup ? "startup" : "popup")} scan complete: " +
                     $"nodes={scan.NodeCount}, font_variants={scan.VariantCount}, elapsed_ms={watch.ElapsedMilliseconds}.");
    }

    private sealed class FontScan(Font fallback, Window root)
    {
        private const int MaxCachedGlyphs = 4096;
        private static readonly StringName FontKey = "font";
        private static readonly StringName[] RichTextFontKeys =
            ["normal_font", "bold_font", "italics_font", "bold_italics_font", "mono_font"];
        private readonly Dictionary<(ulong Font, int CodePoint), bool> _glyphChecks = [];
        private readonly Dictionary<ulong, Font> _fontVariants = [];
        private readonly HashSet<ulong> _createdVariants = [];

        public int NodeCount { get; private set; }
        public int VariantCount => _fontVariants.Count;

        public void Run(Node subtree, bool startup)
        {
            var pending = new Stack<Node>();
            pending.Push(subtree);
            while (pending.TryPop(out var node))
            {
                if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
                    continue;

                NodeCount++;
                if (startup && IsPopupRoot(node))
                    WatchPopup(node, inspectOnShow: false);
                InspectNode(node);
                for (int i = node.GetChildCount(includeInternal: true) - 1; i >= 0; i--)
                    pending.Push(node.GetChild(i, includeInternal: true));
            }
        }

        private void InspectNode(Node node)
        {
            if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
                return;

            switch (node)
            {
                case Label label:
                    if (label.LabelSettings is { Font: not null } settings)
                    {
                        if (GetMissingGlyphVariant(settings.Font, label.Text) is { } variant)
                        {
                            var localSettings = (LabelSettings)settings.Duplicate();
                            localSettings.Font = variant;
                            label.LabelSettings = localSettings;
                        }
                    }
                    else
                        EnsureThemeGlyphs(label, FontKey, label.Text);
                    break;
                case RichTextLabel richText:
                    var text = richText.GetParsedText();
                    foreach (var key in RichTextFontKeys)
                        EnsureThemeGlyphs(richText, key, text);
                    break;
                case OptionButton options:
                    if (options.Selected >= 0 && options.Selected < options.ItemCount)
                        EnsureThemeGlyphs(options, FontKey, options.GetItemText(options.Selected));
                    EnsureThemeGlyphs(options, FontKey, options.Text);
                    break;
                case Button button:
                    EnsureThemeGlyphs(button, FontKey, button.Text);
                    break;
                case LineEdit lineEdit:
                    EnsureThemeGlyphs(lineEdit, FontKey, lineEdit.Text);
                    EnsureThemeGlyphs(lineEdit, FontKey, lineEdit.PlaceholderText);
                    break;
                case TextEdit textEdit:
                    EnsureThemeGlyphs(textEdit, FontKey, textEdit.Text);
                    EnsureThemeGlyphs(textEdit, FontKey, textEdit.PlaceholderText);
                    break;
                case PopupMenu menu:
                    for (int i = 0; i < menu.ItemCount; i++)
                    {
                        StringName key = menu.IsItemSeparator(i) ? "font_separator" : FontKey;
                        if (GetMissingGlyphVariant(menu.GetThemeFont(key), menu.GetItemText(i)) is { } variant)
                            menu.AddThemeFontOverride(key, variant);
                    }
                    break;
                case ItemList list:
                    for (int i = 0; i < list.ItemCount; i++)
                        EnsureThemeGlyphs(list, FontKey, list.GetItemText(i));
                    break;
                case TabBar tabBar:
                    for (int i = 0; i < tabBar.TabCount; i++)
                        EnsureThemeGlyphs(tabBar, FontKey, tabBar.GetTabTitle(i));
                    break;
                case TabContainer tabs:
                    for (int i = 0; i < tabs.GetTabCount(); i++)
                        EnsureThemeGlyphs(tabs, FontKey, tabs.GetTabTitle(i));
                    break;
                case Tree tree:
                    for (int i = 0; i < tree.Columns; i++)
                        EnsureThemeGlyphs(tree, "title_button_font", tree.GetColumnTitle(i));
                    for (var item = tree.GetRoot(); item is not null; item = item.GetNextInTree())
                    {
                        for (int i = 0; i < tree.Columns; i++)
                        {
                            if (GetMissingGlyphVariant(item.GetCustomFont(i) ?? tree.GetThemeFont(FontKey), item.GetText(i)) is { } variant)
                                item.SetCustomFont(i, variant);
                        }
                    }
                    break;
                case Window window when window != root:
                    if (GetMissingGlyphVariant(window.GetThemeFont("title_font"), window.Title) is { } titleFont)
                        window.AddThemeFontOverride("title_font", titleFont);
                    break;
                case Label3D label3D:
                    if (GetMissingGlyphVariant(label3D.Font ?? ThemeDB.FallbackFont, label3D.Text) is { } font3D)
                        label3D.Font = font3D;
                    break;
            }
        }

        private void EnsureThemeGlyphs(Control control, StringName key, string text)
        {
            if (ContainsChineseGlyph(text) && GetMissingGlyphVariant(control.GetThemeFont(key), text) is { } variant)
                control.AddThemeFontOverride(key, variant);
        }

        private static bool ContainsChineseGlyph(string text)
        {
            foreach (var rune in text.EnumerateRunes())
                if (IsChineseGlyph(rune.Value))
                    return true;
            return false;
        }

        private static bool IsChineseGlyph(int codePoint) =>
            codePoint is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF
                or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF
                or >= 0x3000 and <= 0x303F or >= 0xFF01 and <= 0xFF60;

        private Font? GetMissingGlyphVariant(Font? font, string? text)
        {
            if (font is null || string.IsNullOrEmpty(text))
                return null;

            var fontId = font.GetInstanceId();
            if (font == fallback || _createdVariants.Contains(fontId))
                return null;

            foreach (var rune in text.EnumerateRunes())
            {
                if (!IsChineseGlyph(rune.Value))
                    continue;

                var key = (fontId, rune.Value);
                if (!_glyphChecks.TryGetValue(key, out bool hasGlyph))
                {
                    hasGlyph = font.HasChar(rune.Value) || CanRenderWithSystemFallback(font, rune);
                    if (_glyphChecks.Count < MaxCachedGlyphs)
                        _glyphChecks[key] = hasGlyph;
                }
                if (!hasGlyph && fallback.HasChar(rune.Value))
                {
                    if (!_fontVariants.TryGetValue(fontId, out var variant))
                    {
                        variant = CreateVariant(font);
                        _fontVariants.Add(fontId, variant);
                    }
                    return variant;
                }
            }
            return null;
        }

        private static bool CanRenderWithSystemFallback(Font font, Rune rune)
        {
            using var line = new TextLine();
            if (!line.AddString(rune.ToString(), font, 24, "zh_CN"))
                return false;
            var glyphs = TextServerManager.GetPrimaryInterface().ShapedTextGetGlyphs(line.GetRid());
            foreach (var glyph in glyphs)
                if (glyph["font_rid"].AsRid().IsValid && glyph["index"].AsInt32() != 0)
                    return true;
            return false;
        }

        private Font CreateVariant(Font font)
        {
            // Copy variation axes, weight, slant and spacing if already customized.
            // A new wrapper shares the original FontFile/SystemFont without copying
            // or modifying its glyph cache or resource.
            var variant = font is FontVariation existing
                ? (FontVariation)existing.Duplicate()
                : new FontVariation { BaseFont = font };

            var source = font;
            while (source is FontVariation { BaseFont: not null } parent && source.Fallbacks.Count == 0)
                source = parent.BaseFont;

            var fallbacks = new Godot.Collections.Array<Font>();
            foreach (var existingFallback in source.Fallbacks)
                fallbacks.Add(existingFallback);
            fallbacks.Add(fallback);
            variant.Fallbacks = fallbacks;
            _createdVariants.Add(variant.GetInstanceId());
            return variant;
        }
    }
}
