using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace CjkPopupFontFix;

/// <summary>
/// Gives controls created by mods at runtime the same Simplified Chinese font
/// that the base game uses. No font file is bundled or redistributed.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class PopupFontFix
{
    private const string FontPath =
        "res://themes/fonts/zhs/source_han_serif_sc_medium_shared.tres";

    private static readonly StringName[] FontThemeKeys =
    [
        "font",
        "normal_font",
        "bold_font",
        "italics_font",
        "bold_italics_font",
        "mono_font"
    ];

    private static Font? _font;
    private static SceneTree? _tree;
    private static Godot.Timer? _refreshTimer;

    public static void Initialize()
    {
        // Mod initializers can run while the first scene is still being built.
        // A deferred call applies the theme after the current engine callback.
        Callable.From(Install).CallDeferred();
    }

    private static void Install()
    {
        var font = ResourceLoader.Load<Font>(FontPath);
        if (font is null)
        {
            GD.PushError($"[CjkPopupFontFix] Could not load built-in font: {FontPath}");
            return;
        }

        _font = font;

        // Cover all three routes Godot can use for controls without their own
        // font override: the default theme, project theme and final fallback.
        ThemeDB.FallbackFont = font;

        var defaultTheme = ThemeDB.GetDefaultTheme();
        defaultTheme.DefaultFont = font;

        var projectTheme = ThemeDB.GetProjectTheme();
        if (projectTheme is not null)
        {
            projectTheme.DefaultFont = font;
        }

        _tree = Engine.GetMainLoop() as SceneTree;
        if (_tree is null)
        {
            GD.PushError("[CjkPopupFontFix] SceneTree is not available.");
            return;
        }

        // Mod UIs often assign a private Theme or LabelSettings after they are
        // constructed. Patch every new control after its setup callback.
        _tree.NodeAdded += OnNodeAdded;

        ApplyRecursively(_tree.Root);

        // A small periodic pass catches controls that replace their font/theme
        // after entering the tree (a common pattern in settings and run popups).
        _refreshTimer = new Godot.Timer
        {
            Name = "CjkPopupFontFixRefreshTimer",
            WaitTime = 2.0,
            OneShot = false,
            Autostart = true
        };
        _refreshTimer.Timeout += RefreshWholeTree;
        _tree.Root.AddChild(_refreshTimer);

        GD.Print($"[CjkPopupFontFix] Installed universal CJK UI font guard: {FontPath}");
    }

    private static void OnNodeAdded(Node node)
    {
        if (node is not Control && node is not Label3D)
        {
            return;
        }

        Callable.From(() => ApplyRecursively(node)).CallDeferred();
    }

    private static void RefreshWholeTree()
    {
        if (_tree is not null && GodotObject.IsInstanceValid(_tree.Root))
        {
            ApplyRecursively(_tree.Root);
        }
    }

    private static void ApplyRecursively(Node node)
    {
        if (_font is null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        if (node is Control control)
        {
            ApplyToControl(control);
        }
        else if (node is Label3D label3D)
        {
            label3D.Font = _font;
        }

        foreach (var child in node.GetChildren())
        {
            ApplyRecursively(child);
        }
    }

    private static void ApplyToControl(Control control)
    {
        if (_font is null)
        {
            return;
        }

        control.BeginBulkThemeOverride();
        foreach (var key in FontThemeKeys)
        {
            if (!control.HasThemeFontOverride(key) || control.GetThemeFont(key) != _font)
            {
                control.AddThemeFontOverride(key, _font);
            }
        }
        control.EndBulkThemeOverride();

        // A control-local Theme wins over ThemeDB, so update that route too.
        if (control.Theme is not null && control.Theme.DefaultFont != _font)
        {
            control.Theme.DefaultFont = _font;
        }

        // LabelSettings has still higher priority than theme font overrides.
        if (control is Label { LabelSettings: not null } label &&
            label.LabelSettings.Font != _font)
        {
            label.LabelSettings.Font = _font;
        }
    }
}
