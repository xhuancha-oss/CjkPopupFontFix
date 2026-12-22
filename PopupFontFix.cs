using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace CjkPopupFontFix;

[ModInitializer(nameof(Initialize))]
public static class PopupFontFix
{
    private const string FallbackPath =
        "res://themes/fonts/zhs/noto_sans_mono_cjksc_regular_shared.tres";

    private static readonly StringName FontKey = "font";
    private static readonly StringName[] RichTextFontKeys =
        ["normal_font", "bold_font", "italics_font", "bold_italics_font", "mono_font"];

    private static Font? _fallback;
    private static SceneTree? _tree;
    private static readonly Dictionary<(ulong Font, int CodePoint), bool> GlyphChecks = [];
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Font, Font> FontVariants = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Font, Font> CreatedVariants = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, PendingInspection> WatchedControls = new();

    private sealed class PendingInspection
    {
        public bool Scheduled;
    }

    public static void Initialize()
    {
        Callable.From(Install).CallDeferred();
    }

    private static void Install()
    {
        if (_tree is not null)
            return;

        _fallback = ResourceLoader.Load<Font>(FallbackPath);
        if (_fallback is null || !_fallback.HasChar('中'))
        {
            GD.PushError($"[CjkPopupFontFix] Chinese fallback unavailable: {FallbackPath}");
            return;
        }

        if (Engine.GetMainLoop() is not SceneTree tree)
            return;

        _tree = tree;
        tree.NodeAdded += OnNodeAdded;
        RefreshWholeTree();

        var timer = new Godot.Timer
        {
            Name = "CjkPopupFontFixRefreshTimer",
            WaitTime = 0.5,
            Autostart = true,
            ProcessMode = Node.ProcessModeEnum.Always
        };
        timer.Timeout += RefreshWholeTree;
        tree.Root.AddChild(timer);
        GD.Print("[CjkPopupFontFix] 1.2.1 ready: missing Chinese glyphs only; existing font styles preserved.");
    }

    private static void OnNodeAdded(Node node)
    {
        if (node is Control or Window or Label3D)
            Callable.From(() => InspectNode(node)).CallDeferred();
    }

    private static void RefreshWholeTree()
    {
        if (_tree is null || !GodotObject.IsInstanceValid(_tree.Root))
            return;

        // Fonts may be changed by language selection or another mod between scans.
        GlyphChecks.Clear();
        var pending = new Stack<Node>();
        pending.Push(_tree.Root);
        while (pending.TryPop(out var node))
        {
            if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
                continue;

            InspectNode(node);
            foreach (var child in node.GetChildren(includeInternal: true))
                pending.Push(child);
        }
    }

    private static void InspectNode(Node node)
    {
        if (!GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
            return;

        if (node is Control control && node is Label or RichTextLabel or Button or LineEdit or TextEdit)
            WatchControl(control);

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
            case Window window when window != _tree?.Root:
                if (GetMissingGlyphVariant(window.GetThemeFont("title_font"), window.Title) is { } titleFont)
                    window.AddThemeFontOverride("title_font", titleFont);
                break;
            case Label3D label3D:
                if (GetMissingGlyphVariant(label3D.Font ?? ThemeDB.FallbackFont, label3D.Text) is { } font3D)
                    label3D.Font = font3D;
                break;
        }
    }

    private static void WatchControl(Control control)
    {
        if (WatchedControls.TryGetValue(control, out _))
            return;

        var state = new PendingInspection();
        WatchedControls.Add(control, state);
        void Schedule()
        {
            if (state.Scheduled || !GodotObject.IsInstanceValid(control) || control.IsQueuedForDeletion())
                return;
            state.Scheduled = true;
            Callable.From(() =>
            {
                state.Scheduled = false;
                InspectNode(control);
            }).CallDeferred();
        }

        control.ThemeChanged += Schedule;
        control.MinimumSizeChanged += Schedule;
        if (control is OptionButton options)
            options.ItemSelected += _ => Schedule();
    }

    private static void EnsureThemeGlyphs(Control control, StringName key, string text)
    {
        if (GetMissingGlyphVariant(control.GetThemeFont(key), text) is { } variant)
            control.AddThemeFontOverride(key, variant);
    }

    private static bool IsChineseGlyph(int codePoint) =>
        codePoint is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF
            or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF
            or >= 0x3000 and <= 0x303F or >= 0xFF01 and <= 0xFF60;

    private static Font? GetMissingGlyphVariant(Font? font, string? text)
    {
        if (_fallback is null || font is null || string.IsNullOrEmpty(text))
            return null;

        var fontId = font.GetInstanceId();
        if (font == _fallback || CreatedVariants.TryGetValue(font, out _))
            return null;

        foreach (var rune in text.EnumerateRunes())
        {
            if (!IsChineseGlyph(rune.Value))
                continue;

            var key = (fontId, rune.Value);
            if (!GlyphChecks.TryGetValue(key, out bool hasGlyph))
            {
                hasGlyph = font.HasChar(rune.Value) || CanRenderWithSystemFallback(font, rune);
                GlyphChecks[key] = hasGlyph;
            }
            if (!hasGlyph && _fallback.HasChar(rune.Value))
                return FontVariants.GetValue(font, CreateVariant);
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

    private static Font CreateVariant(Font font)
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
        foreach (var fallback in source.Fallbacks)
            fallbacks.Add(fallback);
        fallbacks.Add(_fallback!);
        variant.Fallbacks = fallbacks;
        CreatedVariants.Add(variant, font);
        GD.Print($"[CjkPopupFontFix] Created local CJK fallback variant for {font.GetFontName()} (id={font.GetInstanceId()}).");
        return variant;
    }
}
