# 模组弹窗中文字体修复 / CJK Popup Font Fix

修复《杀戮尖塔 2》中部分模组动态创建的弹窗、按钮、复选框和标签在简体中文环境下显示为方框乱码的问题。

## 原因与修复方式

部分模组直接创建 Godot `Control`，没有指定游戏的本地化字体。这些控件会回退到 Godot 默认拉丁字体，因此中文字符显示为方框。

本模组在启动时把游戏自带的简体中文字体设为 Godot 的默认字体、项目字体和最终备用字体。它还会监视新创建的界面控件，并覆盖模组私有 `Theme`、`LabelSettings`、富文本和 3D 标签里的拉丁字体；每两秒做一次轻量补漏扫描，覆盖在进入场景后才设置字体的游戏内弹窗。

它不会修改文本内容，不会修改存档，也不包含或重新分发任何字体文件。

## 安装

把以下两个文件放在同一个本地模组目录中：

- `CjkPopupFontFix.dll`
- `CjkPopupFontFix.json`

macOS 本地模组目录示例：

`SlayTheSpire2.app/Contents/MacOS/mods/CjkPopupFontFix/`

然后在游戏的模组列表中启用“模组弹窗中文字体修复”。

## 创意工坊打包

上传目录的根目录应直接包含 `CjkPopupFontFix.dll` 和 `CjkPopupFontFix.json`。本模组是 DLL-only，不需要 `.pck`。

发布前可以在 `CjkPopupFontFix.json` 中修改作者、说明和版本号。

## 兼容性

- 面向游戏版本 `0.107.1` 构建。
- 不依赖 BaseLib 或其他模组。
- 当前使用游戏内置的简体中文字体资源。
- 如果其他字体模组也修改 Godot 全局默认字体，最终显示取决于模组加载顺序。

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
