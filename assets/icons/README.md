# 插件图标

主图标和六个入口取自「文件归档 / 项目图标 / 图标2 / htnx-toolbox」（甲 · 蓝底白符，管理规范见 `项目图标\00-图标库管理规范.md`）：

- 源目录：`C:\Users\Administrator\Documents\SynologyDrive\图纸资料\文件归档\文件管理系统\项目图标\图标2\htnx-toolbox`（目录缺少 `png` 时脚本自动从同级的 `图标2-蓝底白符-icons.zip` 解压取图）
- 主图标：`png\{16,24,32,64,128,256}\htnx.png` + `app-icon.ico`
- 视觉规则：蓝色圆角板 + 白色剪影，与文件归档、HT工具箱的蓝底图标同族
- 语义对应：
  - `NoteTool` → `note`（注释卡片 + 加号）
  - `TolTool` → `tol`（尺寸线 + ±）
  - `LayoutTool` → `layout`（视图框 + 间距双向箭头）
  - `QuickViewTool` → `quick`（主视图居中 + 四向投影框）
  - `RetainedTool` → `check`（断开的尺寸线 + 警示牌）
  - `UpdateTool` → `update`（循环双箭头，与 HTSW 工具箱「检查更新」共用同一张源稿）

生成内容：

- `*-16.bmp` / `*-24.bmp` / `*-32.bmp` / `*-48.bmp` / `*-128.bmp`：32 位带 alpha 的 BMP（BITMAPV4HEADER + AlphaMask，圆角透明），从 256 px 高清源图按各尺寸缩小；`build.ps1` 复制为 `nx_*.sc/lc/2s/2l/8s.bmp`，菜单/工具条 BITMAP 写基础名由 NX 自动匹配尺寸
- `*.ico`：面板窗口/任务栏图标，含 16/24/32/48/64/128/256 七帧，系统按 DPI 自动选帧（`build.ps1` 复制为 `nx_*.ico`）
- `icons-preview.png`：安装包与开始菜单的图标对应关系预览
- `..\installer\app-icon.ico`：安装包/卸载入口图标，从图标库 `app-icon.ico` 同步

重新生成：

```powershell
.\tools\make-icons.ps1
.\build.ps1 -CoreOnly
```

`build.ps1` 会把 `assets\icons` 中同名 BMP/PNG 覆盖到安装目录的 `application`，不会改动手工放在那里的模板和预设。