extends SceneTree

# Use the game engine's native TextServer against installed resources. This
# deliberately does not start the game or execute any other mod's code.
const CJK = "res://themes/fonts/zhs/noto_sans_mono_cjksc_regular_shared.tres"
const SHARED = [
    "res://themes/kreon_bold_glyph_space_one.tres",
    "res://themes/kreon_bold_glyph_space_two.tres",
    "res://themes/kreon_bold_glyph_space_three.tres",
    "res://themes/kreon_bold_shared.tres",
    "res://themes/kreon_regular_glyph_space_one.tres",
    "res://themes/kreon_regular_glyph_space_two.tres",
    "res://themes/kreon_regular_shared.tres",
    "res://themes/bitter_medium_italic_glyph_space_one.tres",
    "res://themes/source_code_pro_medium_shared.tres",
    "res://themes/source_code_pro_semibold_shared.tres",
    "res://themes/spectral_bold_shared.tres",
    "res://themes/spectral_glphy_space_two.tres",
]
var failures := 0
var checks := 0

func check(condition: bool, message: String):
    checks += 1
    if condition:
        print("PASS ", message)
    else:
        failures += 1
        push_error("FAIL " + message)

func signature(font: Font, sample: String) -> Array:
    var line := TextLine.new()
    line.add_string(sample, font, 30, "zh_CN")
    line.get_line_width()
    var result := []
    for glyph in TextServerManager.get_primary_interface().shaped_text_get_glyphs(line.get_rid()):
        result.append([glyph.font_rid, glyph.index, glyph.advance])
    return result

func resolves(font: Font, text: String) -> bool:
    var glyphs = signature(font, text)
    if glyphs.is_empty():
        return false
    for glyph in glyphs:
        if not glyph[0].is_valid() or glyph[1] == 0:
            return false
    return true

# Mirrors the native resource operation used by the C# mod, not the Harmony
# invocation itself. The latter must be checked in an actual modded game.
func append_fallback(font: Font, fallback: Font) -> bool:
    var own = font.fallbacks
    var source = font
    var inherited = own
    var depth = 0
    while inherited.is_empty() and source is FontVariation and source.base_font != null:
        depth += 1
        if depth > 64:
            return false
        source = source.base_font
        inherited = source.fallbacks
    if not inherited.is_empty():
        var backup_rids = fallback.get_rids()
        if not backup_rids.is_empty() and backup_rids[0].is_valid() and font.get_rids().has(backup_rids[0]):
            return false
    var updated: Array[Font] = inherited.duplicate()
    if not updated.has(fallback):
        updated.append(fallback)
    font.fallbacks = updated
    return true

# Native-side reproduction of graph edges, WITHOUT executing the known
# crashing reverse write. The managed test separately executes the actual
# production FontGraphGuard algorithm.
func graph_safe(font: Font, forbidden: int, visiting: Dictionary = {}, done: Dictionary = {}) -> bool:
    var id = font.get_instance_id()
    if id == forbidden or visiting.has(id):
        return false
    if done.has(id):
        return true
    visiting[id] = true
    if font is FontVariation and font.base_font != null:
        if not graph_safe(font.base_font, forbidden, visiting, done):
            return false
    for f in font.fallbacks:
        if f != null and not graph_safe(f, forbidden, visiting, done):
            return false
    visiting.erase(id)
    done[id] = true
    return true

# A controlled Latin shaping microbenchmark; it is not a gameplay FPS test.
func shape_workload(font: Font, count: int, offset: int) -> int:
    var start = Time.get_ticks_usec()
    for i in range(count):
        var line = TextLine.new()
        line.add_string("Attack + Block " + str(offset + i), font, 24, "en")
        line.get_line_width()
    return Time.get_ticks_usec() - start

func compare_shaping(before: Font, after: Font):
    shape_workload(before, 500, 0)
    shape_workload(after, 500, 0)
    var baseline = []
    var patched = []
    for round in range(5):
        var offset = 10000 + round * 3000
        if round % 2 == 0:
            baseline.append(shape_workload(before, 3000, offset))
            patched.append(shape_workload(after, 3000, offset))
        else:
            patched.append(shape_workload(after, 3000, offset))
            baseline.append(shape_workload(before, 3000, offset))
    baseline.sort()
    patched.sort()
    print("LATIN_SHAPING_3000_MEDIAN_US_BEFORE=", baseline[2], " AFTER=", patched[2],
        " BASELINE_SAMPLES=", baseline, " PATCHED_SAMPLES=", patched)

func _initialize():
    call_deferred("run")

func run():
    var started = Time.get_ticks_usec()
    var args = OS.get_cmdline_user_args()
    if args.is_empty() or not ProjectSettings.load_resource_pack(args[0], false):
        push_error("Could not mount installed game resources")
        quit(1)
        return
    var fallback = load(CJK) as Font
    if fallback == null:
        push_error("Missing game CJK font")
        quit(1)
        return
    var sample = "猪煲Q版·战斗中动态中文123"
    check(resolves(fallback, sample), "built-in CJK fallback")
    var fonts: Array[Font] = []
    var latin_before: Array = []
    for path in SHARED:
        var font = load(path) as Font
        if font == null:
            check(false, "load " + path)
            quit(1)
            return
        fonts.append(font)
        latin_before.append(signature(font, "AbQ123"))
    # Keep a separate unmodified variation of actual Source Code Pro for
    # the benchmark; the later patch writes to the original resource only.
    var benchmark_before = fonts[8].duplicate() as Font
    var selector = fonts[0]
    check(not resolves(selector, sample), "reproduce original missing selector glyphs on this host")
    var base = selector
    while base is FontVariation and base.base_font != null:
        base = base.base_font
    base.fallbacks = [fallback]
    check(not resolves(selector, sample), "reproduce stale cached variation when only base is patched")
    for i in range(fonts.size()):
        var font = fonts[i]
        append_fallback(font, fallback)
        check(resolves(font, sample), "effective font: " + SHARED[i])
        check(latin_before[i] == signature(font, "AbQ123"), "original glyph RID, index, advance: " + SHARED[i])
        check(not append_fallback(font, fallback), "no redundant mutation: " + SHARED[i])
    var serif = load("res://themes/fonts/zhs/source_han_serif_sc_medium_shared.tres") as Font
    var serif_before = signature(serif, sample)
    append_fallback(serif, fallback)
    check(serif_before == signature(serif, sample), "existing Chinese glyphs and advance unchanged")
    var option = OptionButton.new()
    option.add_theme_font_override("font", selector)
    root.add_child(option)
    option.add_item("猪煲Q版")
    option.select(0)
    check(option.get_theme_font("font") == selector and resolves(option.get_theme_font("font"), option.get_item_text(0)), "OptionButton original font and Chinese")
    var code = load("res://themes/source_code_pro_medium_shared.tres") as Font
    var fullscreen = Label.new()
    fullscreen.add_theme_font_override("font", code)
    root.add_child(fullscreen)
    fullscreen.text = "绝望变化·战斗"
    check(fullscreen.get_theme_font("font") == code and resolves(fullscreen.get_theme_font("font"), fullscreen.text), "BlackSouls explicit Source Code Pro Label")
    var floating = Label.new()
    root.add_child(floating)
    var default_font = floating.get_theme_font("font")
    append_fallback(default_font, fallback)
    floating.text = "生命回复·属性变化"
    check(floating.get_theme_font("font") == default_font and resolves(default_font, floating.text), "BlackSouls inherited default Label")
    floating.text = "回合中途生成中文Q123"
    check(resolves(floating.get_theme_font("font"), floating.text), "text changes without font reassignment")
    var variation = FontVariation.new()
    variation.base_font = code
    variation.spacing_glyph = 3
    var variation_before = signature(variation, "AbQ123")
    var inherited = resolves(variation, sample)
    var mutated = append_fallback(variation, fallback)
    check((not inherited or not mutated) and resolves(variation, sample) and variation_before == signature(variation, "AbQ123"), "runtime FontVariation preserves typography")
    # Existing non-CJK fallback must keep its position.
    var custom = FontVariation.new()
    custom.base_font = code
    var existing = FontVariation.new()
    existing.base_font = serif
    custom.fallbacks = [existing]
    append_fallback(custom, fallback)
    check(custom.fallbacks.size() >= 1 and custom.fallbacks[0] == existing and resolves(custom, sample), "existing fallback priority is preserved without duplicate native RIDs")
    # Downfall-style scene subresource and Ritsu-style custom layout:
    # a raw font/FontVariation may never have a Label or ResourceLoader
    # C# assignment. Measure/shape only after configuring the effective font.
    var raw = load("res://fonts/kreon_regular.ttf") as Font
    var manual = FontVariation.new()
    manual.base_font = raw
    manual.spacing_glyph = 1
    var prior = signature(manual, "AbQ123")
    check(not resolves(manual, sample), "unobserved custom-draw font reproduces missing Han")
    append_fallback(manual, fallback)
    check(resolves(manual, sample) and signature(manual, "AbQ123") == prior, "manual drawing font resolves Han without changing original glyphs")
    check(manual.get_string_size(sample, HORIZONTAL_ALIGNMENT_LEFT, -1, 30).x > 0, "manual text measurement")
    var paragraph := TextParagraph.new()
    check(paragraph.add_string(sample, manual, 30, "zh_CN") and paragraph.get_line_count() > 0, "TextParagraph layout with original font")
    # A cached effective variation can depend on a middle BaseFont or an
    # indirect fallback resource. After change, repeat native observation
    # as the production weak dependency index schedules.
    var source := FontVariation.new()
    source.base_font = raw
    source.fallbacks = [fallback]
    var middle := FontVariation.new()
    middle.base_font = source
    var outer := FontVariation.new()
    outer.base_font = middle
    append_fallback(outer, fallback)
    check(resolves(outer, sample), "multi-level variation resolves initial inherited fallback")
    middle.base_font = raw
    append_fallback(outer, fallback)
    check(resolves(outer, sample), "middle BaseFont replacement followed by effective re-observation")
    var indirect := FontVariation.new()
    indirect.base_font = raw
    indirect.fallbacks = [fallback]
    var custom_chain := FontVariation.new()
    custom_chain.base_font = raw
    custom_chain.fallbacks = [indirect]
    append_fallback(custom_chain, fallback)
    check(resolves(custom_chain, sample), "indirect fallback chain resolves initial Chinese")
    indirect.fallbacks = []
    append_fallback(custom_chain, fallback)
    check(resolves(custom_chain, sample) and custom_chain.fallbacks[0] == indirect, "indirect fallback removal followed by re-observation preserves priority")
    var rich := RichTextLabel.new()
    root.add_child(rich)
    rich.bbcode_enabled = true
    rich.text = "[font=" + SHARED[0] + "]" + sample + "[/font]"
    check(rich.get_parsed_text() == sample and resolves(selector, sample), "native BBCode custom-font route")
    # Real CJK fallback dependency shape from the earlier crashing test.
    # Only the safe forward edge is installed. Guard must reject the
    # reverse edge before calling FontFile.set_fallbacks.
    var tc = load("res://themes/fonts/zht/noto_sans_mono_cjktc_regular_shared.tres") as Font
    var cjk_base = fallback
    while cjk_base is FontVariation and cjk_base.base_font != null:
        cjk_base = cjk_base.base_font
    var tc_original = tc.fallbacks.duplicate()
    var base_original = cjk_base.fallbacks.duplicate()
    tc.fallbacks = [fallback]
    check(tc.fallbacks.has(fallback), "safe TC-to-SC edge accepted by engine")
    check(not graph_safe(tc, cjk_base.get_instance_id(), {}, {}), "preflight refuses indirect TC->SC->base cycle")
    check(cjk_base.fallbacks == base_original, "protected base fallback untouched")
    tc.fallbacks = tc_original
    check(resolves(fallback, sample), "CJK remains usable after rejected cyclic write")
    check(resolves(tc, sample), "Traditional Chinese fallback resolves sample")
    if FileAccess.file_exists("res://han_probe.txt"):
        var han = FileAccess.get_file_as_string("res://han_probe.txt")
        check(resolves(selector, han), "all collected Han codepoints through selector")
        check(resolves(code, han), "all collected Han codepoints through battle font")
        check(resolves(default_font, han), "all collected Han codepoints through default font")
    check(resolves(default_font, "✕") and resolves(code, "✕"), "BlackSouls close symbol resolves through both fonts")
    check(resolves(default_font, "�"), "literal replacement character has a renderable glyph")
    var t = Time.get_ticks_usec()
    var repeat_mutations = 0
    for i in range(10000):
        if append_fallback(code, fallback):
            repeat_mutations += 1
    check(repeat_mutations == 0, "10000 repeated font observations cause no mutation")
    print("NATIVE_REPEAT_TEST_US=", Time.get_ticks_usec() - t)
    compare_shaping(benchmark_before, code)
    print("FONT_REGRESSION_CHECKS=", checks, " FAILURES=", failures, " ELAPSED_US=", Time.get_ticks_usec() - started)
    quit(0 if failures == 0 else 1)
