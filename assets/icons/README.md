# 插件图标

五个入口的图标取自「文件上传管理」项目的图标体系：

- 源目录：`文件归档\文件管理系统\项目图标\图标1`
- 视觉规则：蓝色底板 + 白色线性图形，与 `ribbon\png\24` 的工具条图标保持一致
- 语义对应：
  - `NoteTool` → `ic-file-plus`（注释/新增说明）
  - `TolTool` → `±`（公差）
  - `LayoutTool` → `ic-window`（视图布局）
  - `QuickViewTool` → 白色主视图 + 上下左右四个投影块（快速布置六面视图）
  - `RetainedTool` → `ic-warning`（悬空/断链尺寸）

每个入口生成 16×16 和 24×24 两种 BMP：

- 16×16：`NoteTool.men` 菜单项图标
- 24×24：`TolTool.tbr` 工具条按钮图标

`icons-preview.png` 是五个入口的对应关系预览图。

重新生成：

```powershell
.\tools\make-icons.ps1
.\build.ps1 -CoreOnly
```

`build.ps1` 会把 `assets\icons` 中同名 BMP 覆盖到安装目录的 `application`，不会改动手工放在那里的模板和预设。