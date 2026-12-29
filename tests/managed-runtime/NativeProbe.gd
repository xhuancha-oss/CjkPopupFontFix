extends Node
# Native wrapper calls deliberately bypass the mod's C# Harmony hooks.
func signature(font: Font, text: String) -> Array:
    var line = TextLine.new()
    if not line.add_string(text,font,30,"zh_CN"):
        return []
    line.get_line_width()
    var result = []
    for g in TextServerManager.get_primary_interface().shaped_text_get_glyphs(line.get_rid()):
        result.append([g.font_rid,g.index,g.advance])
    return result

func resolves(font: Font, text: String) -> bool:
    var result = signature(font,text)
    if result.is_empty():
        return false
    for g in result:
        if not g[0].is_valid() or g[1] == 0:
            return false
    return true

func effective_font(control: Object, key: String) -> Font:
    return control.get_theme_font(key)
