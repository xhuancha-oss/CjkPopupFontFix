# 模组弹窗中文字体修复 / CJK Popup Font Fix

修复《杀戮尖塔 2》中部分模组动态创建的弹窗、按钮、复选框和标签在简体中文环境下显示为方框乱码的问题。

## 原因与修复方式

部分模组直接创建 Godot `Control`，没有指定游戏的本地化字体。这些控件会回退到 Godot 默认拉丁字体，因此中文字符显示为方框。

1.2.1 会检查原版和模组界面文本中的实际中文字形。如果已有字体及系统备用字体都不能显示该字符，补丁为该控件创建保留原字体及现有字体回退链的局部字体变体，并追加游戏内置的 Noto Sans 中文备用字体。

此版本移除了 1.1.0 的全局字体替换逻辑，避免原版界面被统一改成宋体。新建控件、主题变化和下拉框选项切换会触发检查，每半秒补扫一次动态更新的文字。

它不会修改文本内容，不会修改存档，也不包含或重新分发任何字体文件。

## 安装

把以下两个文件放在同一个本地模组目录中：

- `CjkPopupFontFix.dll`
- `CjkPopupFontFix.json`

macOS 本地模组目录示例：

`SlayTheSpire2.app/Contents/MacOS/mods/CjkPopupFontFix/`

然后在游戏的模组列表中启用“模组弹窗中文字体修复”。

从旧版升级时请完全退出游戏，更新 DLL 和 JSON。如果曾手动添加 `override.cfg`，请移除其中由旧补丁添加的 `gui/theme/custom_font` 设置后重启。

## 创意工坊打包

上传目录的根目录应直接包含 `CjkPopupFontFix.dll` 和 `CjkPopupFontFix.json`。本模组是 DLL-only，不需要 `.pck`。

发布前可以在 `CjkPopupFontFix.json` 中修改作者、说明和版本号。

## 兼容性

- 面向游戏版本 `0.115.0` 构建。
- 不依赖 BaseLib 或其他模组。
- 当前使用游戏内置的简体中文字体资源。
- 保留游戏或其他模组已经指定的字体，仅对检测到缺字的控件添加局部备用字体。

## 构建

需要 .NET 9 SDK，并已安装《杀戮尖塔 2》。在本目录运行：

```sh
dotnet build -c Release
```

如果游戏不在默认位置，可指定程序集目录：

```sh
dotnet build -c Release -p:GameManagedDir=/path/to/data_sts2_macos_arm64
```

## 许可证

补丁源代码采用 MIT License。游戏及其内置字体的版权归各自权利人所有；本项目不分发这些资源。
