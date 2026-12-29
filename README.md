# 模组弹窗中文字体修复 / CJK Popup Font Fix

修复《杀戮尖塔 2》模组界面、下拉框、普通标签和战斗动态文字使用的字体缺少中文字形的问题。不整套替换字体，不修改存档与玩法。

## v1.6.2：实际启动恢复 + 原字体回退 + RitsuLib 兼容

修复实际游戏日志中出现的 “Built-in CJK font validation failed; no fonts modified.” 导致所有字体修复被跳过的问题。优先使用对应语言的共享 CJK 资源；共享资源不可用时尝试同系列原始 FontFile（必要时绕过缓存），不替换任何控件原有字体。若排版诊断暂时不可用而汉字覆盖明确，保留安全候选并记录警告，不让单个诊断中止全部补丁。备用资源只在启动异常时追加尝试。

新增实际 C# 引擎测试：执行本次生产 DLL 的初始化与 Harmony 回调，再使用独立 GDScript 原生接口检查字形，避免测试的 C# 排版方法顺带触发字体修复。

- 延续 v1.5 的实际生效字体资源修复：保留原 Font/FontVariation 对象、已有字形、字重、字号、字距与原有回退顺序，只添加缺字时使用的备用字体。
- 默认使用游戏内置简中 Noto Sans Mono CJK SC；游戏启动时已经选择繁中时优先使用内置 TC。不会把未使用的多语言字体全部预加载。
- SkinChanger 的 Kreon Bold Glyph Space One 与 BlackSouls 全屏战斗文字的 Source Code Pro Medium 仍为两个明确预加载的共享字体。其他字体按使用处理。
- 覆盖常见节点、C# 字体赋值/资源加载、间接 Object.Set 字体赋值、字体 RID 获取、CanvasItem / Font 自定义绘制、字符串/字符宽度测量、TextLine / TextParagraph、RichTextLabel 字体 BBCode（font、name/n、dropcap）、原生字体文件更新。
- 有效字体若已通过基础字体继承回退，就保留继承方式，并弱引用追踪该依赖；中间 BaseFont、其他间接回退资源发生变更时，仅将受影响的已观察字体加入待处理队列，不遍历全场景。后台线程的已观察资源变更转交主线程处理。
- 在 C# SetFallbacks、SetBaseFont 和通用 Object.Set 字体依赖写入前进行有界图检查，拒绝直接/间接循环；无效写入保留原有有效列表。若核心安全补丁无法安装，不启用字体接管。
- RitsuLib v0.6.28（验证版本）：检测到已加载的兼容 RitsuLib 后，仅接管内部 ApplyGameFallbacks 和 ApplyLocaleFallbackPriority，阻止它继续独立修改共享基础字体及建立另一套回退链。其本地化、外部字体替换选择、战斗、设置、其他功能以及配置文件不修改。RitsuLib 不存在时本 Mod 独立运行；陌生签名不强行禁用 RitsuLib。
- RitsuLib 请求与当前主备用字体不同的已知语言时，按需从游戏内置资源追加该语言回退，不一次加载全套。若能确认中文回退是本 Mod 自己追加的，语言备用字体优先于它、但不优先于其他原有字体。已存在的安全回退不被清除。游戏语言在运行中切换时，本 Mod 不全局重写原有字体。
- 启动检查已有控件一次；新控件、待重查字体、Tree 单元格按队列处理，每批最多 128 单元、约 1.5ms 软预算；队列为空即断开下一帧信号。没有周期性树扫描、逐帧全局扫描、逐字符缺字检测。普通富文本仅检查是否含字体标签，字号标签和重复字体路径不占用 32 个不同字体资源的单次预算；字体资源、主题、标签缓存使用弱引用，避免持续保留战斗对象。
- 活跃字体热路径主要为线程检查与弱引用缓存查询；首次配置字体、外部修改字体图和少量富文本资源加载可能触发原生重排。

## 验证

- 实际生产 DLL 在游戏引擎 C# 环境内：RitsuLib 正常字体 18/18、模拟共享备用字体故障 18/18、未加载 RitsuLib 16/16（共 52/52）。
- 游戏本机 MegaDot 4.5.1 隔离回归：66/66。
- 59/59 个 Godot 方法的真实 Harmony 补丁注册通过；直接调用本次 DLL 生产安装方法并检查实际补丁数量，59/59。
- 本机 RitsuLib v0.6.28 的两个私有字体方法签名及补丁注册：2/2。
- 实际生产字体依赖图算法 8/8，字体 BBCode 解析 12/12。
- 游戏 12 种共享字体及已有 glyph RID、index、advance 保持；新增中间字体变体、间接回退变更后重新检查的原生回归；SkinChanger 下拉框及 BlackSouls 三条文字路径通过。2,031 个 BlackSouls 汉字通过原生 shaping 验证。
- Windows 与完整游戏所有 Mod 联合运行、实际视觉和战斗帧时间仍未验证；不能据隔离测试承诺所有 Mod 或 FPS 无变化。详细报告见 TEST_REPORT_zh-CN.md。

## 下载与安装

- [v1.6.2 安装包](https://github.com/xhuancha-oss/CjkPopupFontFix/raw/refs/heads/main/downloads/CjkPopupFontFix-v1.6.2-test.zip)（与本机实测及创意工坊提交的 DLL 一致）。
- SHA-256：0a9f438a9586b352b27f07da5b85f7cbb640a91fc26bffc4861b0abef22d7b5c
- [Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3816150167)

1. 完全退出游戏。
2. 在同一个已安装 Mod 目录替换 CjkPopupFontFix.dll 和 CjkPopupFontFix.json；游戏 v0.115.0 对同 ID 且均启用的本地/创意工坊副本优先加载较新版本；若同时保留本地与创意工坊副本，实际加载以启动日志为准。
3. 启动后检查 godot.log：应出现 [CjkPopupFontFix] 1.6.2 ready、font_hooks=59。隔离测试中三个排版诊断均为 ok；正式游戏若出现 validation=han-coverage-only 或诊断 FAILED，表示启动排版自检未确认，不能据此判断实际显示成功或失败，请查看真实界面与战斗文字。同时启用已知 RitsuLib 时应出现 ritsulib=font-fallback-takeover。未加载时是 ritsulib=not-loaded，未知版本是 ritsulib=unrecognized-font-api。
4. 重点实际验证 SkinChanger 下拉框、BlackSouls 全屏/动态战斗字样、RitsuLib 设置和额外资源计数、其他 Mod 富文本及大量抽牌/出牌过程的帧时间。

## 已知限制

不保证所有 Unicode 字符都有游戏内置字体支持；原始字符串已包含 U+FFFD、图片文字、独立渲染器、完全绕过 C# 入口的原生脚本变更或直接 RID 写入不能由此自动修复。工作线程不执行主动字体配置；已观察字体或继承依赖的变更由主线程延迟处理。主线程延迟队列的 1.5ms 不限制同步首次字体访问、原生字体写入、或其他 Mod 的工作。RitsuLib 接管从本 Mod 初始化并确认备用字体后开始，已经发生的安全回退配置保留；异常第三方原生变更仍需适配。

## 构建/测试

针对游戏 v0.115.0，使用游戏自带 GodotSharp、sts2、Harmony，不要求额外 Mod，也不分发游戏字体。

    dotnet build -c Release
    tests/run-font-regression.sh
    tests/run-compat-probe.sh
    tests/run-managed-runtime-probe.sh

可用 -p:GameManagedDir=/path/to/data_sts2_macos_arm64 指定游戏程序集目录。兼容测试脚本使用本机 .NET 9 SDK 及 RitsuLib 实际安装位置；可传入替代的 RitsuLib 目录与兼容 profile（默认使用本机实际加载记录中的 0.107.1）。原生测试脚本可接受本地汉字集文件以追加覆盖测试。

## 许可证

补丁源代码采用 MIT License。游戏及内置字体归各自权利人所有，本 Mod 不分发。
