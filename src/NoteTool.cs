//=====================================================================
//  HTNX工具箱 —— 注释助手（NoteTool）
//  作用：把常用的制式注释（技术要求、常用说明等）做成一个小面板，
//        选中条目 → 在图纸上点一下位置 → 注释直接贴上去。
//  适用：Siemens NX 12 及以上（NX Open .NET）
//  编译：运行同目录的 build.ps1（会自动找 NX 并生成 DLL 和菜单）
//  说明：全部注释文字放在 DLL 同目录的“注释模板.txt”里，随时可改。
//=====================================================================
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.Drawings;
using NXOpen.UF;

namespace NoteTool.Core
{
    /// <summary>
    /// 核心入口：由外层的小加载器（NoteTool.dll）反射调用。
    /// 本文件编译成 NoteTool.Core.dll，加载器用 File.ReadAllBytes + Assembly.Load 读它，
    /// 不锁文件，所以改完重编、再点一次菜单就是新版，不用重启 NX。
    /// </summary>
    public static class CoreEntry
    {
        public static Form CreateForm(string baseDir)
        {
            TemplateStore.BaseDirOverride = baseDir;
            return new NoteForm();
        }
    }

    /// <summary>加载安装目录 application 里的面板窗口图标（32 px PNG，来自图标库）。</summary>
    public static class PluginIcon
    {
        private static readonly Dictionary<string, Icon> Cache = new Dictionary<string, Icon>();

        public static Icon Load(string baseDir, string name)
        {
            try
            {
                string dir = baseDir;
                if (string.IsNullOrEmpty(dir))
                {
                    try { dir = Path.GetDirectoryName(typeof(PluginIcon).Assembly.Location); }
                    catch { }
                }
                if (string.IsNullOrEmpty(dir)) dir = AppDomain.CurrentDomain.BaseDirectory;
                string path = Path.Combine(dir, name + ".png");
                if (!File.Exists(path)) return null;
                lock (Cache)
                {
                    Icon icon;
                    if (Cache.TryGetValue(path, out icon)) return icon;
                    using (Bitmap bmp = new Bitmap(path))
                    {
                        IntPtr hIcon = bmp.GetHicon();
                        icon = Icon.FromHandle(hIcon);
                    }
                    Cache[path] = icon;
                    return icon;
                }
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// 一条注释：Text 是完整的多行文字。
    /// </summary>
    public class NoteItem
    {
        public string Text = "";

        /// <summary>列表里显示的第一行（过长截断）</summary>
        public string Caption
        {
            get
            {
                string first = (Text == null ? "" : Text).Trim();
                int i = first.IndexOfAny(new char[] { '\r', '\n' });
                if (i >= 0)
                {
                    first = first.Substring(0, i);
                }
                if (first.Length > 38)
                {
                    first = first.Substring(0, 38) + "…";
                }
                return first;
            }
        }
    }

    /// <summary>
    /// 一个类别（模板文件里一个 [xxx] 段落）。
    /// </summary>
    public class NoteCategory
    {
        public string Name = "";
        public List<NoteItem> Items = new List<NoteItem>();
    }

    /// <summary>
    /// 模板文件的读取与解析。
    /// 格式：
    ///   # 开头        说明行，忽略
    ///   [类别名]      新建一个类别
    ///   ---           分隔同一类别里的每一条注释
    ///   其余文字      当前注释的内容（可多行）
    /// </summary>
    public static class TemplateStore
    {
        /// <summary>热加载时由外层加载器传入的真实安装目录（字节加载的 DLL 没有 CodeBase）</summary>
        public static string BaseDirOverride = "";

        /// <summary>默认模板：和 DLL 放在同一目录</summary>
        public static string GetDefaultPath()
        {
            if (!string.IsNullOrEmpty(BaseDirOverride))
            {
                return Path.Combine(BaseDirOverride, "注释模板.txt");
            }

            string dir = "";
            try
            {
                System.Reflection.Assembly asm = System.Reflection.Assembly.GetExecutingAssembly();

                // NX 有可能把 DLL 影子复制到临时目录再加载，
                // 这时 Location 指向临时副本，要用 CodeBase 找回真正存放 DLL 的目录。
                try
                {
                    string codeBase = asm.CodeBase;
                    if (!string.IsNullOrEmpty(codeBase))
                    {
                        string local = new Uri(codeBase).LocalPath;
                        if (File.Exists(local))
                        {
                            dir = Path.GetDirectoryName(local);
                        }
                    }
                }
                catch
                {
                }

                if (string.IsNullOrEmpty(dir))
                {
                    dir = Path.GetDirectoryName(asm.Location);
                }
            }
            catch
            {
            }
            if (string.IsNullOrEmpty(dir))
            {
                dir = Environment.CurrentDirectory;
            }
            return Path.Combine(dir, "注释模板.txt");
        }

        /// <summary>读取模板；文件不存在就先写一份默认模板出来</summary>
        public static List<NoteCategory> LoadOrCreate(string path)
        {
            if (!File.Exists(path))
            {
                try
                {
                    File.WriteAllText(path, DefaultContent, new UTF8Encoding(true));
                }
                catch
                {
                    // 目录不可写就只读内存里的默认内容
                }
            }

            string content;
            if (File.Exists(path))
            {
                content = ReadTextSmart(path);
            }
            else
            {
                content = DefaultContent;
            }
            return Parse(content);
        }

        /// <summary>兼容 UTF-8（带/不带 BOM）和 ANSI(GBK) 三种存法</summary>
        public static string ReadTextSmart(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 &&
                bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }
            try
            {
                UTF8Encoding strict = new UTF8Encoding(false, true);
                return strict.GetString(bytes);
            }
            catch
            {
                return Encoding.GetEncoding(936).GetString(bytes);
            }
        }

        public static List<NoteCategory> Parse(string content)
        {
            List<NoteCategory> result = new List<NoteCategory>();
            NoteCategory current = null;
            StringBuilder buffer = new StringBuilder();

            string[] lines = (content == null ? "" : content)
                .Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                string trim = raw.Trim();

                if (trim.Length == 0) continue;          // 空行不参与，避免把一条注释切碎
                if (trim.StartsWith("#")) continue;      // 说明行

                if (trim.StartsWith("[") && trim.EndsWith("]") && trim.Length > 2)
                {
                    Flush(result, current, buffer);
                    current = new NoteCategory();
                    current.Name = trim.Substring(1, trim.Length - 2).Trim();
                    if (current.Name.Length == 0)
                    {
                        current.Name = "类别" + (result.Count + 1);
                    }
                    result.Add(current);
                    continue;
                }

                if (trim == "---")
                {
                    Flush(result, current, buffer);
                    continue;
                }

                if (current == null)
                {
                    current = new NoteCategory();
                    current.Name = "默认";
                    result.Add(current);
                }
                buffer.AppendLine(raw.TrimEnd());
            }

            Flush(result, current, buffer);
            return result;
        }

        private static void Flush(List<NoteCategory> list, NoteCategory current, StringBuilder buffer)
        {
            if (buffer.Length == 0) return;
            string text = buffer.ToString().TrimEnd('\r', '\n', ' ', '\t');
            buffer.Length = 0;
            if (text.Length == 0 || current == null) return;

            NoteItem item = new NoteItem();
            item.Text = text;
            current.Items.Add(item);
        }

        /// <summary>首次使用时自动生成的示例模板</summary>
        public const string DefaultContent = @"# HTNX工具箱 —— 注释模板
# 写法说明：
#   1) # 开头的行是说明，不会显示；
#   2) [方括号] 里的文字是一个类别；
#   3) 同一类别内，用单独一行 --- 分隔每一条注释；
#   4) 一条注释可以写多行，直接在下面换行即可，中间不要空行；
#   5) 花括号标记会在插入时自动替换成当前信息（取不到值时保留原样）：
#        {文件名}  当前部件文件名（不含 .prt）
#        {全路径}  当前部件完整路径
#        {模型名}  主模型部件名（主模型图纸里就是被引用的模型）
#        {图纸}    当前图纸页名称
#        {视图}    当前绑定的视图名（如 Isometric@1）
#        {日期}    yyyy-MM-dd
#        {时间}    HH:mm
# 绑定了视图后，{文件名}/{模型名} 取该视图对应的零件。
# 改完保存，在面板点“重新加载”即可生效。

[技术要求-零件]
1. 未注尺寸公差按 GB/T 1804-m 执行。
2. 未注几何公差按 GB/T 1184-K 执行。
3. 未注圆角 R2，未注倒角 C0.5。
4. 去除毛刺、飞边，锐边倒钝，不允许有磕碰、划伤。
---
1. 未注尺寸公差按 GB/T 1804-c 执行。
2. 未注圆角 R1。
3. 铸件不允许有裂纹、气孔、砂眼等缺陷。
---
[技术要求-装配]
1. 装配前各零件应清洗干净，不得有铁屑、油污。
2. 滚动轴承装配后应转动灵活，无卡滞、异响。
3. 紧固件按对角顺序均匀拧紧。
---
[文件名相关]
零件名称：{文件名}
---
图号：{文件名}
材料：45 钢
---
本图适用于 {模型名} 部件。
---
图纸：{图纸}　　日期：{日期}
---
[按视图注释]
{视图} 视图零件：{文件名}
---
视图：{视图}　零件：{文件名}　日期：{日期}
---
[常用单句]
材料：45 钢，调质处理 HB220～250。
---
材料：Q235-A，表面喷塑处理，颜色 RAL7035。
---
表面处理：镀锌钝化，膜厚 8～12 μm。
---
其余表面粗糙度 Ra3.2。
---
[图面说明]
本图尺寸单位为毫米。
---
未注公差按 GB/T 1804-m。
";
    }

    /// <summary>
    /// 一个图纸视图对应的零件信息：绑定了视图以后，注释内容按这个视图的零件来写。
    /// 取不到零件时各字段留空，占位符就退回按当前工作部件处理。
    /// </summary>
    public class ViewPartInfo
    {
        public string ViewName = "";
        public string PartFile = "";
        public string FullPath = "";
        public string ComponentName = "";

        public bool IsBound
        {
            get { return !string.IsNullOrEmpty(ViewName); }
        }

        public string Describe()
        {
            if (!IsBound) return "未绑定视图（按当前部件）";
            string s = ViewName;
            if (!string.IsNullOrEmpty(PartFile)) s += "　→　" + PartFile;
            return s;
        }
    }

    /// <summary>装配里的一个零件条目，给“选零件”对话框用</summary>
    public class PartChoice
    {
        public string PartFile = "";
        public string FullPath = "";
        public string ComponentName = "";

        public override string ToString()
        {
            string s = PartFile;
            if (!string.IsNullOrEmpty(ComponentName) && ComponentName != PartFile)
            {
                s += "　（组件 " + ComponentName + "）";
            }
            return s;
        }
    }

    /// <summary>
    /// 注释里的占位符替换：插入时把 {文件名} 这类标记换成当前部件（或所选视图）的信息。
    ///   {文件名}   部件文件名（不含 .prt）；绑定了视图时取该视图的零件
    ///   {全路径}   部件完整路径
    ///   {模型名}   主模型部件名（主模型图纸里就是被引用的那个模型）
    ///   {图纸}     当前图纸页名称
    ///   {视图}     绑定的视图名（如 Isometric@1）
    ///   {日期}     2026-12-08
    ///   {时间}     14:30
    /// 取不到值（比如没打开部件）时保留原标记，方便一眼看出来。
    /// </summary>
    public static class Placeholders
    {
        public static string Apply(string text)
        {
            return Apply(text, null);
        }

        /// <summary>view 不为空且取到了零件时，{文件名}/{模型名} 用该视图的零件</summary>
        public static string Apply(string text, ViewPartInfo view)
        {
            if (string.IsNullOrEmpty(text)) return text;

            try
            {
                Part work = NxHelper.WorkPart;

                string fileName = work == null ? "" : SafeLeaf(work);
                string fullPath = work == null || work.FullPath == null ? "" : work.FullPath;
                string model = ModelName(work, fileName);

                if (view != null && !string.IsNullOrEmpty(view.PartFile))
                {
                    fileName = view.PartFile;
                    model = view.PartFile;
                    if (!string.IsNullOrEmpty(view.FullPath))
                    {
                        fullPath = view.FullPath;
                    }
                }

                string sheet = SheetName(work);
                string viewName = view == null ? "" : view.ViewName;

                text = Replace(text, "{文件名}", fileName);
                text = Replace(text, "{全路径}", fullPath);
                text = Replace(text, "{模型名}", model);
                text = Replace(text, "{图纸}", sheet);
                text = Replace(text, "{视图}", viewName);
                text = Replace(text, "{数量}", Quantity(work, fileName));
                text = text.Replace("{日期}", DateTime.Now.ToString("yyyy-MM-dd"));
                text = text.Replace("{时间}", DateTime.Now.ToString("HH:mm"));
            }
            catch
            {
                // 取名字出问题就原样返回，不能让插入失败
            }
            return text;
        }

        private static string Replace(string text, string token, string value)
        {
            if (string.IsNullOrEmpty(value)) return text;
            return text.Replace(token, value);
        }

        /// <summary>
        /// {数量}：这个零件在图纸引用的装配里用了几件。
        /// 取不到（没装配、或零件不在装配树里）就保留原标记，方便一眼看出来。
        /// </summary>
        private static string Quantity(Part work, string partFile)
        {
            if (string.IsNullOrEmpty(partFile)) return "";

            int count = NxHelper.CountInAssembly(partFile);
            if (count > 0) return count.ToString();

            // 单件本体图纸：图纸就画在零件里，本身算 1 件
            if (work != null && SafeLeaf(work) == partFile) return "1";

            return "";
        }

        private static string SafeLeaf(Part work)
        {
            string leaf = "";
            try
            {
                leaf = work.Leaf;
            }
            catch
            {
            }
            if (string.IsNullOrEmpty(leaf))
            {
                try
                {
                    leaf = Path.GetFileNameWithoutExtension(work.FullPath);
                }
                catch
                {
                }
            }
            return leaf;
        }

        private static string ModelName(Part work, string fileName)
        {
            if (work == null) return "";
            try
            {
                // 主模型图纸是“1 件装配”，根组件下挂的就是被引用的模型
                if (work.ComponentAssembly != null && work.ComponentAssembly.RootComponent != null)
                {
                    NXOpen.Assemblies.Component[] children =
                        work.ComponentAssembly.RootComponent.GetChildren();
                    if (children != null && children.Length > 0)
                    {
                        string name = children[0].DisplayName;
                        if (!string.IsNullOrEmpty(name))
                        {
                            return Path.GetFileNameWithoutExtension(name);
                        }
                    }
                }
            }
            catch
            {
            }
            return fileName;
        }

        public static string SheetName(Part work)
        {
            if (work == null) return "";
            try
            {
                object sheet = work.DrawingSheets.CurrentDrawingSheet;
                if (sheet == null) return "";
                PropertyInfo p = sheet.GetType().GetProperty("Name");
                if (p != null) return Convert.ToString(p.GetValue(sheet, null));
            }
            catch
            {
            }
            return "";
        }
    }

    /// <summary>
    /// 和 NX 打交道的部分：判断图纸、取点、建注释。
    /// 注释创建做了双通道（新版 CreateNote / 老版 NoteBuilder），
    /// 这样同一份源码在 NX 12 和 NX 1847 以后的版本上都能跑。
    /// </summary>
    public static class NxHelper
    {
        public static Part WorkPart
        {
            get { return Session.GetSession().Parts.Work; }
        }

        /// <summary>当前工作部件里有没有图纸页</summary>
        public static bool HasDrawingSheet()
        {
            try
            {
                Part work = WorkPart;
                return work != null && work.DrawingSheets.CurrentDrawingSheet != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>让用户在屏幕上点一个位置（同时带回点到的是哪个视图）</summary>
        public static bool PickPoint(out Point3d point, out NXOpen.View view)
        {
            point = new Point3d(0.0, 0.0, 0.0);
            view = null;
            try
            {
                Selection selection = UI.GetUI().SelectionManager;
                NXOpen.View hitView = null;
                Point3d pos = new Point3d(0.0, 0.0, 0.0);
                Selection.DialogResponse resp =
                    selection.SelectScreenPosition("请在图纸上点选注释位置", out hitView, out pos);
                if (resp != Selection.DialogResponse.Ok &&
                    resp != Selection.DialogResponse.Pick)
                {
                    return false;
                }
                point = pos;
                view = hitView;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PickPoint(out Point3d point)
        {
            NXOpen.View view;
            return PickPoint(out point, out view);
        }

        /// <summary>用户在图纸里先选中了视图时，直接取过来（没选就返回 null）</summary>
        public static DraftingView GetSelectedView()
        {
            List<DraftingView> views = GetSelectedViews();
            return views.Count > 0 ? views[0] : null;
        }

        /// <summary>
        /// 取当前选中的所有视图，按选择顺序去重；批量写入时每个视图各放一条。
        /// 选中的尺寸/曲线等非视图对象会被忽略。
        /// </summary>
        public static List<DraftingView> GetSelectedViews()
        {
            List<DraftingView> views = new List<DraftingView>();
            try
            {
                Selection manager = UI.GetUI().SelectionManager;
                int count = manager.GetNumSelectedObjects();
                for (int i = 0; i < count; i++)
                {
                    TaggedObject tagged = manager.GetSelectedTaggedObject(i);
                    DraftingView dv = tagged as DraftingView;
                    if (dv == null) continue;

                    bool exists = false;
                    for (int j = 0; j < views.Count; j++)
                    {
                        if (views[j].Tag == dv.Tag)
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (!exists) views.Add(dv);
                }
            }
            catch
            {
            }
            return views;
        }

        /// <summary>弹选择框，只允许挑视图</summary>
        public static DraftingView SelectView()
        {
            try
            {
                Selection manager = UI.GetUI().SelectionManager;

                Selection.MaskTriple mask = new Selection.MaskTriple();
                mask.Type = UFConstants.UF_view_type;
                mask.Subtype = 0;              // 0 = 不限子类型
                mask.SolidBodySubtype = 0;

                TaggedObject picked = null;
                Point3d cursor = new Point3d(0.0, 0.0, 0.0);
                Selection.Response resp = manager.SelectTaggedObject(
                    "请选择一个视图（点视图边框或视图内任意位置）",
                    "选择视图",
                    Selection.SelectionScope.UseDefault,
                    Selection.SelectionAction.ClearAndEnableSpecific,
                    false,
                    false,
                    new Selection.MaskTriple[] { mask },
                    out picked,
                    out cursor);

                if (resp != Selection.Response.Ok &&
                    resp != Selection.Response.ObjectSelected &&
                    resp != Selection.Response.ObjectSelectedByName)
                {
                    return null;
                }
                return picked as DraftingView;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>把一个视图换算成“它对应的零件”（成员视图取被引用的部件）</summary>
        public static ViewPartInfo ResolveView(NXOpen.View view)
        {
            DraftingView dv = view as DraftingView;
            if (dv == null) return null;

            ViewPartInfo info = new ViewPartInfo();
            try { info.ViewName = dv.Name; } catch { }

            BasePart drawingPart = null;
            try { drawingPart = dv.OwningPart; } catch { }

            Component comp = null;
            BasePart part = null;
            try { comp = dv.OwningComponent; } catch { }
            try { part = dv.OwningPart; } catch { }

            // 成员视图的归属有时挂在“原型视图”上：原型所在的部件就是被引用的零件
            if (comp == null)
            {
                try
                {
                    NXObject proto = dv.Prototype as NXObject;
                    if (proto != null)
                    {
                        comp = proto.OwningComponent;
                        BasePart protoPart = null;
                        try { protoPart = proto.OwningPart; } catch { }
                        if (protoPart != null && !SamePart(protoPart, drawingPart))
                        {
                            part = protoPart;
                        }
                    }
                }
                catch
                {
                }
            }

            // 还停在图纸部件上：扫一眼视图里显示的对象，看它们归哪个组件（GUI 里才拿得到内容）
            if (comp == null && (part == null || SamePart(part, drawingPart)))
            {
                Component byObject = null;
                BasePart objectPart = null;
                ScanVisibleObjects(dv, drawingPart, out byObject, out objectPart);
                if (byObject != null) comp = byObject;
                else if (objectPart != null) part = objectPart;
            }

            if (comp != null)
            {
                try { info.ComponentName = comp.DisplayName; } catch { }

                BasePart componentPart = null;
                try { componentPart = comp.Prototype as BasePart; } catch { }
                if (componentPart != null)
                {
                    info.PartFile = LeafOf(componentPart);
                    try { info.FullPath = componentPart.FullPath; } catch { }
                }
                if (string.IsNullOrEmpty(info.PartFile) && !string.IsNullOrEmpty(info.ComponentName))
                {
                    info.PartFile = Path.GetFileNameWithoutExtension(info.ComponentName);
                }
            }

            if (string.IsNullOrEmpty(info.PartFile) && part != null)
            {
                info.PartFile = LeafOf(part);
                try { info.FullPath = part.FullPath; } catch { }
            }

            return info;
        }

        private static bool SamePart(BasePart a, BasePart b)
        {
            if (a == null || b == null) return false;
            try { return a.Tag == b.Tag; }
            catch { return false; }
        }

        /// <summary>
        /// 扫视图里显示的对象，看这些对象归哪个组件。
        /// 实测（NX 2306 主模型装配图纸）：视图本身的 OwningComponent 是空的，
        /// 但视图里显示出来的 Body 带着 OwningComponent，指向它所属的零件。
        /// 注意要跳过“图纸自己那个组件”，不然第一下就返回图纸名。
        /// </summary>
        private static void ScanVisibleObjects(DraftingView dv, BasePart drawingPart,
                                               out Component comp, out BasePart part)
        {
            comp = null;
            part = null;
            try
            {
                object[] objects = dv.AskVisibleObjects();
                if (objects == null || objects.Length == 0) return;

                Dictionary<int, int> counts = new Dictionary<int, int>();
                Dictionary<int, Component> compByTag = new Dictionary<int, Component>();
                Dictionary<int, BasePart> partByTag = new Dictionary<int, BasePart>();

                int limit = Math.Min(objects.Length, 400);
                for (int i = 0; i < limit; i++)
                {
                    NXObject obj = objects[i] as NXObject;
                    if (obj == null) continue;

                    Component owner = null;
                    try { owner = obj.OwningComponent; } catch { }

                    if (owner != null)
                    {
                        BasePart ownerProto = null;
                        try { ownerProto = owner.Prototype as BasePart; } catch { }
                        if (SamePart(ownerProto, drawingPart)) continue;   // 图纸自己的组件，跳过

                        int tag = 0;
                        try { tag = (int)owner.Tag; } catch { }
                        if (!counts.ContainsKey(tag))
                        {
                            counts[tag] = 0;
                            compByTag[tag] = owner;
                        }
                        counts[tag]++;
                        continue;
                    }

                    BasePart ownerPart = null;
                    try { ownerPart = obj.OwningPart; } catch { }
                    if (ownerPart != null && !SamePart(ownerPart, drawingPart))
                    {
                        int tag = 0;
                        try { tag = (int)ownerPart.Tag; } catch { }
                        if (!counts.ContainsKey(tag))
                        {
                            counts[tag] = 0;
                            partByTag[tag] = ownerPart;
                        }
                        counts[tag]++;
                    }
                }

                int bestTag = -1;
                int bestCount = 0;
                foreach (KeyValuePair<int, int> kv in counts)
                {
                    if (kv.Value > bestCount)
                    {
                        bestCount = kv.Value;
                        bestTag = kv.Key;
                    }
                }

                if (bestTag >= 0)
                {
                    if (compByTag.ContainsKey(bestTag)) comp = compByTag[bestTag];
                    else if (partByTag.ContainsKey(bestTag)) part = partByTag[bestTag];
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// 装配图纸里，视图归属没挂到零件上时（取到的是图纸部件名），
        /// 让用户在视图里点一下目标零件的线条，从被点的对象反查它属于哪个零件。
        /// </summary>
        public static ViewPartInfo PickObjectPart()
        {
            try
            {
                Selection manager = UI.GetUI().SelectionManager;

                TaggedObject picked = null;
                Point3d cursor = new Point3d(0.0, 0.0, 0.0);

                // 放开曲线/边/面，不然制图环境里默认过滤会把视图里的线条挡掉
                Selection.MaskTriple maskSolid = new Selection.MaskTriple();
                maskSolid.Type = UFConstants.UF_solid_type;
                maskSolid.Subtype = 0;
                maskSolid.SolidBodySubtype = 0;

                Selection.MaskTriple maskLine = new Selection.MaskTriple();
                maskLine.Type = UFConstants.UF_line_type;
                maskLine.Subtype = 0;
                maskLine.SolidBodySubtype = 0;

                Selection.MaskTriple maskConic = new Selection.MaskTriple();
                maskConic.Type = UFConstants.UF_conic_type;
                maskConic.Subtype = 0;
                maskConic.SolidBodySubtype = 0;

                Selection.MaskTriple maskSpline = new Selection.MaskTriple();
                maskSpline.Type = UFConstants.UF_spline_type;
                maskSpline.Subtype = 0;
                maskSpline.SolidBodySubtype = 0;

                Selection.Response resp = manager.SelectTaggedObject(
                    "请在视图里点一下该零件的实体（面或边）",
                    "取零件名",
                    Selection.SelectionScope.AnyInAssembly,
                    Selection.SelectionAction.ClearAndEnableSpecific,
                    false,
                    false,
                    new Selection.MaskTriple[] { maskSolid, maskLine, maskConic, maskSpline },
                    out picked,
                    out cursor);

                if (resp != Selection.Response.Ok &&
                    resp != Selection.Response.ObjectSelected &&
                    resp != Selection.Response.ObjectSelectedByName)
                {
                    return null;
                }

                NXObject obj = picked as NXObject;
                if (obj == null) return null;

                ViewPartInfo info = new ViewPartInfo();

                Component comp = null;
                try { comp = obj.OwningComponent; } catch { }

                if (comp != null)
                {
                    try { info.ComponentName = comp.DisplayName; } catch { }

                    BasePart componentPart = null;
                    try { componentPart = comp.Prototype as BasePart; } catch { }
                    if (componentPart != null)
                    {
                        info.PartFile = LeafOf(componentPart);
                        try { info.FullPath = componentPart.FullPath; } catch { }
                    }
                    if (string.IsNullOrEmpty(info.PartFile) && !string.IsNullOrEmpty(info.ComponentName))
                    {
                        info.PartFile = Path.GetFileNameWithoutExtension(info.ComponentName);
                    }
                    return info;
                }

                BasePart op = null;
                try { op = obj.OwningPart; } catch { }
                BasePart work = WorkPart;
                if (op != null && work != null && !SamePart(op, work))
                {
                    info.PartFile = LeafOf(op);
                    try { info.FullPath = op.FullPath; } catch { }
                    return info;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 列出本图纸引用的装配里的所有零件（含子装配下的），给“选零件”对话框用。
        /// 主模型图纸里，图纸部件下面挂着被引用的装配，零件在这一层下面。
        /// </summary>
        public static List<PartChoice> ListAssemblyParts()
        {
            List<PartChoice> list = new List<PartChoice>();
            try
            {
                Part work = WorkPart;
                if (work == null) return list;

                Component root = work.ComponentAssembly.RootComponent;
                if (root == null) return list;

                // 整装配视图的归属就是被引用的那个装配本身，先把它放进去
                BasePart rootPart = null;
                try { rootPart = root.Prototype as BasePart; } catch { }
                if (rootPart != null && !SamePart(rootPart, (BasePart)work))
                {
                    PartChoice top = new PartChoice();
                    top.PartFile = LeafOf(rootPart);
                    try { top.FullPath = rootPart.FullPath; } catch { }
                    try { top.ComponentName = root.DisplayName; } catch { }
                    if (!string.IsNullOrEmpty(top.PartFile)) list.Add(top);
                }

                CollectComponents(root, 0, list);
            }
            catch
            {
            }

            // 兜底：装配树取不到时，把当前会话里已加载的其它部件列出来
            try
            {
                if (list.Count == 0)
                {
                    Part work = WorkPart;
                    Session session = Session.GetSession();
                    foreach (Part p in session.Parts)
                    {
                        if (p == null) continue;
                        if (work != null && SamePart(p, (BasePart)work)) continue;

                        string leaf = LeafOf(p);
                        if (string.IsNullOrEmpty(leaf)) continue;

                        PartChoice item = new PartChoice();
                        item.PartFile = leaf;
                        try { item.FullPath = p.FullPath; } catch { }
                        list.Add(item);
                    }
                }
            }
            catch
            {
            }

            list.Sort(delegate(PartChoice a, PartChoice b)
            {
                return string.Compare(a.PartFile, b.PartFile, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private static void CollectComponents(Component parent, int depth, List<PartChoice> list)
        {
            if (depth > 6 || list.Count > 400) return;

            Component[] children = null;
            try { children = parent.GetChildren(); } catch { }
            if (children == null) return;

            foreach (Component child in children)
            {
                try
                {
                    string leaf = "";
                    string full = "";

                    BasePart proto = null;
                    try { proto = child.Prototype as BasePart; } catch { }
                    if (proto != null)
                    {
                        leaf = LeafOf(proto);
                        try { full = proto.FullPath; } catch { }
                    }
                    if (string.IsNullOrEmpty(leaf))
                    {
                        try { leaf = Path.GetFileNameWithoutExtension(child.DisplayName); } catch { }
                    }
                    if (string.IsNullOrEmpty(leaf)) continue;

                    bool exists = false;
                    foreach (PartChoice x in list)
                    {
                        if (x.PartFile == leaf) { exists = true; break; }
                    }
                    if (!exists)
                    {
                        PartChoice item = new PartChoice();
                        item.PartFile = leaf;
                        item.FullPath = full;
                        try { item.ComponentName = child.DisplayName; } catch { }
                        list.Add(item);
                    }

                    CollectComponents(child, depth + 1, list);
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// 数一数某个零件在本图纸引用的装配里用了几件（含子装配里的，按实例个数算）。
        /// 主模型图纸的根组件下面既挂着整台装配、又直接挂着十几个零件，
        /// 直接数根组件会把同一件算两遍（1+1=2）。所以先找出“整台装配”那一个组件，
        /// 只在它下面数，数不到再退回根组件。
        /// </summary>
        public static int CountInAssembly(string partFile)
        {
            if (string.IsNullOrEmpty(partFile)) return 0;

            try
            {
                Part work = WorkPart;
                if (work == null) return 0;

                Component root = work.ComponentAssembly.RootComponent;
                if (root == null) return 0;

                Component assemblyComp = FindAssemblyComponent(root);
                if (assemblyComp != null)
                {
                    int inAsm = CountUnder(assemblyComp, partFile, 0);
                    if (inAsm > 0) return inAsm;
                }

                return CountUnder(root, partFile, 0);
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// 在根组件下面挑出“整台装配”那个组件：子件最多的那个；
        /// 都没有子件就返回 null（说明图纸直接挂散件，或本件本身就是装配）。
        /// </summary>
        private static Component FindAssemblyComponent(Component root)
        {
            Component best = null;
            int bestCount = 0;

            Component[] top = null;
            try { top = root.GetChildren(); } catch { }
            if (top == null) return null;

            foreach (Component c in top)
            {
                int n = 0;
                try { n = c.GetChildren().Length; } catch { }
                if (n > bestCount)
                {
                    bestCount = n;
                    best = c;
                }
            }
            return bestCount > 1 ? best : null;
        }

        private static int CountUnder(Component parent, string partFile, int depth)
        {
            if (depth > 8) return 0;

            Component[] children = null;
            try { children = parent.GetChildren(); } catch { }
            if (children == null) return 0;

            int count = 0;
            foreach (Component child in children)
            {
                try
                {
                    BasePart proto = null;
                    try { proto = child.Prototype as BasePart; } catch { }
                    string leaf = LeafOf(proto);
                    if (string.IsNullOrEmpty(leaf))
                    {
                        try { leaf = Path.GetFileNameWithoutExtension(child.DisplayName); } catch { }
                    }

                    if (leaf == partFile) count++;
                    count += CountUnder(child, partFile, depth + 1);
                }
                catch
                {
                }
            }
            return count;
        }

        /// <summary>
        /// 判断这个视图是不是“该问一句”的情况：
        /// 解析结果等于图纸自身、而且图纸是装配 → 说明没取到成员零件，值得让用户点一下。
        /// </summary>
        public static bool ViewNeedsComponentPick(DraftingView view, ViewPartInfo info)
        {
            try
            {
                if (info == null) return false;
                if (string.IsNullOrEmpty(info.PartFile)) return true;

                Part work = WorkPart;
                if (work == null) return false;

                BasePart drawingPart = null;
                try { drawingPart = view.OwningPart; } catch { }
                BasePart drawingBase = drawingPart != null ? drawingPart : (BasePart)work;
                string drawingLeaf = LeafOf(drawingBase);
                if (info.PartFile != drawingLeaf) return false;

                Component root = work.ComponentAssembly.RootComponent;
                return root != null && root.GetChildren().Length > 0;
            }
            catch
            {
                return false;
            }
        }

        private static string LeafOf(BasePart part)
        {
            if (part == null) return "";
            string leaf = "";
            try { leaf = part.Leaf; } catch { }
            if (string.IsNullOrEmpty(leaf))
            {
                try { leaf = Path.GetFileNameWithoutExtension(part.FullPath); } catch { }
            }
            return leaf;
        }

        /// <summary>算一个“视图正下方”的落点（图纸坐标，已经收回图幅内）</summary>
        public static Point3d PointBelowView(DraftingView view)
        {
            return PointBelowView(view, new string[] { "" });
        }

        /// <summary>旧接口：等价于“落点中下、原点中上”</summary>
        public static Point3d PointBelowView(DraftingView view, string[] lines)
        {
            return PointAtViewAnchor(view, lines, 7, 1);
        }

        /// <summary>九点锚位名称：0 左上、1 中上……8 右下（按行排）</summary>
        public static readonly string[] AnchorNames = new string[]
        {
            "左上", "中上", "右上",
            "左中", "居中", "右中",
            "左下", "中下", "右下"
        };

        /// <summary>
        /// 把“注释框体上的锚点”换算成 NX 的注释原点。
        /// 实测 NX 的 AnnotationOrigin 是文字框的【中心】：锚点取中上时，
        /// 原点在锚点正下方半个文字高处；不是左下角。
        /// </summary>
        public static Point3d NoteOriginFromAnchor(Point3d anchor, string[] lines, int noteAnchor)
        {
            int lineCount = lines == null ? 1 : lines.Length;
            if (lineCount < 1) lineCount = 1;
            if (noteAnchor < 0 || noteAnchor > 8) noteAnchor = 1;

            // 没有注释对象时只能估：文字宽度按字符估，行高按 5.2mm 估。
            // 真正的精确对齐走 CreateNoteAtAnchor：建一条临时注释，用 UF 的真实文本框尺寸再摆一次。
            double width = EstimateTextWidth(lines);
            double height = lineCount * 5.2;

            return NoteOriginFromSize(anchor, width, height, noteAnchor);
        }

        /// <summary>
        /// 按注释框体的真实宽高，把“框体锚点”换算成 NX 的注释原点。
        /// 实测 NX 的 AnnotationOrigin 是文字框的【中心】，不是左下角：
        /// 例如原点 100,100、文本框左上角 63.2,108.6、宽 73.55、高 17.24，
        /// 中心正好是 100,100。所以这里按中心反算，九点才能真的对齐。
        /// </summary>
        public static Point3d NoteOriginFromSize(Point3d anchor, double width, double height, int noteAnchor)
        {
            if (noteAnchor < 0 || noteAnchor > 8) noteAnchor = 1;

            double fx = (noteAnchor % 3) / 2.0;   // 0 左、0.5 中、1 右
            double fy = (noteAnchor / 3) / 2.0;   // 0 上、0.5 中、1 下

            double x = anchor.X + (0.5 - fx) * width;
            double y = anchor.Y + (fy - 0.5) * height;
            return new Point3d(x, y, 0.0);
        }

        /// <summary>读 NX 注释的真实文本框（图纸毫米，左上角 + 宽高换算）</summary>
        public static bool TryGetNoteBox(NXOpen.Annotations.Note note, out double left, out double bottom,
                                         out double right, out double top)
        {
            left = bottom = right = top = 0.0;
            if (note == null) return false;

            try
            {
                double[] upperLeft = new double[3];
                double len = 0.0;
                double h = 0.0;
                UFSession.GetUFSession().Drf.AskAnnotationTextBox(note.Tag, upperLeft, out len, out h);
                if (len <= 0.0001 || h <= 0.0001) return false;

                left = upperLeft[0];
                top = upperLeft[1];
                right = left + len;
                bottom = top - h;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>读 NX 注释的真实文本框尺寸（图纸毫米）</summary>
        public static bool TryGetNoteSize(NXOpen.Annotations.Note note, out double width, out double height)
        {
            width = 0.0;
            height = 0.0;

            double left, bottom, right, top;
            if (!TryGetNoteBox(note, out left, out bottom, out right, out top)) return false;

            width = right - left;
            height = top - bottom;
            return true;
        }

        /// <summary>
        /// 先按锚点放一条临时注释，量出真实文本框宽高，再按九点精确摆到最终位置。
        /// 这样不同字数的模板、不同字高的图纸都能自适应，不靠猜字宽。
        /// </summary>
        public static NXOpen.Annotations.Note CreateNoteAtAnchor(string[] lines, Point3d anchor, int noteAnchor)
        {
            Point3d tempOrigin = KeepInsideSheet(anchor);
            NXOpen.Annotations.Note temp = CreateNote(lines, tempOrigin);

            double width, height;
            if (!TryGetNoteSize(temp, out width, out height))
            {
                return temp;   // 量不到就保留临时这条，至少不丢注释
            }

            Point3d exact = NoteOriginFromSize(anchor, width, height, noteAnchor);
            exact = KeepNoteInsideSheet(exact, width, height);

            DeleteNoteQuietly(temp);
            return CreateNote(lines, exact);
        }

        /// <summary>按注释真实宽高把中心点收回图幅内，避免文字压出图框</summary>
        private static Point3d KeepNoteInsideSheet(Point3d center, double width, double height)
        {
            try
            {
                Part work = WorkPart;
                if (work == null) return center;

                NXOpen.Drawings.DrawingSheet sheet = work.DrawingSheets.CurrentDrawingSheet;
                if (sheet == null) return center;

                double length = sheet.Length;
                double sheetHeight = sheet.Height;
                if (length <= 1.0 || sheetHeight <= 1.0) return center;

                double margin = 10.0;
                double x = center.X;
                double y = center.Y;

                double minX = margin + width / 2.0;
                double maxX = length - margin - width / 2.0;
                double minY = margin + height / 2.0;
                double maxY = sheetHeight - margin - height / 2.0;

                if (maxX >= minX) x = Math.Min(Math.Max(x, minX), maxX);
                if (maxY >= minY) y = Math.Min(Math.Max(y, minY), maxY);

                return new Point3d(x, y, center.Z);
            }
            catch
            {
                return center;
            }
        }

        /// <summary>删注释：先确认对象还在、清掉选择，再删；任何异常都不往外抛</summary>
        public static void DeleteNoteQuietly(NXOpen.Annotations.Note note)
        {
            if (note == null) return;

            try
            {
                NXOpen.TaggedObject alive = null;
                try { alive = NXOpen.Utilities.NXObjectManager.Get(note.Tag); } catch { }
                if (alive == null) return;

                try { UI.GetUI().SelectionManager.ClearGlobalSelectionList(); } catch { }
                UFSession.GetUFSession().Obj.DeleteObject(note.Tag);
            }
            catch
            {
            }
        }

        /// <summary>清掉临时框体/标记：刷新显示即可，NX 会自动移除临时对象</summary>
        public static void ClearDebugOverlay()
        {
            try
            {
                Part work = WorkPart;
                if (work != null) work.Views.Refresh();
            }
            catch
            {
            }
        }

        /// <summary>
        /// 在图纸上画调试框：青色=视图外框、红色=落点、绿色=注释真实文本框、
        /// 黄色=注释框体中心，灰色=落点到注释框顶边中点的连线。
        /// 只用临时显示，刷新就消失，不会写进部件。
        /// </summary>
        public static void DrawDebugOverlay(DraftingView view, int placeAnchor, int noteAnchor,
            double gap, double offsetX, double offsetY, NXOpen.Annotations.Note note)
        {
            ClearDebugOverlay();
            if (view == null) return;

            try
            {
                double left, bottom, right, top;
                if (TryGetViewBounds(view, out left, out bottom, out right, out top))
                {
                    DrawTempRect(left, bottom, right, top, 5);
                    DrawTempText("VIEW", left + 1.0, top + 1.0, 5);

                    Point3d anchor;
                    if (TryGetViewAnchorPoint(view, placeAnchor, gap, out anchor))
                    {
                        anchor = new Point3d(anchor.X + offsetX, anchor.Y + offsetY, anchor.Z);
                        DrawTempCross(anchor.X, anchor.Y, 2.0, 1);
                        DrawTempText("DROP", anchor.X + 2.0, anchor.Y + 2.0, 1);
                    }
                }

                if (note != null)
                {
                    double nl, nb, nr, nt;
                    if (TryGetNoteBox(note, out nl, out nb, out nr, out nt))
                    {
                        DrawTempRect(nl, nb, nr, nt, 2);
                        DrawTempText("NOTE", nl + 1.0, nt + 1.0, 2);

                        Point3d origin = note.AnnotationOrigin;
                        DrawTempCross(origin.X, origin.Y, 1.5, 4);
                        DrawTempText("CENTER", origin.X + 1.5, origin.Y + 1.5, 4);

                        // 落点到注释框顶边中点的连线，方便看“是否正下方”
                        double centerX = (nl + nr) / 2.0;
                        Point3d anchor2;
                        if (TryGetViewAnchorPoint(view, placeAnchor, gap, out anchor2))
                        {
                            anchor2 = new Point3d(anchor2.X + offsetX, anchor2.Y + offsetY, anchor2.Z);
                            DrawTempLine(anchor2.X, anchor2.Y, centerX, nt, 8);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static void DrawTempRect(double left, double bottom, double right, double top, int color)
        {
            DrawTempLine(left, bottom, right, bottom, color);
            DrawTempLine(right, bottom, right, top, color);
            DrawTempLine(right, top, left, top, color);
            DrawTempLine(left, top, left, bottom, color);
        }

        private static void DrawTempCross(double x, double y, double size, int color)
        {
            DrawTempLine(x - size, y, x + size, y, color);
            DrawTempLine(x, y - size, x, y + size, color);
            DrawTempPoint(x, y, color);
        }

        private static UFObj.DispProps TempProps(int color)
        {
            UFObj.DispProps props = new UFObj.DispProps();
            props.color = color;
            props.highlight_status = false;
            props.blank_status = 0;
            props.line_width = 1;
            props.font = 0;
            props.layer = 0;
            return props;
        }

        private static void DrawTempLine(double x1, double y1, double x2, double y2, int color)
        {
            try
            {
                UFObj.DispProps props = TempProps(color);
                UFDisp uf = UFSession.GetUFSession().Disp;
                uf.DisplayTemporaryLine(Tag.Null, UFDisp.ViewType.UseWorkView,
                    new double[] { x1, y1, 0.0 }, new double[] { x2, y2, 0.0 }, ref props);
            }
            catch
            {
            }
        }

        private static void DrawTempPoint(double x, double y, int color)
        {
            try
            {
                UFObj.DispProps props = TempProps(color);
                UFDisp uf = UFSession.GetUFSession().Disp;
                uf.DisplayTemporaryPoint(Tag.Null, UFDisp.ViewType.UseWorkView,
                    new double[] { x, y, 0.0 }, ref props, UFDisp.PolyMarker.X);
            }
            catch
            {
            }
        }

        private static void DrawTempText(string text, double x, double y, int color)
        {
            try
            {
                UFObj.DispProps props = TempProps(color);
                UFDisp uf = UFSession.GetUFSession().Disp;
                uf.DisplayTemporaryText(Tag.Null, UFDisp.ViewType.UseWorkView, text,
                    new double[] { x, y, 0.0 }, UFDisp.TextRef.Bottomleft, ref props, 4.0, 0);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 按“视图外框的九点位置”算落点：先把锚点放在外框对应位置、往外让 12mm，
        /// 再按注释自身的九点锚位换算成文字块左下角。
        /// </summary>
        public static Point3d PointAtViewAnchor(DraftingView view, string[] lines, int placeAnchor, int noteAnchor)
        {
            return PointAtViewAnchor(view, lines, placeAnchor, noteAnchor, 12.0);
        }

        /// <summary>
        /// 同上，但外扩间距由调用方给（面板上的“间距”），0 就是贴着视图外框。
        /// </summary>
        public static Point3d PointAtViewAnchor(DraftingView view, string[] lines, int placeAnchor, int noteAnchor, double gap)
        {
            if (gap < 0.0) gap = 0.0;

            try
            {
                double left, bottom, right, top;
                if (TryGetViewBounds(view, out left, out bottom, out right, out top))
                {
                    return AnchorOnBox(left, bottom, right, top, gap, lines, placeAnchor, noteAnchor);
                }
            }
            catch
            {
            }

            try
            {
                // 兜底：用模型包围盒 8 个角点，按 视图矩阵 → 比例 → 图纸参考点 变换；
                // 不能直接拿 min/max 的 XY 乘比例，Left/Front/剖视图会算歪。
                Point3d reference = view.GetDrawingReferencePoint();
                Point3d viewOrigin = view.Origin;
                Matrix3x3 matrix = view.Matrix;
                Point3d min, max;
                view.CalculateMinMaxBox(out min, out max);

                double scale = view.Scale;
                if (scale <= 0.0) scale = 1.0;

                double left = double.MaxValue;
                double bottom = double.MaxValue;
                double right = double.MinValue;
                double top = double.MinValue;

                for (int i = 0; i < 8; i++)
                {
                    double x = ((i & 1) == 0) ? min.X : max.X;
                    double y = ((i & 2) == 0) ? min.Y : max.Y;
                    double z = ((i & 4) == 0) ? min.Z : max.Z;

                    double dx = x - viewOrigin.X;
                    double dy = y - viewOrigin.Y;
                    double dz = z - viewOrigin.Z;

                    double vx = matrix.Xx * dx + matrix.Xy * dy + matrix.Xz * dz;
                    double vy = matrix.Yx * dx + matrix.Yy * dy + matrix.Yz * dz;

                    double sx = reference.X + scale * vx;
                    double sy = reference.Y + scale * vy;

                    if (sx < left) left = sx;
                    if (sx > right) right = sx;
                    if (sy < bottom) bottom = sy;
                    if (sy > top) top = sy;
                }

                return AnchorOnBox(left, bottom, right, top, gap, lines, placeAnchor, noteAnchor);
            }
            catch
            {
                return new Point3d(20.0, 100.0, 0.0);
            }
        }

        /// <summary>只算视图外框上的锚点（不涉及注释大小）</summary>
        public static bool TryGetViewAnchorPoint(DraftingView view, int placeAnchor, double gap, out Point3d anchor)
        {
            anchor = new Point3d(0.0, 0.0, 0.0);
            if (view == null) return false;
            if (gap < 0.0) gap = 0.0;

            double left, bottom, right, top;
            if (!TryGetViewBounds(view, out left, out bottom, out right, out top)) return false;

            if (placeAnchor < 0 || placeAnchor > 8) placeAnchor = 7;
            int col = placeAnchor % 3;
            int row = placeAnchor / 3;

            double x = col == 0 ? left - gap : (col == 1 ? (left + right) / 2.0 : right + gap);
            double y = row == 0 ? top + gap : (row == 1 ? (bottom + top) / 2.0 : bottom - gap);

            anchor = new Point3d(x, y, 0.0);
            return true;
        }

        /// <summary>
        /// 按视图落点放注释：先算外框锚点，再建临时注释量真实宽高，最后精确摆到九点位置。
        /// 返回最终注释，origin 是它真实的 AnnotationOrigin（文字框中心）。
        /// </summary>
        public static NXOpen.Annotations.Note CreateNoteAtViewAnchor(DraftingView view, string[] lines,
            int placeAnchor, int noteAnchor, double gap, double offsetX, double offsetY, out Point3d origin)
        {
            Point3d anchor;
            if (TryGetViewAnchorPoint(view, placeAnchor, gap, out anchor))
            {
                anchor = new Point3d(anchor.X + offsetX, anchor.Y + offsetY, anchor.Z);
                NXOpen.Annotations.Note note = CreateNoteAtAnchor(lines, anchor, noteAnchor);
                origin = note.AnnotationOrigin;
                return note;
            }

            // 连视图外框都取不到时，退回旧的估算落点
            origin = PointAtViewAnchor(view, lines, placeAnchor, noteAnchor, gap);
            origin = new Point3d(origin.X + offsetX, origin.Y + offsetY, origin.Z);
            origin = KeepInsideSheet(origin);
            return CreateNote(lines, origin);
        }

        private static Point3d AnchorOnBox(double left, double bottom, double right, double top,
                                            double gap, string[] lines, int placeAnchor, int noteAnchor)
        {
            if (placeAnchor < 0 || placeAnchor > 8) placeAnchor = 7;

            int col = placeAnchor % 3;
            int row = placeAnchor / 3;

            double x = col == 0 ? left - gap : (col == 1 ? (left + right) / 2.0 : right + gap);
            double y = row == 0 ? top + gap : (row == 1 ? (bottom + top) / 2.0 : bottom - gap);

            Point3d origin = NoteOriginFromAnchor(new Point3d(x, y, 0.0), lines, noteAnchor);
            return KeepInsideSheet(origin);
        }

        /// <summary>按默认 3.5mm 字高粗估文字块宽度：汉字约 3.5，英文数字约 1.9</summary>
        private static double EstimateTextWidth(string[] lines)
        {
            if (lines == null) return 0.0;

            double max = 0.0;
            foreach (string line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;

                double width = 0.0;
                foreach (char c in line)
                {
                    width += (c >= 0x2E80) ? 3.5 : 1.9;
                }
                if (width > max) max = width;
            }
            return max;
        }

        /// <summary>
        /// 优先读 NX 自己的“视图边框”。这是视图在图纸上的真实外框，
        /// 不受曲线条数限制，也不会把尺寸线算进来。
        /// AskViewBorders 返回的已经是图纸坐标（Drawing Coordinates）的
        /// X min / Y min / X max / Y max，不需要再乘比例或以参考点为中心换算。
        /// </summary>
        private static bool TryGetViewBorderBounds(DraftingView view, out double left, out double bottom,
                                                   out double right, out double top)
        {
            left = bottom = right = top = 0.0;
            if (view == null) return false;

            try
            {
                double[] border = new double[4];
                UFSession.GetUFSession().Draw.AskViewBorders(view.Tag, border);
                if (border == null || border.Length < 4) return false;
                if (double.IsNaN(border[0]) || double.IsNaN(border[1]) ||
                    double.IsNaN(border[2]) || double.IsNaN(border[3])) return false;
                if (double.IsInfinity(border[0]) || double.IsInfinity(border[1]) ||
                    double.IsInfinity(border[2]) || double.IsInfinity(border[3])) return false;

                left = Math.Min(border[0], border[2]);
                bottom = Math.Min(border[1], border[3]);
                right = Math.Max(border[0], border[2]);
                top = Math.Max(border[1], border[3]);

                double width = right - left;
                double height = top - bottom;
                if (width < 0.01 || height < 0.01) return false;
                if (width > 100000.0 || height > 100000.0) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 取视图在图纸上的外框：先用 NX 的视图边框；取不到时再用曲线端点兜底。
        /// </summary>
        private static bool TryGetViewBounds(DraftingView view, out double left, out double bottom,
                                             out double right, out double top)
        {
            if (TryGetViewBorderBounds(view, out left, out bottom, out right, out top))
                return true;

            left = bottom = right = top = 0.0;

            Point3d reference = view.GetDrawingReferencePoint();
            Point3d origin = view.Origin;
            Matrix3x3 m = view.Matrix;
            double scale = view.Scale;
            if (scale <= 0.0) scale = 1.0;

            double minX = double.MaxValue;
            double minY = double.MaxValue;
            double maxX = double.MinValue;
            double maxY = double.MinValue;
            int used = 0;

            object[] objects = view.AskVisibleObjects();
            if (objects == null) return false;

            int limit = objects.Length;
            for (int i = 0; i < limit; i++)
            {
                DraftingCurve curve = objects[i] as DraftingCurve;
                if (curve == null) continue;

                NXOpen.GeometricUtilities.CurveLocation[] locations = null;
                try { locations = curve.GetLocations(); } catch { continue; }
                if (locations == null) continue;

                foreach (NXOpen.GeometricUtilities.CurveLocation location in locations)
                {
                    double px, py, pz;
                    if (!TryParseLocation(location.ToString(), out px, out py, out pz)) continue;

                    double dx = px - origin.X;
                    double dy = py - origin.Y;
                    double dz = pz - origin.Z;

                    double vx = m.Xx * dx + m.Xy * dy + m.Xz * dz;
                    double vy = m.Yx * dx + m.Yy * dy + m.Yz * dz;

                    double sx = reference.X + scale * vx;
                    double sy = reference.Y + scale * vy;

                    if (sx < minX) minX = sx;
                    if (sx > maxX) maxX = sx;
                    if (sy < minY) minY = sy;
                    if (sy > maxY) maxY = sy;
                    used++;
                }
            }

            if (used < 4) return false;

            left = minX;
            right = maxX;
            bottom = minY;
            top = maxY;
            return true;
        }

        /// <summary>把 CurveLocation.ToString() 里的 [X=..,Y=..,Z=..] 拆出来</summary>
        private static bool TryParseLocation(string text, out double x, out double y, out double z)
        {
            x = y = z = 0.0;
            if (string.IsNullOrEmpty(text)) return false;

            int ix = text.IndexOf("X=");
            int iy = text.IndexOf("Y=");
            int iz = text.IndexOf("Z=");
            if (ix < 0 || iy < 0 || iz < 0) return false;

            return TryParseNumber(text, ix + 2, out x)
                && TryParseNumber(text, iy + 2, out y)
                && TryParseNumber(text, iz + 2, out z);
        }

        private static bool TryParseNumber(string text, int start, out double value)
        {
            value = 0.0;
            int i = start;
            while (i < text.Length && text[i] == ' ') i++;

            int begin = i;
            while (i < text.Length)
            {
                char c = text[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'E' || c == 'e')
                {
                    i++;
                    continue;
                }
                break;
            }
            if (i == begin) return false;

            return double.TryParse(text.Substring(begin, i - begin),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out value);
        }

        /// <summary>
        /// 兜底：万一取到的点落在图幅外面（不同版本屏幕坐标含义略有差异），
        /// 就把点收回图幅内，至少不让注释跑到看不见的地方。
        /// </summary>
        public static Point3d KeepInsideSheet(Point3d p)
        {
            try
            {
                Part work = WorkPart;
                if (work == null) return p;

                NXOpen.Drawings.DrawingSheet sheet = work.DrawingSheets.CurrentDrawingSheet;
                if (sheet == null) return p;

                double length = sheet.Length;
                double height = sheet.Height;
                if (length <= 1.0 || height <= 1.0) return p;

                double x = p.X;
                double y = p.Y;

                if (double.IsNaN(x) || double.IsNaN(y) ||
                    double.IsInfinity(x) || double.IsInfinity(y))
                {
                    x = 20.0;
                    y = height - 40.0;
                }

                if (x < 5.0 || x > length - 5.0 || y < 5.0 || y > height - 5.0)
                {
                    x = Math.Min(Math.Max(x, 10.0), length - 10.0);
                    y = Math.Min(Math.Max(y, 10.0), height - 10.0);
                }
                return new Point3d(x, y, p.Z);
            }
            catch
            {
                return p;
            }
        }

        /// <summary>
        /// 在图纸上创建一条多行注释。
        /// 优先用 AnnotationManager.CreateNote（NX 1847 及以后），
        /// 老版本没有这个函数时退回 NoteBuilder（NX 12）。
        /// </summary>
        public static NXOpen.Annotations.Note CreateNote(string[] lines, Point3d origin)
        {
            Part work = WorkPart;
            if (work == null)
            {
                throw new InvalidOperationException("当前没有打开的工作部件。");
            }

            object manager = work.Annotations;
            Type managerType = manager.GetType();

            // ---- 通道 1：CreateNote(string[], Point3d, AxisOrientation, LetteringPreferences, UserSymbolPreferences)
            foreach (MethodInfo mi in managerType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (mi.Name != "CreateNote") continue;
                if (mi.GetParameters().Length != 5) continue;
                try
                {
                    object result = mi.Invoke(manager, new object[]
                    {
                        lines, origin, AxisOrientation.Horizontal, null, null
                    });
                    NXOpen.Annotations.Note note = result as NXOpen.Annotations.Note;
                    if (note != null) return note;
                }
                catch (TargetInvocationException tie)
                {
                    throw (tie.InnerException == null ? tie : tie.InnerException);
                }
                catch
                {
                    // 参数类型不匹配等情况，继续试下一条通道
                }
            }

            // ---- 通道 2：CreateNoteBuilder(null) → Text / Origin → Commit()
            MethodInfo createBuilder = null;
            foreach (MethodInfo mi in managerType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (mi.Name != "CreateNoteBuilder") continue;
                if (mi.GetParameters().Length != 1) continue;
                createBuilder = mi;
                break;
            }
            if (createBuilder == null)
            {
                throw new InvalidOperationException(
                    "当前 NX 版本找不到创建注释的接口（CreateNote / CreateNoteBuilder）。");
            }

            object builder = createBuilder.Invoke(manager, new object[] { null });
            try
            {
                SetBuilderText(builder, lines);
                SetBuilderOrigin(builder, origin);

                MethodInfo commit = builder.GetType().GetMethod("Commit", Type.EmptyTypes);
                if (commit == null)
                {
                    throw new InvalidOperationException("注释构造器缺少 Commit 方法。");
                }
                return (NXOpen.Annotations.Note)commit.Invoke(builder, null);
            }
            finally
            {
                try
                {
                    MethodInfo destroy = builder.GetType().GetMethod("Destroy", Type.EmptyTypes);
                    if (destroy != null) destroy.Invoke(builder, null);
                }
                catch
                {
                }
            }
        }

        private static void SetBuilderText(object builder, string[] lines)
        {
            PropertyInfo textProp = builder.GetType().GetProperty("Text");
            if (textProp == null) return;

            object text = textProp.GetValue(builder, null);
            if (text == null) return;

            PropertyInfo blockProp = text.GetType().GetProperty("TextBlock");
            object target = blockProp == null ? text : blockProp.GetValue(text, null);
            if (target == null) return;

            MethodInfo setArray = target.GetType().GetMethod("SetText", new Type[] { typeof(string[]) });
            if (setArray != null)
            {
                setArray.Invoke(target, new object[] { lines });
                return;
            }
            MethodInfo setOne = target.GetType().GetMethod("SetText", new Type[] { typeof(string) });
            if (setOne != null)
            {
                setOne.Invoke(target, new object[] { string.Join("\n", lines) });
            }
        }

        private static void SetBuilderOrigin(object builder, Point3d origin)
        {
            PropertyInfo originProp = builder.GetType().GetProperty("Origin");
            if (originProp == null) return;

            if (originProp.PropertyType == typeof(Point3d))
            {
                originProp.SetValue(builder, origin, null);
                return;
            }

            // 新一点的老版本里 Origin 是个构造器对象，里面才有坐标属性
            object originBuilder = originProp.GetValue(builder, null);
            if (originBuilder == null) return;

            string[] names = new string[] { "OriginPoint", "Point", "Position" };
            for (int i = 0; i < names.Length; i++)
            {
                PropertyInfo p = originBuilder.GetType().GetProperty(names[i]);
                if (p != null && p.PropertyType == typeof(Point3d))
                {
                    p.SetValue(originBuilder, origin, null);
                    return;
                }
            }
        }
    }

    /// <summary>
    /// 配色：浅色/深色两套，深色判断参考 Windows 的“应用深色模式”。
    /// 面板所有颜色都从这里取，换肤只要改这一处。
    /// </summary>
    internal static class UiTheme
    {
        public static bool IsDark = false;
        public static Color Bg, Card, Border, Text, SubText, Accent, AccentHover, AccentDown, SelectionBg;

        static UiTheme()
        {
            Apply("auto");
        }

        public static void Apply(string mode)
        {
            bool dark;
            if (mode == "dark") dark = true;
            else if (mode == "light") dark = false;
            else dark = SystemPrefersDark();

            IsDark = dark;
            if (dark)
            {
                Bg = Color.FromArgb(31, 33, 38);
                Card = Color.FromArgb(42, 45, 51);
                Border = Color.FromArgb(60, 64, 72);
                Text = Color.FromArgb(232, 234, 237);
                SubText = Color.FromArgb(156, 161, 170);
                Accent = Color.FromArgb(76, 141, 255);
                AccentHover = Color.FromArgb(102, 160, 255);
                AccentDown = Color.FromArgb(58, 118, 220);
                SelectionBg = Color.FromArgb(51, 63, 85);
            }
            else
            {
                Bg = Color.FromArgb(238, 241, 246);
                Card = Color.FromArgb(255, 255, 255);
                Border = Color.FromArgb(220, 225, 233);
                Text = Color.FromArgb(31, 35, 41);
                SubText = Color.FromArgb(108, 115, 127);
                Accent = Color.FromArgb(37, 99, 235);
                AccentHover = Color.FromArgb(45, 112, 245);
                AccentDown = Color.FromArgb(29, 78, 216);
                SelectionBg = Color.FromArgb(233, 241, 254);
            }
        }

        public static bool SystemPrefersDark()
        {
            try
            {
                object v = Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1);
                if (v == null) return false;
                return Convert.ToInt32(v) == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>画圆角矩形的小工具</summary>
    internal static class UiDraw
    {
        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            if (radius <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>自绘圆角按钮：主按钮蓝底白字，次按钮白底细边框，带悬停/按下状态</summary>
    internal class RoundButton : Button
    {
        public bool Accent = false;
        public bool AlignLeft = false;
        private bool hover = false;
        private bool pressed = false;

        public RoundButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei", 9f);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? UiTheme.Bg : Parent.BackColor);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(3, (int)(6f * g.DpiX / 96f));

            Color fill, textColor, border;
            if (Accent)
            {
                fill = !Enabled ? Color.FromArgb(150, UiTheme.Accent)
                     : (pressed ? UiTheme.AccentDown : (hover ? UiTheme.AccentHover : UiTheme.Accent));
                textColor = Color.White;
                border = fill;
            }
            else
            {
                fill = (pressed || hover) ? UiTheme.SelectionBg : UiTheme.Card;
                textColor = Enabled ? UiTheme.Text : UiTheme.SubText;
                border = UiTheme.Border;
            }

            using (GraphicsPath path = UiDraw.RoundRect(r, radius))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                using (Pen p = new Pen(border)) g.DrawPath(p, path);
            }

            TextRenderer.DrawText(g, Text, Font, r, textColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                | (AlignLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter)
                | (AlignLeft ? TextFormatFlags.LeftAndRightPadding : TextFormatFlags.NoPadding));
        }
    }

    /// <summary>
    /// 九点选择格：3×3 小格，选中格用主题色填充并点一个白点。
    /// 不放文字，靠位置直接判断是左上、中上还是右下。
    /// </summary>
    internal class NinePointGrid : Control
    {
        private int selectedIndex = 1;
        private int hoverIndex = -1;

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                int v = value;
                if (v < 0 || v > 8 || v == selectedIndex) return;
                selectedIndex = v;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public event EventHandler SelectedIndexChanged;

        public NinePointGrid()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(46, 46);
            Cursor = Cursors.Hand;
            TabStop = true;
            Font = new Font("Microsoft YaHei", 9f);
        }

        private int IndexAt(int x, int y)
        {
            int gap = Math.Max(1, Width / 24);
            int cell = (Width - gap * 4) / 3;
            if (cell <= 0) return -1;
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++)
                {
                    int left = gap + col * (cell + gap);
                    int top = gap + row * (cell + gap);
                    if (x >= left && x <= left + cell && y >= top && y <= top + cell)
                        return row * 3 + col;
                }
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int idx = IndexAt(e.X, e.Y);
            if (idx != hoverIndex)
            {
                hoverIndex = idx;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hoverIndex = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = IndexAt(e.X, e.Y);
            if (idx >= 0)
            {
                Focus();
                SelectedIndex = idx;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int col = selectedIndex % 3;
            int row = selectedIndex / 3;
            if (e.KeyCode == Keys.Left && col > 0) SelectedIndex = selectedIndex - 1;
            else if (e.KeyCode == Keys.Right && col < 2) SelectedIndex = selectedIndex + 1;
            else if (e.KeyCode == Keys.Up && row > 0) SelectedIndex = selectedIndex - 3;
            else if (e.KeyCode == Keys.Down && row < 2) SelectedIndex = selectedIndex + 3;
            else base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? UiTheme.Bg : Parent.BackColor);

            int gap = Math.Max(1, Width / 24);
            int cell = (Width - gap * 4) / 3;
            if (cell <= 0) return;

            for (int i = 0; i < 9; i++)
            {
                int col = i % 3;
                int row = i / 3;
                Rectangle r = new Rectangle(gap + col * (cell + gap), gap + row * (cell + gap), cell, cell);
                bool isSelected = (i == selectedIndex);
                bool isHover = (i == hoverIndex);

                Color fill = isSelected ? UiTheme.Accent : (isHover ? UiTheme.SelectionBg : UiTheme.Card);
                Color border = isSelected ? UiTheme.Accent : UiTheme.Border;
                using (GraphicsPath path = UiDraw.RoundRect(r, Math.Max(2, cell / 4)))
                {
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                    using (Pen p = new Pen(border)) g.DrawPath(p, path);
                }

                if (isSelected)
                {
                    int d = Math.Max(3, cell / 3);
                    using (SolidBrush b = new SolidBrush(Color.White))
                        g.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                }
            }
        }
    }

    /// <summary>
    /// 输入框外壳：圆角卡片底 + 细边框，里面放一个无边框 TextBox。
    /// 聚焦时边框变成主题色，和面板其它控件保持同一套风格。
    /// </summary>
    internal class InputShell : Panel
    {
        public readonly TextBox Box;
        private bool focused = false;

        public InputShell(TextBox box)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Box = box;
            Box.BorderStyle = BorderStyle.None;
            Box.Font = new Font("Microsoft YaHei", 9f);
            Box.BackColor = UiTheme.Card;
            Box.ForeColor = UiTheme.Text;
            Box.GotFocus += delegate { focused = true; Invalidate(); };
            Box.LostFocus += delegate { focused = false; Invalidate(); };
            Controls.Add(Box);
            Height = 24;
        }

        public override string Text
        {
            get { return Box.Text; }
            set { Box.Text = value; }
        }

        public void ApplyTheme()
        {
            Box.BackColor = UiTheme.Card;
            Box.ForeColor = UiTheme.Text;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int pad = Math.Max(5, Height / 6);
            int boxH = Math.Min(Height - 4, Box.PreferredHeight);
            Box.SetBounds(pad, Math.Max(1, (Height - boxH) / 2), Math.Max(10, Width - pad * 2), boxH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? UiTheme.Bg : Parent.BackColor);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = UiDraw.RoundRect(r, Math.Max(3, Height / 4)))
            {
                using (SolidBrush b = new SolidBrush(UiTheme.Card)) g.FillPath(b, path);
                using (Pen p = new Pen(focused ? UiTheme.Accent : UiTheme.Border)) g.DrawPath(p, path);
            }
        }
    }

    /// <summary>
    /// 胶囊开关：选中时主题色填充，未选中是白底细边框。
    /// 用来替代系统 CheckBox，置顶和“显示框体/落点”都能保持同一风格。
    /// </summary>
    internal class PillToggle : Control
    {
        private bool isChecked = false;

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        public event EventHandler CheckedChanged;

        public PillToggle()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Height = 22;
            Font = new Font("Microsoft YaHei", 9f);
            TabStop = true;
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? UiTheme.Bg : Parent.BackColor);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(3, Height / 2);
            Color fill = isChecked ? UiTheme.Accent : UiTheme.Card;
            Color border = isChecked ? UiTheme.Accent : UiTheme.Border;
            using (GraphicsPath path = UiDraw.RoundRect(r, radius))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                using (Pen p = new Pen(border)) g.DrawPath(p, path);
            }

            int pad = Math.Max(8, Height / 3);
            int marker = Math.Max(10, Height - 10);
            Rectangle mark = new Rectangle(Width - pad - marker, (Height - marker) / 2, marker, marker);
            using (GraphicsPath mp = UiDraw.RoundRect(mark, 3))
            {
                using (SolidBrush b = new SolidBrush(isChecked ? Color.White : UiTheme.Card)) g.FillPath(b, mp);
                using (Pen p = new Pen(isChecked ? Color.White : UiTheme.Border)) g.DrawPath(p, mp);
            }
            if (isChecked)
            {
                using (Pen p = new Pen(UiTheme.Accent, Math.Max(1.5f, Height / 12f)))
                {
                    g.DrawLine(p, mark.X + marker * 0.25f, mark.Y + marker * 0.55f,
                        mark.X + marker * 0.45f, mark.Y + marker * 0.75f);
                    g.DrawLine(p, mark.X + marker * 0.45f, mark.Y + marker * 0.75f,
                        mark.X + marker * 0.78f, mark.Y + marker * 0.3f);
                }
            }

            Rectangle tr = new Rectangle(pad, 0, Math.Max(1, Width - pad * 2 - marker - 4), Height);
            TextRenderer.DrawText(g, Text, Font, tr,
                isChecked ? Color.White : UiTheme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>弹菜单的配色渲染器：深色主题下不出现白底</summary>
    internal class ThemedMenuRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            Color c = e.Item.Selected ? UiTheme.SelectionBg : UiTheme.Card;
            using (SolidBrush b = new SolidBrush(c))
            {
                e.Graphics.FillRectangle(b, new Rectangle(System.Drawing.Point.Empty, e.Item.Size));
            }
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(UiTheme.Card))
            {
                e.Graphics.FillRectangle(b, new Rectangle(System.Drawing.Point.Empty, e.ToolStrip.Size));
            }
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (Pen p = new Pen(UiTheme.Border))
            {
                e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }
        }
    }

    /// <summary>白卡片容器：圆角 + 细边框，用来分组列表和预览</summary>
    internal class CardPanel : Panel
    {
        public CardPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = UiTheme.Bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(UiTheme.Bg);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(3, (int)(8f * g.DpiX / 96f));
            using (GraphicsPath path = UiDraw.RoundRect(r, radius))
            {
                using (SolidBrush b = new SolidBrush(UiTheme.Card)) g.FillPath(b, path);
                using (Pen p = new Pen(UiTheme.Border)) g.DrawPath(p, path);
            }
        }
    }

    /// <summary>
    /// 主面板：左边选条目，右边看内容，点“插入到图纸”后到图上点落点。
    /// </summary>
    public class NoteForm : Form
    {
        private ComboBox cboCategory;
        private ListBox lstItems;
        private RichTextBox txtPreview;
        private Label lblStatus;
        private Label lblPart;
        private Label lblCategory;
        private Label lblPreview;
        private RoundButton btnInsert;
        private Button btnCopy;
        private Button btnReload;
        private Button btnEdit;
        private Button btnClose;
        private PillToggle chkTopMost;
        private Label lblView;
        private Button btnPickView;
        private RoundButton btnPlaceBelow;
        private RoundButton btnPreview = null;

        /// <summary>预览中的那条注释；非空表示还没确认，可取消删除</summary>
        private NXOpen.Annotations.Note previewNote = null;

        private List<NoteCategory> categories = new List<NoteCategory>();
        private string templatePath = "";

        private CardPanel cardList = null;
        private CardPanel cardPreview = null;
        private RoundButton btnTheme = null;
        private RoundButton btnCategory = null;
        private ContextMenuStrip categoryMenu = null;

        private Label lblNoteAnchor = null;
        private Label lblPlaceAnchor = null;
        private NinePointGrid gridNoteAnchor = null;
        private NinePointGrid gridPlaceAnchor = null;
        private Label lblGap = null;
        private TextBox txtGap = null;
        private InputShell shellGap = null;
        private Label lblGapUnit = null;
        private Label lblOffset = null;
        private Label lblOX = null;
        private Label lblOY = null;
        private Label lblOUnitX = null;
        private Label lblOUnitY = null;
        private TextBox txtOffsetX = null;
        private TextBox txtOffsetY = null;
        private InputShell shellOffsetX = null;
        private InputShell shellOffsetY = null;
        private PillToggle chkDebug = null;
        private bool debugDrawn = false;
        private double offsetX = 0.0;   // 落点微调，正数往右
        private double offsetY = 0.0;   // 正数往上
        private int noteAnchor = 1;   // 注释框体九点：默认中上
        private int placeAnchor = 7;  // 视图外框九点：默认中下
        private double gapMm = 12.0;  // 视图外框到注释的间距，可在面板改
        private bool debugPref = false; // 是否显示框体/落点，记住上次选择

        private bool uiReady = false;

        /// <summary>主题：auto 跟随系统 / light 浅色 / dark 深色</summary>
        private string themeMode = "auto";
        private bool topMostPref = true;
        private bool hasSavedBounds = false;
        private Rectangle savedBounds = Rectangle.Empty;

        /// <summary>当前绑定的视图；绑定后注释内容按这个视图的零件替换</summary>
        private DraftingView boundView = null;
        private ViewPartInfo boundInfo = null;

        /// <summary>盯住图形区的选择：用户在图纸里点中哪个视图，就自动绑哪个</summary>
        private System.Windows.Forms.Timer followTimer = null;

        public NoteForm()
        {
            LoadUiState();
            UiTheme.Apply(themeMode);
            Icon = PluginIcon.Load(TemplateStore.BaseDirOverride, "nx_note_32");

            BuildUi();
            txtGap.Text = gapMm.ToString("0.#");
            txtOffsetX.Text = offsetX.ToString("0.#");
            txtOffsetY.Text = offsetY.ToString("0.#");

            chkTopMost.Checked = topMostPref;
            TopMost = topMostPref;

            if (hasSavedBounds)
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = savedBounds;
            }

            LoadTemplates();
            UpdatePartInfo();
            StartFollowTimer();

            ApplyTheme();
            LayoutUi();
        }

        /// <summary>
        /// 每 600ms 看一眼图形区当前选中的对象，是视图就直接绑上。
        /// 只换视图时才重新解析，平时开销可以忽略。
        /// </summary>
        private void StartFollowTimer()
        {
            followTimer = new System.Windows.Forms.Timer();
            followTimer.Interval = 600;
            followTimer.Tick += new EventHandler(FollowTimerTick);
            VisibleChanged += new EventHandler(FormVisibleChanged);
            FormClosed += new FormClosedEventHandler(FormClosedStopTimer);
        }

        private void FormVisibleChanged(object sender, EventArgs e)
        {
            if (followTimer == null) return;
            if (Visible) followTimer.Start();
            else followTimer.Stop();
        }

        private void FormClosedStopTimer(object sender, FormClosedEventArgs e)
        {
            if (followTimer == null) return;
            followTimer.Stop();
            followTimer.Dispose();
            followTimer = null;
        }

        private void FollowTimerTick(object sender, EventArgs e)
        {
            try
            {
                if (!Visible) return;

                DraftingView view = NxHelper.GetSelectedView();
                if (view == null) return;

                if (boundView != null && boundView.Tag == view.Tag)
                {
                    // 同一个首视图但多选数量变了，也要把“批量”提示和按钮刷出来
                    UpdateViewInfo();
                    return;
                }

                BindView(view, false, true);
            }
            catch
            {
            }
        }

        private void BuildUi()
        {
            Text = "HTNX工具箱 · 注释助手";
            ClientSize = new Size(700, 600);
            MinimumSize = new Size(640, 540);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei", 9f);
            BackColor = UiTheme.Bg;
            DoubleBuffered = true;

            lblPart = new Label();
            lblPart.AutoSize = false;
            lblPart.AutoEllipsis = true;
            lblPart.TextAlign = ContentAlignment.MiddleLeft;
            lblPart.Text = "";
            Controls.Add(lblPart);

            btnTheme = new RoundButton();
            btnTheme.Text = "◐";
            btnTheme.Font = new Font("Microsoft YaHei", 11f);
            btnTheme.Click += new EventHandler(ThemeClicked);
            Controls.Add(btnTheme);

            chkTopMost = new PillToggle();
            chkTopMost.Text = "置顶";
            chkTopMost.Checked = true;
            chkTopMost.CheckedChanged += new EventHandler(TopMostChanged);
            Controls.Add(chkTopMost);

            lblView = new Label();
            lblView.AutoSize = false;
            lblView.AutoEllipsis = true;
            lblView.TextAlign = ContentAlignment.MiddleLeft;
            lblView.Text = "视图：未绑定（按当前部件）";
            Controls.Add(lblView);

            btnPickView = new RoundButton();
            btnPickView.Text = "取选中视图";
            btnPickView.Click += new EventHandler(PickViewClicked);
            Controls.Add(btnPickView);

            btnPlaceBelow = new RoundButton();
            btnPlaceBelow.Text = "按落点放置";
            btnPlaceBelow.Click += new EventHandler(PlaceBelowViewClicked);
            Controls.Add(btnPlaceBelow);

            // 预览：先按落点放一条真注释看看位置，确认才保留，Esc 撤销
            btnPreview = new RoundButton();
            btnPreview.Text = "预览落点";
            btnPreview.Click += new EventHandler(PreviewOrConfirmClicked);
            Controls.Add(btnPreview);

            // 九点定位：直接点 3×3 小格，不再弹文字菜单。
            // 左格管注释框体，右格管视图外框；选中格用主题色 + 白点标记。
            lblNoteAnchor = new Label();
            lblNoteAnchor.AutoSize = false;
            lblNoteAnchor.Text = "注释原点";
            lblNoteAnchor.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblNoteAnchor);

            gridNoteAnchor = new NinePointGrid();
            gridNoteAnchor.SelectedIndex = noteAnchor;
            gridNoteAnchor.SelectedIndexChanged += new EventHandler(NoteAnchorGridChanged);
            Controls.Add(gridNoteAnchor);

            lblPlaceAnchor = new Label();
            lblPlaceAnchor.AutoSize = false;
            lblPlaceAnchor.Text = "视图落点";
            lblPlaceAnchor.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblPlaceAnchor);

            gridPlaceAnchor = new NinePointGrid();
            gridPlaceAnchor.SelectedIndex = placeAnchor;
            gridPlaceAnchor.SelectedIndexChanged += new EventHandler(PlaceAnchorGridChanged);
            Controls.Add(gridPlaceAnchor);

            // 视图外框到注释的间距（mm），默认 12，可改 0 贴着外框
            lblGap = new Label();
            lblGap.AutoSize = false;
            lblGap.Text = "间距";
            lblGap.TextAlign = ContentAlignment.MiddleRight;
            Controls.Add(lblGap);

            txtGap = new TextBox();
            txtGap.TextAlign = HorizontalAlignment.Right;
            txtGap.BorderStyle = BorderStyle.None;
            txtGap.Text = "12";
            txtGap.Leave += new EventHandler(GapChanged);
            txtGap.KeyDown += new KeyEventHandler(GapKeyDown);
            shellGap = new InputShell(txtGap);
            Controls.Add(shellGap);

            lblGapUnit = new Label();
            lblGapUnit.AutoSize = false;
            lblGapUnit.Text = "mm";
            lblGapUnit.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblGapUnit);

            // 落点微调：文字宽度/高度是按字符估的，用 X/Y 偏移补最后几毫米
            lblOffset = new Label();
            lblOffset.AutoSize = false;
            lblOffset.Text = "偏移";
            lblOffset.TextAlign = ContentAlignment.MiddleRight;
            Controls.Add(lblOffset);

            lblOX = new Label();
            lblOX.AutoSize = false;
            lblOX.Text = "X";
            lblOX.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblOX);

            txtOffsetX = new TextBox();
            txtOffsetX.TextAlign = HorizontalAlignment.Right;
            txtOffsetX.BorderStyle = BorderStyle.None;
            txtOffsetX.Text = "0";
            txtOffsetX.Leave += new EventHandler(OffsetChanged);
            txtOffsetX.KeyDown += new KeyEventHandler(OffsetKeyDown);
            shellOffsetX = new InputShell(txtOffsetX);
            Controls.Add(shellOffsetX);

            lblOUnitX = new Label();
            lblOUnitX.AutoSize = false;
            lblOUnitX.Text = "mm";
            lblOUnitX.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblOUnitX);

            lblOY = new Label();
            lblOY.AutoSize = false;
            lblOY.Text = "Y";
            lblOY.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblOY);

            txtOffsetY = new TextBox();
            txtOffsetY.TextAlign = HorizontalAlignment.Right;
            txtOffsetY.BorderStyle = BorderStyle.None;
            txtOffsetY.Text = "0";
            txtOffsetY.Leave += new EventHandler(OffsetChanged);
            txtOffsetY.KeyDown += new KeyEventHandler(OffsetKeyDown);
            shellOffsetY = new InputShell(txtOffsetY);
            Controls.Add(shellOffsetY);

            lblOUnitY = new Label();
            lblOUnitY.AutoSize = false;
            lblOUnitY.Text = "mm";
            lblOUnitY.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblOUnitY);

            chkDebug = new PillToggle();
            chkDebug.Text = "显示框体/落点";
            chkDebug.Checked = debugPref;
            chkDebug.CheckedChanged += new EventHandler(DebugCheckedChanged);
            Controls.Add(chkDebug);

            cardList = new CardPanel();
            Controls.Add(cardList);

            lblCategory = new Label();
            lblCategory.Text = "类别";
            lblCategory.AutoSize = false;
            lblCategory.TextAlign = ContentAlignment.MiddleLeft;
            cardList.Controls.Add(lblCategory);

            cboCategory = new ComboBox();
            cboCategory.DropDownStyle = ComboBoxStyle.DropDownList;
            cboCategory.FlatStyle = FlatStyle.Flat;
            cboCategory.SelectedIndexChanged += new EventHandler(CategoryChanged);
            cboCategory.Visible = false;
            cardList.Controls.Add(cboCategory);

            btnCategory = new RoundButton();
            btnCategory.AlignLeft = true;
            btnCategory.Text = "（无类别）";
            btnCategory.Click += new EventHandler(CategoryButtonClicked);
            cardList.Controls.Add(btnCategory);

            lstItems = new ListBox();
            lstItems.IntegralHeight = false;
            lstItems.BorderStyle = BorderStyle.None;
            lstItems.DrawMode = DrawMode.OwnerDrawFixed;
            lstItems.ItemHeight = 34;
            lstItems.DoubleClick += new EventHandler(InsertClicked);
            lstItems.SelectedIndexChanged += new EventHandler(ItemChanged);
            lstItems.DrawItem += new DrawItemEventHandler(DrawTemplateItem);
            cardList.Controls.Add(lstItems);

            cardPreview = new CardPanel();
            Controls.Add(cardPreview);

            lblPreview = new Label();
            lblPreview.Text = "预览";
            lblPreview.AutoSize = false;
            lblPreview.TextAlign = ContentAlignment.MiddleLeft;
            cardPreview.Controls.Add(lblPreview);

            txtPreview = new RichTextBox();
            txtPreview.Multiline = true;
            txtPreview.ReadOnly = true;
            txtPreview.ScrollBars = RichTextBoxScrollBars.Vertical;
            txtPreview.BorderStyle = BorderStyle.None;
            txtPreview.DetectUrls = false;
            txtPreview.Font = new Font("Microsoft YaHei", 9.5f);
            cardPreview.Controls.Add(txtPreview);

            lblStatus = new Label();
            lblStatus.AutoSize = false;
            lblStatus.AutoEllipsis = true;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Text = "";
            Controls.Add(lblStatus);

            btnEdit = new RoundButton();
            btnEdit.Text = "编辑模板";
            btnEdit.Click += new EventHandler(EditClicked);
            Controls.Add(btnEdit);

            btnReload = new RoundButton();
            btnReload.Text = "重新加载";
            btnReload.Click += new EventHandler(ReloadClicked);
            Controls.Add(btnReload);

            btnInsert = new RoundButton();
            btnInsert.Text = "插入到图纸";
            btnInsert.Accent = true;
            btnInsert.Click += new EventHandler(InsertClicked);
            Controls.Add(btnInsert);

            btnCopy = new RoundButton();
            btnCopy.Text = "复制";
            btnCopy.Click += new EventHandler(CopyClicked);
            Controls.Add(btnCopy);

            btnClose = new RoundButton();
            btnClose.Text = "关闭";
            btnClose.Click += new EventHandler(CloseClicked);
            Controls.Add(btnClose);

            KeyDown += new KeyEventHandler(FormKeyDown);
            Resize += new EventHandler(FormResized);
            FormClosing += new FormClosingEventHandler(SaveUiStateOnClose);

            UpdateAnchorButtons();
            uiReady = true;
        }

        private int Px(int value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        private float UiScale()
        {
            try
            {
                using (Graphics g = CreateGraphics())
                {
                    return Math.Max(1f, g.DpiX / 96f);
                }
            }
            catch
            {
                return 1f;
            }
        }

        private void FormResized(object sender, EventArgs e)
        {
            if (uiReady) LayoutUi();
        }

        /// <summary>所有控件的位置在这里算，窗口拉伸时按比例重排</summary>
        private void LayoutUi()
        {
            if (!uiReady) return;

            float s = UiScale();
            int m = Px(14, s);
            int gap = Px(8, s);
            int w = ClientSize.Width;
            int h = ClientSize.Height;

            // 顶行：当前部件名 + 置顶 + 主题
            int topH = Px(22, s);
            int themeW = Px(28, s);
            int topChkW = Px(68, s);
            int y = m;

            btnTheme.SetBounds(w - m - themeW, y, themeW, topH);
            chkTopMost.SetBounds(btnTheme.Left - gap - topChkW, y, topChkW, topH);
            lblPart.SetBounds(m, y, chkTopMost.Left - m - gap, topH);

            // 视图行
            y += topH + Px(6, s);
            int rowH = Px(28, s);
            int placeW = Px(112, s);
            int previewW = Px(86, s);
            int pickW = Px(100, s);

            btnPlaceBelow.SetBounds(w - m - placeW, y, placeW, rowH);
            btnPreview.SetBounds(btnPlaceBelow.Left - gap - previewW, y, previewW, rowH);
            btnPickView.SetBounds(btnPreview.Left - gap - pickW, y, pickW, rowH);
            lblView.SetBounds(m, y, btnPickView.Left - m - gap, rowH);

            // 九点定位行：3×3 小格，点哪格就是哪个锚位
            y += rowH + Px(6, s);
            int anchorH = Px(46, s);
            int anchorLabelW = Px(62, s);
            int inputH = Px(24, s);
            int inputY = y + (anchorH - inputH) / 2;

            lblNoteAnchor.SetBounds(m, y, anchorLabelW, anchorH);
            gridNoteAnchor.SetBounds(m + anchorLabelW + Px(2, s), y, anchorH, anchorH);

            int anchorX2 = gridNoteAnchor.Right + gap;
            lblPlaceAnchor.SetBounds(anchorX2, y, anchorLabelW, anchorH);
            gridPlaceAnchor.SetBounds(anchorX2 + anchorLabelW + Px(2, s), y, anchorH, anchorH);

            int gapLabelW = Px(32, s);
            int gapBoxW = Px(48, s);
            int gapUnitW = Px(32, s);
            int gx = gridPlaceAnchor.Right + gap * 2;
            lblGap.SetBounds(gx, y, gapLabelW, anchorH);
            shellGap.SetBounds(gx + gapLabelW + Px(2, s), inputY, gapBoxW, inputH);
            lblGapUnit.SetBounds(shellGap.Right + Px(2, s), y, gapUnitW, anchorH);

            y += anchorH + Px(6, s);

            // 偏移行：X / Y 微调，单位 mm
            int offH = Px(24, s);
            int offLabelW = Px(40, s);
            int offBoxW = Px(46, s);
            int offUnitW = Px(32, s);
            int axisW = Px(14, s);
            int offY = y;

            lblOffset.SetBounds(m, offY, offLabelW, offH);
            int ox = m + offLabelW + Px(2, s);
            lblOX.SetBounds(ox, offY, axisW, offH);
            shellOffsetX.SetBounds(ox + axisW, offY, offBoxW, offH);
            lblOUnitX.SetBounds(shellOffsetX.Right + Px(2, s), offY, offUnitW, offH);

            int oy = lblOUnitX.Right + Px(8, s);
            lblOY.SetBounds(oy, offY, axisW, offH);
            shellOffsetY.SetBounds(oy + axisW, offY, offBoxW, offH);
            lblOUnitY.SetBounds(shellOffsetY.Right + Px(2, s), offY, offUnitW, offH);

            chkDebug.SetBounds(m + Px(260, s), offY, Px(176, s), offH);

            y += offH;

            // 底部按钮行 + 状态行
            int btnH = Px(34, s);
            int btnY = h - m - btnH;
            int statusH = Px(20, s);
            int statusY = btnY - Px(4, s) - statusH;

            lblStatus.SetBounds(m, statusY, w - 2 * m, statusH);

            int contentTop = y + gap;
            int contentH = statusY - gap - contentTop;
            if (contentH < Px(120, s)) contentH = Px(120, s);

            int leftW = Math.Max(Px(220, s), (int)((w - 2 * m - gap) * 0.40f));
            cardList.SetBounds(m, contentTop, leftW, contentH);
            cardPreview.SetBounds(m + leftW + gap, contentTop, w - 2 * m - leftW - gap, contentH);

            // 左卡片内部
            int p = Px(10, s);
            int capH = Px(16, s);
            int cboH = Px(26, s);

            lblCategory.SetBounds(p, p, leftW - 2 * p, capH);
            btnCategory.SetBounds(p, p + capH + Px(2, s), leftW - 2 * p, cboH);

            int listTop = p + capH + Px(2, s) + cboH + Px(8, s);
            lstItems.SetBounds(p, listTop, leftW - 2 * p, contentH - listTop - p);
            lstItems.ItemHeight = Px(34, s);

            // 右卡片内部
            int pw = cardPreview.Width;
            int ph = cardPreview.Height;
            lblPreview.SetBounds(p, p, pw - 2 * p, capH);
            int txtTop = p + capH + Px(4, s);
            txtPreview.SetBounds(p, txtTop, pw - 2 * p, ph - txtTop - p);

            // 底部按钮：从右往左排
            int[] widths = new int[] { Px(60, s), Px(118, s), Px(60, s), Px(82, s), Px(82, s) };
            Control[] buttons = new Control[] { btnClose, btnInsert, btnCopy, btnReload, btnEdit };
            int bx = w - m;
            for (int i = 0; i < buttons.Length; i++)
            {
                bx -= widths[i];
                buttons[i].SetBounds(bx, btnY, widths[i], btnH);
                bx -= gap;
            }
        }

        /// <summary>模板列表自绘：选中行浅蓝底 + 左侧色条</summary>
        private void DrawTemplateItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= lstItems.Items.Count) return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            bool selected = (e.State & DrawItemState.Selected) != 0;
            Rectangle r = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 2, e.Bounds.Width - 4, e.Bounds.Height - 4);

            if (selected)
            {
                using (GraphicsPath path = UiDraw.RoundRect(r, Math.Max(3, r.Height / 6)))
                {
                    using (SolidBrush b = new SolidBrush(UiTheme.SelectionBg)) g.FillPath(b, path);
                }
                int barW = Math.Max(2, (int)(3f * g.DpiX / 96f));
                Rectangle bar = new Rectangle(r.X + 2, r.Y + r.Height / 4, barW, r.Height / 2);
                using (SolidBrush b = new SolidBrush(UiTheme.Accent)) g.FillRectangle(b, bar);
            }

            string text = Convert.ToString(lstItems.Items[e.Index]);
            int pad = (int)(10f * g.DpiX / 96f);
            Rectangle tr = new Rectangle(r.X + pad, r.Y, r.Width - pad * 2, r.Height);
            TextRenderer.DrawText(g, text, lstItems.Font, tr, UiTheme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        /// <summary>点类别按钮：弹出类别菜单</summary>
        private void CategoryButtonClicked(object sender, EventArgs e)
        {
            if (categoryMenu == null || categoryMenu.Items.Count == 0) return;
            categoryMenu.Show(btnCategory, new System.Drawing.Point(0, btnCategory.Height));
        }

        /// <summary>按模板里的类别重建下拉菜单（原来的 ComboBox 只留作数据源，不显示）</summary>
        private void RebuildCategoryMenu()
        {
            if (categoryMenu == null)
            {
                categoryMenu = new ContextMenuStrip();
                categoryMenu.Renderer = new ThemedMenuRenderer();
                categoryMenu.ShowImageMargin = false;
                categoryMenu.ShowCheckMargin = false;
                categoryMenu.Font = new Font("Microsoft YaHei", 9f);
            }

            categoryMenu.Items.Clear();
            for (int i = 0; i < cboCategory.Items.Count; i++)
            {
                int index = i;
                ToolStripMenuItem mi = new ToolStripMenuItem(Convert.ToString(cboCategory.Items[i]));
                mi.ForeColor = UiTheme.Text;
                mi.BackColor = UiTheme.Card;
                mi.Click += delegate
                {
                    cboCategory.SelectedIndex = index;
                    UpdateCategoryButton();
                };
                categoryMenu.Items.Add(mi);
            }

            categoryMenu.BackColor = UiTheme.Card;
            categoryMenu.ForeColor = UiTheme.Text;
            UpdateCategoryButton();
        }

        private void UpdateCategoryButton()
        {
            if (btnCategory == null) return;
            string name = cboCategory.SelectedIndex >= 0 ? cboCategory.Text : "（无类别）";
            if (string.IsNullOrEmpty(name)) name = "（无类别）";
            btnCategory.Text = name + "    ▾";
        }

        /// <summary>点注释原点九宫格：直接改锚位，预览开着就换一条新注释</summary>
        private void NoteAnchorGridChanged(object sender, EventArgs e)
        {
            noteAnchor = gridNoteAnchor.SelectedIndex;
            SaveUiState();
            QueuePreviewRefresh();
        }

        /// <summary>点视图落点九宫格：同上，不弹菜单，不会碰到菜单释放的问题</summary>
        private void PlaceAnchorGridChanged(object sender, EventArgs e)
        {
            placeAnchor = gridPlaceAnchor.SelectedIndex;
            SaveUiState();
            QueuePreviewRefresh();
        }

        /// <summary>格子的重绘先走完，再动 NX 对象，避免点格子时界面卡一下</summary>
        private void QueuePreviewRefresh()
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(RefreshPreview));
                else RefreshPreview();
            }
            catch
            {
            }
        }

        private void UpdateAnchorButtons()
        {
            if (gridNoteAnchor != null) gridNoteAnchor.SelectedIndex = noteAnchor;
            if (gridPlaceAnchor != null) gridPlaceAnchor.SelectedIndex = placeAnchor;
        }

        private void GapKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                ApplyGap();
                e.SuppressKeyPress = true;
                e.Handled = true;
            }
        }

        private void GapChanged(object sender, EventArgs e)
        {
            ApplyGap();
        }

        /// <summary>读“间距”输入框；非法值退回上次的值，改了才刷新预览</summary>
        private void ApplyGap()
        {
            if (txtGap == null) return;

            double value;
            if (!double.TryParse(txtGap.Text.Trim(), out value) || value < 0.0 || value > 500.0)
            {
                txtGap.Text = gapMm.ToString("0.#");
                return;
            }

            if (Math.Abs(value - gapMm) < 0.0001) return;

            gapMm = value;
            txtGap.Text = gapMm.ToString("0.#");
            SaveUiState();
            RefreshPreview();
        }

        private void OffsetKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                ApplyOffsets();
                e.SuppressKeyPress = true;
                e.Handled = true;
            }
        }

        private void OffsetChanged(object sender, EventArgs e)
        {
            ApplyOffsets();
        }

        /// <summary>读 X/Y 偏移；非法值退回上次的值</summary>
        private void ApplyOffsets()
        {
            if (txtOffsetX == null || txtOffsetY == null) return;

            double x, y;
            if (!double.TryParse(txtOffsetX.Text.Trim(), out x) || x < -500.0 || x > 500.0)
            {
                txtOffsetX.Text = offsetX.ToString("0.#");
                return;
            }
            if (!double.TryParse(txtOffsetY.Text.Trim(), out y) || y < -500.0 || y > 500.0)
            {
                txtOffsetY.Text = offsetY.ToString("0.#");
                return;
            }

            if (Math.Abs(x - offsetX) < 0.0001 && Math.Abs(y - offsetY) < 0.0001) return;

            offsetX = x;
            offsetY = y;
            txtOffsetX.Text = offsetX.ToString("0.#");
            txtOffsetY.Text = offsetY.ToString("0.#");
            SaveUiState();
            RefreshPreview();
        }

        private void DebugCheckedChanged(object sender, EventArgs e)
        {
            debugPref = (chkDebug != null && chkDebug.Checked);
            SaveUiState();
            UpdateDebugOverlay();
        }

        /// <summary>画/清调试框：视图外框、落点、注释真实文本框、框体中心</summary>
        private void UpdateDebugOverlay()
        {
            if (chkDebug == null) return;

            try
            {
                if (!chkDebug.Checked || boundView == null)
                {
                    if (debugDrawn)
                    {
                        NxHelper.ClearDebugOverlay();
                        debugDrawn = false;
                    }
                    return;
                }

                NXOpen.Annotations.Note debugNote = previewNote;
                NXOpen.Annotations.Note tempNote = null;

                // 还没点“预览落点”时，临时建一条量出真实文本框，画完就删；
                // 这样只勾“显示框体/落点”也能看到绿色注释框。
                if (debugNote == null)
                {
                    NoteItem item = SelectedItem();
                    if (item != null && boundInfo != null)
                    {
                        string text = Placeholders.Apply(item.Text, boundInfo);
                        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                        Point3d tempOrigin;
                        tempNote = CreatePlaceNote(lines, out tempOrigin);
                        debugNote = tempNote;
                    }
                }

                NxHelper.DrawDebugOverlay(boundView, placeAnchor, noteAnchor, gapMm,
                    offsetX, offsetY, debugNote);
                debugDrawn = true;

                if (tempNote != null) NxHelper.DeleteNoteQuietly(tempNote);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "框体预览失败：" + ex.Message;
            }
        }        private NXOpen.Annotations.Note CreatePlaceNote(string[] lines, out Point3d origin)
        {
            if (boundView != null)
            {
                return NxHelper.CreateNoteAtViewAnchor(boundView, lines, placeAnchor, noteAnchor,
                    gapMm, offsetX, offsetY, out origin);
            }

            origin = new Point3d(20.0, 100.0, 0.0);
            return NxHelper.CreateNote(lines, origin);
        }

        /// <summary>把当前配色套到所有控件上</summary>
        private void ApplyTheme()
        {
            UiTheme.Apply(themeMode);

            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;

            lblPart.ForeColor = UiTheme.SubText;
            lblView.ForeColor = UiTheme.Accent;
            lblStatus.ForeColor = UiTheme.SubText;
            lblCategory.ForeColor = UiTheme.SubText;
            lblPreview.ForeColor = UiTheme.SubText;
            if (lblGap != null) lblGap.ForeColor = UiTheme.SubText;
            if (lblGapUnit != null) lblGapUnit.ForeColor = UiTheme.SubText;
            if (lblNoteAnchor != null) lblNoteAnchor.ForeColor = UiTheme.SubText;
            if (lblPlaceAnchor != null) lblPlaceAnchor.ForeColor = UiTheme.SubText;
            if (gridNoteAnchor != null) gridNoteAnchor.Invalidate();
            if (gridPlaceAnchor != null) gridPlaceAnchor.Invalidate();
            if (txtGap != null)
            {
                txtGap.BackColor = UiTheme.Card;
                txtGap.ForeColor = UiTheme.Text;
            }
            if (shellGap != null) shellGap.ApplyTheme();
            if (lblOffset != null) lblOffset.ForeColor = UiTheme.SubText;
            if (lblOX != null) lblOX.ForeColor = UiTheme.SubText;
            if (lblOY != null) lblOY.ForeColor = UiTheme.SubText;
            if (lblOUnitX != null) lblOUnitX.ForeColor = UiTheme.SubText;
            if (lblOUnitY != null) lblOUnitY.ForeColor = UiTheme.SubText;
            if (txtOffsetX != null)
            {
                txtOffsetX.BackColor = UiTheme.Card;
                txtOffsetX.ForeColor = UiTheme.Text;
            }
            if (txtOffsetY != null)
            {
                txtOffsetY.BackColor = UiTheme.Card;
                txtOffsetY.ForeColor = UiTheme.Text;
            }
            if (shellOffsetX != null) shellOffsetX.ApplyTheme();
            if (shellOffsetY != null) shellOffsetY.ApplyTheme();
            if (chkDebug != null)
            {
                chkDebug.ForeColor = UiTheme.Text;
                chkDebug.BackColor = Color.Transparent;
            }

            chkTopMost.ForeColor = UiTheme.Text;
            chkTopMost.BackColor = Color.Transparent;

            cboCategory.BackColor = UiTheme.Card;
            cboCategory.ForeColor = UiTheme.Text;

            if (cardList != null)
            {
                cardList.BackColor = UiTheme.Bg;
                cardList.Invalidate(true);
            }
            if (cardPreview != null)
            {
                cardPreview.BackColor = UiTheme.Bg;
                cardPreview.Invalidate(true);
            }
            if (btnCategory != null)
            {
                btnCategory.BackColor = UiTheme.Card;
                btnCategory.ForeColor = UiTheme.Text;
                btnCategory.Invalidate();
            }

            lstItems.BackColor = UiTheme.Card;
            lstItems.ForeColor = UiTheme.Text;

            txtPreview.BackColor = UiTheme.Card;
            txtPreview.ForeColor = UiTheme.Text;

            if (categoryMenu != null)
            {
                categoryMenu.BackColor = UiTheme.Card;
                categoryMenu.ForeColor = UiTheme.Text;
                foreach (ToolStripItem item in categoryMenu.Items)
                {
                    item.BackColor = UiTheme.Card;
                    item.ForeColor = UiTheme.Text;
                }
            }

            Invalidate(true);
        }

        /// <summary>主题按钮：跟随系统 → 浅色 → 深色 循环</summary>
        private void ThemeClicked(object sender, EventArgs e)
        {
            if (themeMode == "auto") themeMode = "light";
            else if (themeMode == "light") themeMode = "dark";
            else themeMode = "auto";

            SaveUiState();
            ApplyTheme();
            LayoutUi();

            string label = themeMode == "auto" ? "跟随系统" : (themeMode == "light" ? "浅色" : "深色");
            lblStatus.Text = "界面主题：" + label;
        }

        private static string UiStatePath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NXNoteTool");
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            }
            catch
            {
            }
            return Path.Combine(dir, "ui.cfg");
        }

        /// <summary>读上次的窗口位置、大小、主题；读不到就用默认</summary>
        private void LoadUiState()
        {
            try
            {
                string path = UiStatePath();
                if (!File.Exists(path)) return;

                int x = 0, y = 0, w = 0, h = 0;
                bool hasRect = false;

                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (key == "theme") themeMode = val;
                    else if (key == "topmost") topMostPref = (val == "1");
                    else if (key == "noteanchor") int.TryParse(val, out noteAnchor);
                    else if (key == "placeanchor") int.TryParse(val, out placeAnchor);
                    else if (key == "gap") double.TryParse(val, out gapMm);
                    else if (key == "offsetx") double.TryParse(val, out offsetX);
                    else if (key == "offsety") double.TryParse(val, out offsetY);
                    else if (key == "debug") debugPref = (val == "1" || val.ToLowerInvariant() == "true");
                    else if (key == "x") { int.TryParse(val, out x); hasRect = true; }
                    else if (key == "y") { int.TryParse(val, out y); hasRect = true; }
                    else if (key == "w") { int.TryParse(val, out w); hasRect = true; }
                    else if (key == "h") { int.TryParse(val, out h); hasRect = true; }
                }

                if (noteAnchor < 0 || noteAnchor > 8) noteAnchor = 1;
                if (placeAnchor < 0 || placeAnchor > 8) placeAnchor = 7;
                if (gapMm < 0.0 || gapMm > 500.0) gapMm = 12.0;
                if (offsetX < -500.0 || offsetX > 500.0) offsetX = 0.0;
                if (offsetY < -500.0 || offsetY > 500.0) offsetY = 0.0;

                if (hasRect && w >= 600 && h >= 450)
                {
                    Rectangle rect = new Rectangle(x, y, w, h);
                    bool visible = false;
                    foreach (Screen screen in Screen.AllScreens)
                    {
                        if (screen.WorkingArea.IntersectsWith(rect)) { visible = true; break; }
                    }
                    if (visible)
                    {
                        savedBounds = rect;
                        hasSavedBounds = true;
                    }
                }
            }
            catch
            {
            }
        }

        private void SaveUiStateOnClose(object sender, FormClosingEventArgs e)
        {
            // 没确认的预览，关窗时一并删掉
            CancelPreview(false);
            if (debugDrawn)
            {
                NxHelper.ClearDebugOverlay();
                debugDrawn = false;
            }

            SaveUiState();
        }

        private void SaveUiState()
        {
            try
            {
                Rectangle b = (WindowState == FormWindowState.Normal) ? Bounds : RestoreBounds;
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("theme=" + themeMode);
                sb.AppendLine("topmost=" + (chkTopMost.Checked ? "1" : "0"));
                sb.AppendLine("noteanchor=" + noteAnchor);
                sb.AppendLine("placeanchor=" + placeAnchor);
                sb.AppendLine("gap=" + gapMm.ToString("0.##"));
                sb.AppendLine("offsetx=" + offsetX.ToString("0.##"));
                sb.AppendLine("offsety=" + offsetY.ToString("0.##"));
                sb.AppendLine("debug=" + (debugPref ? "1" : "0"));
                sb.AppendLine("x=" + b.X);
                sb.AppendLine("y=" + b.Y);
                sb.AppendLine("w=" + b.Width);
                sb.AppendLine("h=" + b.Height);
                File.WriteAllText(UiStatePath(), sb.ToString(), Encoding.UTF8);
            }
            catch
            {
            }
        }

        private void LoadTemplates()
        {
            templatePath = TemplateStore.GetDefaultPath();
            categories = TemplateStore.LoadOrCreate(templatePath);

            cboCategory.Items.Clear();
            for (int i = 0; i < categories.Count; i++)
            {
                cboCategory.Items.Add(categories[i].Name);
            }

            if (cboCategory.Items.Count > 0)
            {
                cboCategory.SelectedIndex = 0;
            }
            else
            {
                lstItems.Items.Clear();
                txtPreview.Text = "模板里还没有内容，点“编辑模板”自己加几条吧。";
            }

            RebuildCategoryMenu();
            lblStatus.Text = "模板：" + templatePath;
        }

        private List<NoteItem> CurrentItems
        {
            get
            {
                int index = cboCategory.SelectedIndex;
                if (index < 0 || index >= categories.Count)
                {
                    return new List<NoteItem>();
                }
                return categories[index].Items;
            }
        }

        private void CategoryChanged(object sender, EventArgs e)
        {
            lstItems.Items.Clear();
            List<NoteItem> items = CurrentItems;
            for (int i = 0; i < items.Count; i++)
            {
                lstItems.Items.Add(items[i].Caption);
            }
            txtPreview.Text = "";
            if (lstItems.Items.Count > 0)
            {
                lstItems.SelectedIndex = 0;
            }
            UpdateCategoryButton();
        }

        private void ItemChanged(object sender, EventArgs e)
        {
            // 换了条目，预览跟着换文字和位置，不删了重放
            RefreshPreview();

            NoteItem item = SelectedItem();
            txtPreview.Text = item == null ? "" : Placeholders.Apply(item.Text, boundInfo);
        }

        /// <summary>刷新视图行和预览（占位符换成绑定视图的零件）</summary>
        private void UpdateViewInfo()
        {
            int selectedCount = 0;
            try { selectedCount = NxHelper.GetSelectedViews().Count; } catch { }

            string viewText = "视图：" + (boundInfo == null ? "未绑定（按当前部件）" : boundInfo.Describe());
            if (selectedCount > 1)
            {
                viewText += "  ·  已选 " + selectedCount + " 个视图，可批量写入";
            }
            lblView.Text = viewText;

            NoteItem item = SelectedItem();
            txtPreview.Text = item == null ? "" : Placeholders.Apply(item.Text, boundInfo);

            if (btnPlaceBelow != null && previewNote == null)
            {
                btnPlaceBelow.Text = selectedCount > 1 ? "批量按落点放置" : "按落点放置";
            }
        }

        private void BindView(DraftingView view)
        {
            BindView(view, true);
        }

        private void BindView(DraftingView view, bool askComponent)
        {
            BindView(view, askComponent, false);
        }

        private void BindView(DraftingView view, bool askComponent, bool auto)
        {
            boundView = view;
            boundInfo = NxHelper.ResolveView(view);
            if (boundInfo == null)
            {
                boundInfo = new ViewPartInfo();
                try { boundInfo.ViewName = view.Name; } catch { }
            }
            UpdateViewInfo();
            RefreshPreview();

            // 自动跟随时不弹对话框；没认出零件就先提示，等用户按“取选中视图”再补
            if (auto && NxHelper.ViewNeedsComponentPick(view, boundInfo))
            {
                lblStatus.Text = "已跟随视图 " + boundInfo.ViewName + "，但没认出是哪个零件；按“取选中视图”可手动指定。";
                return;
            }

            // 装配图纸里视图归属取不到零件时，弹零件列表/手填名字来指定
            if (askComponent && NxHelper.ViewNeedsComponentPick(view, boundInfo))
            {
                List<PartChoice> parts = NxHelper.ListAssemblyParts();
                PartChoice chosen = null;
                string typed = "";
                bool pointPick = false;

                using (PartPickForm picker = new PartPickForm(boundInfo.ViewName, boundInfo.PartFile, parts))
                {
                    DialogResult answer = picker.ShowDialog();
                    if (answer != DialogResult.OK)
                    {
                        lblStatus.Text = "保持原样：{文件名} 仍按图纸名 " + boundInfo.PartFile + " 替换。";
                        return;
                    }
                    chosen = picker.Selected;
                    typed = picker.TypedName;
                    pointPick = picker.PointPick;
                }

                if (pointPick)
                {
                    Hide();
                    ViewPartInfo picked = null;
                    try
                    {
                        picked = NxHelper.PickObjectPart();
                    }
                    finally
                    {
                        Show();
                        Activate();
                    }

                    if (picked != null && !string.IsNullOrEmpty(picked.PartFile))
                    {
                        picked.ViewName = boundInfo.ViewName;
                        boundInfo = picked;
                        UpdateViewInfo();
                        RefreshPreview();
                    }
                    else
                    {
                        lblStatus.Text = "没取到零件名，仍用 " + boundInfo.PartFile + "。";
                        return;
                    }
                }
                else
                {
                    ViewPartInfo info = new ViewPartInfo();
                    info.ViewName = boundInfo.ViewName;
                    if (!string.IsNullOrEmpty(typed))
                    {
                        info.PartFile = typed;
                    }
                    else if (chosen != null)
                    {
                        info.PartFile = chosen.PartFile;
                        info.FullPath = chosen.FullPath;
                        info.ComponentName = chosen.ComponentName;
                    }
                    if (string.IsNullOrEmpty(info.PartFile))
                    {
                        lblStatus.Text = "没有填零件名，仍用 " + boundInfo.PartFile + "。";
                        return;
                    }
                    boundInfo = info;
                    UpdateViewInfo();
                    RefreshPreview();
                }
            }

            if (string.IsNullOrEmpty(boundInfo.PartFile))
            {
                lblStatus.Text = "已绑定视图 " + boundInfo.ViewName + "，但没取到零件名，仍按当前部件替换。";
            }
            else
            {
                lblStatus.Text = (auto ? "已自动跟随选中视图：" : "已绑定视图：") + boundInfo.Describe();
            }
        }

        private void PickViewClicked(object sender, EventArgs e)
        {
            DraftingView view = NxHelper.GetSelectedView();
            if (view == null)
            {
                Hide();
                try
                {
                    view = NxHelper.SelectView();
                }
                finally
                {
                    Show();
                    Activate();
                }
            }

            if (view == null)
            {
                lblStatus.Text = "没选到视图。先在图纸里点一下视图（选中后高亮），再按“取选中视图”。";
                return;
            }
            BindView(view);
        }

        /// <summary>
        /// 预览：先按落点真放一条注释；预览中按钮变成“取消预览”，
        /// 点它删掉预览，点“按落点放置”（此时显示“确认放置”）才保留。
        /// </summary>
        private void PreviewOrConfirmClicked(object sender, EventArgs e)
        {
            if (previewNote != null)
            {
                CancelPreview(true);
                return;
            }

            NoteItem item = SelectedItem();
            if (item == null)
            {
                lblStatus.Text = "先在左边选一条注释。";
                return;
            }
            if (boundView == null)
            {
                lblStatus.Text = "先按“取选中视图”绑定一个视图，再预览落点。";
                return;
            }
            if (!NxHelper.HasDrawingSheet())
            {
                MessageBox.Show("请先进入【制图】模块并打开一张图纸页，再插入注释。",
                    "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                string text = Placeholders.Apply(item.Text, boundInfo);
                string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

                Point3d origin;
                previewNote = CreatePlaceNote(lines, out origin);
                UpdateDebugOverlay();

                btnPreview.Text = "取消预览";
                btnPlaceBelow.Text = "确认放置";
                btnPlaceBelow.Accent = true;
                lblStatus.Text = "预览中：" + boundInfo.ViewName + "（" + NxHelper.AnchorNames[placeAnchor]
                    + "），位置不合适可直接拖动注释；点“确认放置”保留，点“取消预览”或 Esc 放弃。";
            }
            catch (Exception ex)
            {
                previewNote = null;
                btnPreview.Text = "预览落点";
                btnPlaceBelow.Text = "按落点放置";
                btnPlaceBelow.Accent = false;
                lblStatus.Text = "预览失败：" + ex.Message;
                MessageBox.Show("预览失败：" + ex.Message, "注释助手",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>确认保留预览的注释</summary>
        private void ConfirmPreview()
        {
            if (previewNote == null) return;
            previewNote = null;
            btnPreview.Text = "预览落点";
            btnPlaceBelow.Text = "按落点放置";
            btnPlaceBelow.Accent = false;
            lblStatus.Text = "已按预览位置放置：" + boundInfo.ViewName + "（" + NxHelper.AnchorNames[placeAnchor] + "）";
        }

        /// <summary>
        /// 预览已经开着时，改条目/改九点/换视图：直接换一条新的预览注释（删旧建新）。
        /// 只挪 AnnotationOrigin 的话 NX 经常不重画，要刷新整个视图才动；
        /// 新建的注释一定会显示在新位置，速度快，也不用刷视图。
        /// </summary>
        private void RefreshPreview()
        {
            if (previewNote == null)
            {
                UpdateDebugOverlay();
                return;
            }

            NoteItem item = SelectedItem();
            if (item == null || boundView == null || boundInfo == null)
            {
                CancelPreview(false);
                return;
            }

            try
            {
                string text = Placeholders.Apply(item.Text, boundInfo);
                string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                Point3d origin;

                NXOpen.Annotations.Note old = previewNote;
                previewNote = null;
                DeleteNoteQuietly(old);

                previewNote = CreatePlaceNote(lines, out origin);
                btnPreview.Text = "取消预览";
                btnPlaceBelow.Text = "确认放置";
                btnPlaceBelow.Accent = true;
                UpdateDebugOverlay();

                lblStatus.Text = "预览已更新：" + boundInfo.ViewName + "（" + NxHelper.AnchorNames[placeAnchor]
                    + " / " + NxHelper.AnchorNames[noteAnchor] + "），原点 "
                    + origin.X.ToString("F1") + "," + origin.Y.ToString("F1") + "；可拖动微调后确认。";
            }
            catch (Exception ex)
            {
                CancelPreview(false);
                lblStatus.Text = "预览更新失败，已取消：" + ex.Message;
            }
        }

        /// <summary>删预览注释：先确认对象还在、清掉选择，再删；任何异常都不往外抛</summary>
        private static void DeleteNoteQuietly(NXOpen.Annotations.Note note)
        {
            if (note == null) return;

            try
            {
                NXOpen.TaggedObject alive = null;
                try { alive = NXOpen.Utilities.NXObjectManager.Get(note.Tag); } catch { }
                if (alive == null) return;

                try { UI.GetUI().SelectionManager.ClearGlobalSelectionList(); } catch { }
                UFSession uf = UFSession.GetUFSession();
                uf.Obj.DeleteObject(note.Tag);
            }
            catch
            {
            }
        }

        /// <summary>取消预览：把刚才那条注释删掉，按钮恢复成“预览落点”</summary>
        private void CancelPreview(bool updateStatus)
        {
            if (previewNote == null)
            {
                if (btnPreview != null) btnPreview.Text = "预览落点";
                if (btnPlaceBelow != null)
                {
                    btnPlaceBelow.Text = "按落点放置";
                    btnPlaceBelow.Accent = false;
                }
                return;
            }

            DeleteNoteQuietly(previewNote);
            previewNote = null;
            if (btnPreview != null) btnPreview.Text = "预览落点";
            if (btnPlaceBelow != null)
            {
                btnPlaceBelow.Text = "按落点放置";
                btnPlaceBelow.Accent = false;
            }
            if (updateStatus) lblStatus.Text = "已取消预览。";
            UpdateDebugOverlay();
        }

        private void PlaceBelowViewClicked(object sender, EventArgs e)
        {
            NoteItem item = SelectedItem();
            if (item == null)
            {
                lblStatus.Text = "先在左边选一条注释。";
                return;
            }

            // 多选视图：不点屏幕位置，按每个视图各自的落点批量放
            List<DraftingView> batchViews = NxHelper.GetSelectedViews();
            if (batchViews.Count > 1)
            {
                BatchPlace(item, batchViews);
                return;
            }

            // 正在预览时，按“按落点放置”就当作确认，不再重复放一条
            if (previewNote != null)
            {
                ConfirmPreview();
                return;
            }

            if (boundView == null)
            {
                lblStatus.Text = "先按“取选中视图”绑定一个视图，再按落点放置。";
                return;
            }
            if (!NxHelper.HasDrawingSheet())
            {
                MessageBox.Show("请先进入【制图】模块并打开一张图纸页，再插入注释。",
                    "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                string text = Placeholders.Apply(item.Text, boundInfo);
                string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

                Point3d origin;
                NxHelper.CreateNoteAtViewAnchor(boundView, lines, placeAnchor, noteAnchor,
                    gapMm, offsetX, offsetY, out origin);
                lblStatus.Text = "已放到 " + boundInfo.ViewName + "（" + NxHelper.AnchorNames[placeAnchor] + "）：" + item.Caption;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "插入失败：" + ex.Message;
                MessageBox.Show("插入失败：" + ex.Message, "注释助手",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>面板右上角显示当前部件名和图纸名，顺便刷新一次可用占位符</summary>
        private void UpdatePartInfo()
        {
            try
            {
                Part work = NxHelper.WorkPart;
                if (work == null)
                {
                    lblPart.Text = "未打开部件";
                    return;
                }

                string leaf = "";
                try { leaf = work.Leaf; } catch { }

                string info = "当前：" + leaf;
                string sheet = Placeholders.SheetName(work);
                if (!string.IsNullOrEmpty(sheet))
                {
                    info += "  /  图纸：" + sheet;
                }
                lblPart.Text = info;
            }
            catch
            {
                lblPart.Text = "";
            }
        }

        private NoteItem SelectedItem()
        {
            int index = lstItems.SelectedIndex;
            List<NoteItem> items = CurrentItems;
            if (index < 0 || index >= items.Count) return null;
            return items[index];
        }

        private void InsertClicked(object sender, EventArgs e)
        {
            NoteItem item = SelectedItem();
            if (item == null) return;

            // 先把多选视图记下来：取消预览会清空 NX 的全局选择
            List<DraftingView> batchViews = NxHelper.GetSelectedViews();

            // 手动点位置插入时，未确认的预览就不要了
            if (previewNote != null) CancelPreview(false);

            if (!NxHelper.HasDrawingSheet())
            {
                MessageBox.Show("请先进入【制图】模块并打开一张图纸页，再插入注释。",
                    "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // 多选视图：直接按每个视图的落点批量写入，不再让用户点单个位置
            if (batchViews.Count > 1)
            {
                BatchPlace(item, batchViews);
                return;
            }

            Hide();
            try
            {
                Point3d origin;
                NXOpen.View hitView;
                if (!NxHelper.PickPoint(out origin, out hitView))
                {
                    lblStatus.Text = "已取消插入。";
                    return;
                }

                // 点在某个视图里、又还没手动绑过视图，就顺手把这个视图认下来
                DraftingView hitDrafting = hitView as DraftingView;
                if (boundView == null && hitDrafting != null)
                {
                    BindView(hitDrafting, false);
                }

                string text = Placeholders.Apply(item.Text, boundInfo);
                string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

                // 点的位置是“注释框体上的锚点”：先建临时注释量真实宽高，再精确对齐；
                // 不同字数、不同字高的模板都能自适应。
                origin = new Point3d(origin.X + offsetX, origin.Y + offsetY, origin.Z);
                NxHelper.CreateNoteAtAnchor(lines, origin, noteAnchor);

                string suffix = (boundInfo != null && boundInfo.IsBound) ? "（" + boundInfo.ViewName + "）" : "";
                lblStatus.Text = "已插入：" + item.Caption + suffix;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "插入失败：" + ex.Message;
                MessageBox.Show("插入失败：" + ex.Message, "注释助手",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Show();
                Activate();
                UpdatePartInfo();
                UpdateViewInfo();
            }
        }

        private void BatchPlace(NoteItem item, List<DraftingView> views)
        {
            if (item == null || views == null || views.Count < 2) return;

            if (!NxHelper.HasDrawingSheet())
            {
                MessageBox.Show("请先进入【制图】模块并打开一张图纸页，再插入注释。",
                    "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (previewNote != null) CancelPreview(false);

            int ok = 0;
            List<string> errors = new List<string>();
            for (int i = 0; i < views.Count; i++)
            {
                DraftingView view = views[i];
                string viewName = "";
                try { viewName = view.Name; } catch { }

                try
                {
                    ViewPartInfo info = NxHelper.ResolveView(view);
                    if (info == null)
                    {
                        info = new ViewPartInfo();
                        info.ViewName = viewName;
                    }

                    string text = Placeholders.Apply(item.Text, info);
                    string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

                    Point3d origin;
                    NxHelper.CreateNoteAtViewAnchor(view, lines, placeAnchor, noteAnchor,
                        gapMm, offsetX, offsetY, out origin);
                    ok++;
                }
                catch (Exception ex)
                {
                    errors.Add((string.IsNullOrEmpty(viewName) ? "第" + (i + 1) + "个视图" : viewName)
                        + "：" + ex.Message);
                }
            }

            try
            {
                Part work = NxHelper.WorkPart;
                if (work != null) work.Views.Refresh();
            }
            catch
            {
            }

            string msg = "已批量写入 " + ok + "/" + views.Count + " 个视图";
            if (errors.Count > 0)
            {
                msg += "，失败 " + errors.Count + " 个：" + errors[0];
                if (errors.Count > 1) msg += " 等";
            }
            lblStatus.Text = msg;
            UpdateViewInfo();
        }

        private void CopyClicked(object sender, EventArgs e)
        {
            NoteItem item = SelectedItem();
            if (item == null) return;
            try
            {
                Clipboard.SetText(Placeholders.Apply(item.Text, boundInfo));
                lblStatus.Text = "已复制到剪贴板。";
            }
            catch (Exception ex)
            {
                lblStatus.Text = "复制失败：" + ex.Message;
            }
        }

        private void EditClicked(object sender, EventArgs e)
        {
            try
            {
                if (!File.Exists(templatePath))
                {
                    TemplateStore.LoadOrCreate(templatePath);
                }
                System.Diagnostics.Process.Start("notepad.exe", "\"" + templatePath + "\"");
                lblStatus.Text = "改完保存后在面板点“重新加载”。";
            }
            catch (Exception ex)
            {
                lblStatus.Text = "打开模板失败：" + ex.Message;
            }
        }

        private void ReloadClicked(object sender, EventArgs e)
        {
            string keepCategory = cboCategory.Text;
            string keepItem = lstItems.Text;

            LoadTemplates();

            for (int i = 0; i < cboCategory.Items.Count; i++)
            {
                if (Convert.ToString(cboCategory.Items[i]) == keepCategory)
                {
                    cboCategory.SelectedIndex = i;
                    break;
                }
            }
            for (int i = 0; i < lstItems.Items.Count; i++)
            {
                if (Convert.ToString(lstItems.Items[i]) == keepItem)
                {
                    lstItems.SelectedIndex = i;
                    break;
                }
            }
            lblStatus.Text = "模板已重新加载：" + templatePath;
        }

        private void TopMostChanged(object sender, EventArgs e)
        {
            TopMost = chkTopMost.Checked;
        }

        private void CloseClicked(object sender, EventArgs e)
        {
            Close();
        }

        private void FormKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.Enter)
            {
                InsertClicked(this, EventArgs.Empty);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                if (previewNote != null)
                {
                    CancelPreview(true);
                    e.Handled = true;
                    return;
                }
                Close();
            }
        }
    }

    /// <summary>
    /// “这张视图对应哪个零件”的选择框：列出图纸引用的装配里的零件，
    /// 也可以直接手填零件名。装配图纸里 NX 不在视图上记零件归属，这里指定最省事；
    /// 列表读不到（或想按视图里的实际图形认）时，还可以切到“在视图里点实体”。
    /// </summary>
    public class PartPickForm : Form
    {
        public PartChoice Selected = null;
        public string TypedName = "";
        public bool PointPick = false;

        private ListBox lstParts;
        private TextBox txtName;

        public PartPickForm(string viewName, string drawingName, List<PartChoice> parts)
        {
            Text = "选这张视图对应的零件";
            Icon = PluginIcon.Load(TemplateStore.BaseDirOverride, "nx_note_32");
            ClientSize = new Size(520, 500);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            Font = new Font("Microsoft YaHei", 9f);
            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;

            string head = "视图 " + viewName + " 没直接挂到零件上（现在取到的是图纸名 " + drawingName + "）。\n";
            if (parts.Count == 0)
            {
                head += "没从装配树里读到零件，直接在下面填零件名就行。";
            }
            else
            {
                head += "选一条，或者直接在下面填零件名：";
            }

            Label lbl = new Label();
            lbl.SetBounds(14, 12, 492, 44);
            lbl.Text = head;
            lbl.ForeColor = UiTheme.Text;
            Controls.Add(lbl);

            lstParts = new ListBox();
            lstParts.SetBounds(14, 58, 492, 220);
            lstParts.IntegralHeight = false;
            lstParts.HorizontalScrollbar = true;
            lstParts.BorderStyle = BorderStyle.FixedSingle;
            lstParts.BackColor = UiTheme.Card;
            lstParts.ForeColor = UiTheme.Text;
            for (int i = 0; i < parts.Count; i++)
            {
                lstParts.Items.Add(parts[i]);
            }
            if (lstParts.Items.Count > 0) lstParts.SelectedIndex = 0;
            lstParts.DoubleClick += new EventHandler(AcceptClicked);
            lstParts.SelectedIndexChanged += new EventHandler(PartSelected);
            Controls.Add(lstParts);

            Label lblName = new Label();
            lblName.SetBounds(14, 288, 492, 20);
            lblName.Text = "零件名（不用写 .prt）：";
            lblName.ForeColor = UiTheme.Text;
            Controls.Add(lblName);

            txtName = new TextBox();
            txtName.SetBounds(14, 310, 492, 24);
            txtName.BorderStyle = BorderStyle.FixedSingle;
            txtName.BackColor = UiTheme.Card;
            txtName.ForeColor = UiTheme.Text;
            if (lstParts.Items.Count > 0)
            {
                PartChoice first = lstParts.Items[0] as PartChoice;
                if (first != null) txtName.Text = first.PartFile;
            }
            Controls.Add(txtName);

            Label lblHint = new Label();
            lblHint.SetBounds(14, 340, 492, 40);
            lblHint.ForeColor = UiTheme.SubText;
            lblHint.Text = "这里填什么，{文件名} 就换成什么；从列表点一条会自动填进来。\n" +
                           "看不准的话可以点左下角，在视图里点该零件的一条线。";
            Controls.Add(lblHint);

            RoundButton btnPoint = new RoundButton();
            btnPoint.Text = "在视图里点实体";
            btnPoint.SetBounds(14, 448, 140, 30);
            btnPoint.Click += new EventHandler(PointClicked);
            Controls.Add(btnPoint);

            RoundButton btnOk = new RoundButton();
            btnOk.Text = "确定";
            btnOk.Accent = true;
            btnOk.SetBounds(330, 448, 80, 30);
            btnOk.Click += new EventHandler(AcceptClicked);
            Controls.Add(btnOk);

            RoundButton btnCancel = new RoundButton();
            btnCancel.Text = "取消";
            btnCancel.SetBounds(420, 448, 86, 30);
            btnCancel.DialogResult = DialogResult.Cancel;
            Controls.Add(btnCancel);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private void PartSelected(object sender, EventArgs e)
        {
            PartChoice choice = lstParts.SelectedItem as PartChoice;
            if (choice != null) txtName.Text = choice.PartFile;
        }

        private void AcceptClicked(object sender, EventArgs e)
        {
            string typed = txtName.Text.Trim();
            if (typed.EndsWith(".prt", StringComparison.OrdinalIgnoreCase))
            {
                typed = typed.Substring(0, typed.Length - 4).Trim();
            }

            Selected = lstParts.SelectedItem as PartChoice;

            // 手填的名字优先；没填就用列表里选中的那条
            if (!string.IsNullOrEmpty(typed))
            {
                if (Selected != null && Selected.PartFile == typed)
                {
                    TypedName = "";
                }
                else
                {
                    TypedName = typed;
                }
                DialogResult = DialogResult.OK;
                return;
            }

            if (Selected != null)
            {
                DialogResult = DialogResult.OK;
            }
        }

        private void PointClicked(object sender, EventArgs e)
        {
            PointPick = true;
            DialogResult = DialogResult.OK;
        }
    }
}




