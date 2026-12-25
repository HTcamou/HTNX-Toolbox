//=====================================================================
//  HTNX工具箱 —— 快速视图（六面视图快速布置）
//  识别范围固定为当前图纸对应的装配体：
//    1) 现场按图纸默认比例临时创建六个方向的基本视图，量出真实视图尺寸并换算绝对比例；
//    2) 主视图单选、六面视图勾选分开选择（两侧均为六视图展开布局），内容预览仅渲染主视图真实内容；
//    3) 默认间距 0（贴最近），第一角/第三角按图纸设置自动摆放；
//    4) 比例分子:分母都可调（默认 1:1），放不下时提示调整比例或减少视图。
//=====================================================================
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.Drawings;
using NXOpen.UF;

namespace NoteTool.Core
{
    /// <summary>快速视图面板入口（由 QuickViewTool.dll 反射调用）</summary>
    public static class QuickViewCoreEntry
    {
        public static Form CreateForm(string baseDir)
        {
            QuickViewForm.IconBaseDir = baseDir;
            return new QuickViewForm();
        }
    }

    /// <summary>六个基本方向（顺序与建模视图 Front/Back/Left/Right/Top/Bottom 对应）</summary>
    public enum QuickFace
    {
        Front = 0,
        Back = 1,
        Left = 2,
        Right = 3,
        Top = 4,
        Bottom = 5
    }

    public class QuickFaceSize
    {
        public double Width = 0.0;
        public double Height = 0.0;

        // NX 视图边框在外形外还有一圈固定边距（约 12.7 mm，不随比例缩小）。
        // Width/Height 是图纸默认比例下的真实边框；换算 1:N 的真实边框请用 QuickViewEngine.取槽位尺寸。
        public double BorderPadW = 12.7;
        public double BorderPadH = 12.7;

        public double WidthAt(double scaleDenom, double sheetDefaultScale = 1.0)
        {
            double d = scaleDenom <= 0.0000001 ? 1.0 : scaleDenom;
            double s0 = sheetDefaultScale <= 0.0000001 ? 1.0 : sheetDefaultScale;
            return BorderPadW + (Width - BorderPadW) / s0 / d;
        }

        public double HeightAt(double scaleDenom, double sheetDefaultScale = 1.0)
        {
            double d = scaleDenom <= 0.0000001 ? 1.0 : scaleDenom;
            double s0 = sheetDefaultScale <= 0.0000001 ? 1.0 : sheetDefaultScale;
            return BorderPadH + (Height - BorderPadH) / s0 / d;
        }
    }

    /// <summary>识别对象：整个装配体，或装配体里的某一个零件</summary>
    public class QuickViewPartOption
    {
        public string Key = "";          // ""=整个装配体；否则为组件零件文件名
        public string DisplayName = "";
        public string ShortName = "";
        public int Depth = 0;
    }

    /// <summary>一次“识别当前装配体”的结果：装配信息 + 六个方向在默认比例下的视图尺寸</summary>
    public class QuickViewMeasure
    {
        public bool Valid = false;
        public string Error = "";
        public double DefaultScale = 0.0;
        public bool FirstAngle = true;
        public double BorderPadW = 12.7;
        public double BorderPadH = 12.7;
        // 模型外形沿世界 X/Y/Z 的真实尺寸（模型单位，不含视图边框固定边距），用来算非主方向投影的旋转后宽高
        public double AxisExtentX = 0.0;
        public double AxisExtentY = 0.0;
        public double AxisExtentZ = 0.0;
        public QuickFaceSize[] Faces = new QuickFaceSize[6];
        public double[][] FrameR = new double[6][];
        public double[][] FrameU = new double[6][];
        public double[][] FrameV = new double[6][];

        public string WorkName = "";
        public string AssemblyName = "";
        public bool IsAssembly = false;
        public int ComponentCount = 0;

        public List<QuickViewPartOption> PartOptions = new List<QuickViewPartOption>();
        public string SelectedPartName = "";
        public string SelectedPartLabel = "";
        public int PartOptionCount = 0;

        public string SheetName = "";
        public double SheetLength = 0.0;
        public double SheetHeight = 0.0;
    }

    /// <summary>一个待布置视图的位置：Slot 0=主视图 1=上 2=下 3=左 4=右 5=最右（主视图对面那个视图）</summary>
    public class QuickViewSlot
    {
        public QuickFace Face;
        public int Slot = 0;
        public bool Selected = false;
        public double X = 0.0;
        public double Y = 0.0;
        public double Width = 0.0;
        public double Height = 0.0;
    }

    public class QuickBuildResult
    {
        public bool Success = false;
        public string Message = "";
        public int ViewCount = 0;
        public double Scale = 0.0;
        public double UsedWidth = 0.0;
        public double UsedHeight = 0.0;
        public double MainCenterX = 0.0;
        public double MainCenterY = 0.0;
        public DraftingView[] ViewsByFace = new DraftingView[6];
        public List<DraftingView> CreatedViews = new List<DraftingView>();
    }

    /// <summary>
    /// 快速视图核心算法：识别尺寸、算布局、生成视图。
    /// 预览和真正生成共用 计算布局，保证“预览看到的就是生成出来的”。
    /// </summary>
    public static class QuickViewEngine
    {
        public static readonly string[] FaceKeys = new string[] { "Front", "Back", "Left", "Right", "Top", "Bottom" };
        public static readonly string[] FaceNames = new string[] { "前视图", "后视图", "左视图", "右视图", "俯视图", "仰视图" };

        /// <summary>把比例分子:分母格式化成界面文字（如 1:1、2:1、1:2.5）。</summary>
        public static string 格式化比例(double 分子, double 分母)
        {
            if (分子 <= 0.0000001) 分子 = 1.0;
            if (分母 <= 0.0000001) 分母 = 1.0;
            return 分子.ToString("0.##", CultureInfo.InvariantCulture) + ":" + 分母.ToString("0.##", CultureInfo.InvariantCulture);
        }

        /// <summary>把分子:分母换算成缩小倍数（1/缩放比例 = 分母/分子），供尺寸与比例计算使用。</summary>
        public static double 比例转缩小倍数(double 分子, double 分母)
        {
            if (分子 <= 0.0000001) 分子 = 1.0;
            if (分母 <= 0.0000001) 分母 = 1.0;
            return 分母 / 分子;
        }

        // 各方向建模视图的 Z 轴（视线方向），用来把“放在上/下/左/右”的投影反查成哪个面。
        private static readonly double[][] CanonicalZ = new double[][]
        {
            new double[] { 0.0, -1.0, 0.0 },   // Front
            new double[] { 0.0, 1.0, 0.0 },    // Back
            new double[] { -1.0, 0.0, 0.0 },   // Left
            new double[] { 1.0, 0.0, 0.0 },    // Right
            new double[] { 0.0, 0.0, 1.0 },    // Top
            new double[] { 0.0, 0.0, -1.0 }    // Bottom
        };

        //-----------------------------------------------------------------
        //  识别：当前图纸 / 当前装配体 / 六个方向真实视图尺寸
        //-----------------------------------------------------------------
        public static bool 识别当前装配体(out QuickViewMeasure m结果)
        {
            return 识别当前装配体("", out m结果);
        }

        public static bool 识别当前装配体(string s指定零件文件, out QuickViewMeasure m结果)
        {
            m结果 = new QuickViewMeasure();
            try
            {
                Part work = NxHelper.WorkPart;
                if (work == null)
                {
                    m结果.Error = "未打开部件。";
                    return false;
                }
                m结果.WorkName = work.Leaf;

                DrawingSheet sheet = null;
                try { sheet = work.DrawingSheets.CurrentDrawingSheet; }
                catch { }
                if (sheet == null || string.IsNullOrEmpty(sheet.Name))
                {
                    m结果.Error = "当前不在图纸页：请先进入制图模块并打开一张图纸。";
                    return false;
                }

                m结果.SheetName = sheet.Name;
                m结果.SheetLength = sheet.Length;
                m结果.SheetHeight = sheet.Height;
                m结果.FirstAngle = (sheet.ProjectionAngle == DrawingSheet.ProjectionAngleType.FirstAngle);

                try { Session.GetSession().ApplicationSwitchImmediate("UG_APP_DRAFTING"); }
                catch { }

                读取装配信息(work, m结果);
                确定识别对象(m结果, s指定零件文件);

                for (int i = 0; i < 6; i++)
                {
                    ModelingView mv = null;
                    try { mv = work.ModelingViews.FindObject(FaceKeys[i]); }
                    catch { }
                    if (mv == null)
                    {
                        m结果.Error = "缺少模型视图：" + FaceKeys[i] + "，无法识别" + FaceNames[i] + "。";
                        return false;
                    }

                    try
                    {
                        Matrix3x3 mx = mv.Matrix;
                        m结果.FrameR[i] = new double[] { mx.Xx, mx.Xy, mx.Xz };
                        m结果.FrameU[i] = new double[] { mx.Yx, mx.Yy, mx.Yz };
                        m结果.FrameV[i] = new double[] { mx.Zx, mx.Zy, mx.Zz };
                    }
                    catch
                    {
                        m结果.FrameR[i] = new double[] { 1.0, 0.0, 0.0 };
                        m结果.FrameU[i] = new double[] { 0.0, 0.0, 1.0 };
                        m结果.FrameV[i] = CanonicalZ[i];
                    }

                    double w0, h0, s0;
                    string err;
                    // 先按图纸默认比例测六个方向的真实边框；DefaultScale 记录图纸默认比例，
                    // 后续 1:N 的尺寸与视图比例都以它为基准换算成绝对比例。
                    if (!测量单个方向(work, sheet, mv, 1.0, m结果.SelectedPartName, out w0, out h0, out s0, out err))
                    {
                        m结果.Error = err;
                        return false;
                    }
                    if (i == 0) m结果.DefaultScale = s0;
                    m结果.Faces[i] = new QuickFaceSize();
                    m结果.Faces[i].Width = w0;
                    m结果.Faces[i].Height = h0;
                }

                // 量一圈 1:10 的小样，算出视图边框自带的固定边距（不随比例缩放）
                {
                    ModelingView mv0 = work.ModelingViews.FindObject(FaceKeys[0]);
                    double w10, h10, s10;
                    string err;
                    if (mv0 != null && 测量单个方向(work, sheet, mv0, 10.0, m结果.SelectedPartName, out w10, out h10, out s10, out err))
                    {
                        double padW = (10.0 * w10 - m结果.Faces[0].Width) / 9.0;
                        double padH = (10.0 * h10 - m结果.Faces[0].Height) / 9.0;
                        if (padW >= 0.0 && padW <= m结果.Faces[0].Width * 0.5) m结果.BorderPadW = padW;
                        if (padH >= 0.0 && padH <= m结果.Faces[0].Height * 0.5) m结果.BorderPadH = padH;
                    }
                }
                for (int i = 0; i < 6; i++)
                {
                    m结果.Faces[i].BorderPadW = m结果.BorderPadW;
                    m结果.Faces[i].BorderPadH = m结果.BorderPadH;
                }
                // 由六个标准方向 1:1 的外形尺寸推出世界 X/Y/Z 三个轴向的外形尺寸；
                // 主视图换成仰/俯/左/右时，投影视图会跟着主视图旋转 90°，预览和下料都要按旋转后的宽高算。
                计算世界轴外形(m结果);

                if (m结果.DefaultScale <= 0.0)
                {
                    try { m结果.DefaultScale = 1.0; } catch { }
                }
                m结果.Valid = true;
                return true;
            }
            catch (Exception ex)
            {
                m结果.Error = ex.Message;
                return false;
            }
        }

        /// <summary>临时创建一个基本视图量出真实边框，然后立刻删掉；denom 为比例 1:denom 的分母。</summary>
        private static bool 测量单个方向(Part work, DrawingSheet sheet, ModelingView mv, double denom, string s零件文件,
                                          out double w, out double h, out double scale, out string error)
        {
            w = h = 0.0;
            scale = 0.0;
            error = "";
            BaseViewBuilder bvb = null;
            BaseView temp = null;
            try
            {
                bvb = work.DraftingViews.CreateBaseViewBuilder(null);
                bvb.SelectModelView.SelectedView = mv;
                if (!string.IsNullOrEmpty(s零件文件))
                {
                    try { bvb.Style.ViewStyleBase.PartName = s零件文件; }
                    catch { }
                }
                if (denom <= 0.0000001) denom = 1.0;
                bvb.Scale.ScaleType = ViewScaleBuilder.Type.Ratio;
                bvb.Scale.Numerator = 1.0;
                bvb.Scale.Denominator = denom;
                Point3d pos = new Point3d(sheet.Length * 0.5, sheet.Height * 0.5, 0.0);
                bvb.Placement.Placement.SetValue(null, work.Views.WorkView, pos);
                temp = (BaseView)bvb.Commit();
                bvb.Destroy();
                bvb = null;

                double l, b, r, t;
                if (!取视图边框(temp, out l, out b, out r, out t))
                {
                    error = "无法读取" + (mv == null ? "" : mv.Name) + "的视图边框。";
                    return false;
                }
                w = r - l;
                h = t - b;
                scale = temp.Scale;
                return true;
            }
            catch (Exception ex)
            {
                error = "测量 " + (mv == null ? "" : mv.Name) + " 失败：" + ex.Message;
                return false;
            }
            finally
            {
                if (bvb != null) { try { bvb.Destroy(); } catch { } }
                if (temp != null) { try { sheet.SheetDraftingViews.DeleteView(temp); } catch { } }
            }
        }

        private static void 读取装配信息(Part work, QuickViewMeasure m)
        {
            m.PartOptions.Clear();
            m.PartOptionCount = 0;
            QuickViewPartOption optAll = new QuickViewPartOption();
            optAll.Key = "";
            optAll.ShortName = "整个装配体";
            m.PartOptions.Add(optAll);

            try
            {
                Component root = work.ComponentAssembly.RootComponent;
                if (root == null)
                {
                    m.IsAssembly = false;
                    m.AssemblyName = m.WorkName;
                    optAll.DisplayName = m.AssemblyName;
                    return;
                }
                Component[] top = root.GetChildren();
                Component big = null;
                int best = 0;
                for (int i = 0; i < top.Length; i++)
                {
                    int n = 0;
                    try { n = top[i].GetChildren().Length; }
                    catch { }
                    if (n > best)
                    {
                        best = n;
                        big = top[i];
                    }
                }
                if (big != null)
                {
                    m.IsAssembly = true;
                    m.AssemblyName = big.DisplayName;
                    m.ComponentCount = 统计组件(big);
                }
                else if (top.Length > 0)
                {
                    m.IsAssembly = true;
                    m.AssemblyName = m.WorkName;
                    m.ComponentCount = top.Length;
                }
                else
                {
                    m.IsAssembly = false;
                    m.AssemblyName = m.WorkName;
                }
                optAll.DisplayName = m.IsAssembly ? ("整个装配体 / " + m.AssemblyName) : ("当前部件 / " + m.AssemblyName);

                // 收集装配体里的所有叶子零件（按零件文件去重），供面板切换单零件视图
                HashSet<string> set已加 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                收集零件选项(root.GetChildren(), 1, m, set已加);
                m.PartOptionCount = Math.Max(0, m.PartOptions.Count - 1);

                // 同名短名称有冲突时，退回显示完整名称
                Dictionary<string, int> map短名 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < m.PartOptions.Count; i++)
                {
                    string sn = m.PartOptions[i].ShortName;
                    if (!map短名.ContainsKey(sn)) map短名[sn] = 0;
                    map短名[sn] = map短名[sn] + 1;
                }
                for (int i = 1; i < m.PartOptions.Count; i++)
                {
                    if (map短名[m.PartOptions[i].ShortName] > 1)
                        m.PartOptions[i].ShortName = m.PartOptions[i].DisplayName;
                }
            }
            catch
            {
                m.IsAssembly = false;
                m.AssemblyName = m.WorkName;
                optAll.DisplayName = m.AssemblyName;
            }
        }

        private static void 确定识别对象(QuickViewMeasure m, string s指定零件文件)
        {
            m.SelectedPartName = "";
            m.SelectedPartLabel = "";
            if (m.PartOptions == null || m.PartOptions.Count == 0) return;

            string sKey = s指定零件文件 == null ? "" : s指定零件文件.Trim();
            if (sKey.Length > 0)
            {
                for (int i = 1; i < m.PartOptions.Count; i++)
                {
                    if (string.Equals(m.PartOptions[i].Key, sKey, StringComparison.OrdinalIgnoreCase))
                    {
                        m.SelectedPartName = m.PartOptions[i].Key;
                        m.SelectedPartLabel = m.PartOptions[i].DisplayName;
                        return;
                    }
                }
            }
            m.SelectedPartLabel = m.PartOptions[0].DisplayName;
        }

        private static void 收集零件选项(Component[] arr组件, int i层级, QuickViewMeasure m, HashSet<string> set已加)
        {
            if (arr组件 == null) return;
            for (int i = 0; i < arr组件.Length; i++)
            {
                Component comp = arr组件[i];
                if (comp == null) continue;
                Component[] chs = null;
                try { chs = comp.GetChildren(); }
                catch { }
                if (chs != null && chs.Length > 0)
                {
                    收集零件选项(chs, i层级 + 1, m, set已加);
                    continue;
                }

                string sDisplay = "";
                try { sDisplay = comp.DisplayName; }
                catch { }
                if (string.IsNullOrEmpty(sDisplay)) continue;

                string sKey = "";
                try
                {
                    Part pp = comp.Prototype as Part;
                    if (pp != null)
                    {
                        try { sKey = Path.GetFileName(pp.FullPath); }
                        catch { }
                        if (string.IsNullOrEmpty(sKey)) sKey = pp.Leaf + ".prt";
                    }
                }
                catch { }
                if (string.IsNullOrEmpty(sKey)) sKey = sDisplay + ".prt";
                if (set已加.Contains(sKey)) continue;
                set已加.Add(sKey);

                QuickViewPartOption opt = new QuickViewPartOption();
                opt.Key = sKey;
                opt.DisplayName = sDisplay;
                opt.ShortName = sDisplay;
                opt.Depth = i层级;
                if (!string.IsNullOrEmpty(m.AssemblyName) && sDisplay.StartsWith(m.AssemblyName + " ", StringComparison.OrdinalIgnoreCase))
                {
                    string s短 = sDisplay.Substring(m.AssemblyName.Length + 1).Trim();
                    if (s短.Length > 0) opt.ShortName = s短;
                }
                m.PartOptions.Add(opt);
            }
        }

        private static int 统计组件(Component comp)
        {
            int n = 0;
            try
            {
                Component[] chs = comp.GetChildren();
                for (int i = 0; i < chs.Length; i++)
                {
                    n += 1 + 统计组件(chs[i]);
                }
            }
            catch
            {
            }
            return n;
        }

        //-----------------------------------------------------------------
        //  朝向尺寸（解决主视图不是前视图时，投影视图旋转 90° 的宽高）
        //-----------------------------------------------------------------
        private static double 平均正数(double[] arr)
        {
            double sum = 0.0;
            int n = 0;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] > 0.01) { sum += arr[i]; n++; }
            }
            return n > 0 ? sum / n : 0.0;
        }

        private static void 计算世界轴外形(QuickViewMeasure m)
        {
            double padW = m.BorderPadW;
            double padH = m.BorderPadH;
            // Faces 里的宽高是在图纸默认比例（DefaultScale，通常约 1:9.63）下测出来的，
            // 减去固定边距后要除以 DefaultScale 才是模型真实外形（mm，1:1）。
            double s0 = m.DefaultScale > 0.0000001 ? m.DefaultScale : 1.0;
            // 参考标准模型视图矩阵：Front/Back 宽沿 X、高沿 Z；Left/Right 宽沿 Y、高沿 Z；Top/Bottom 宽沿 X、高沿 Y。
            m.AxisExtentX = 平均正数(new double[]
            {
                m.Faces[0].Width - padW, m.Faces[1].Width - padW,
                m.Faces[4].Width - padW, m.Faces[5].Width - padW
            }) / s0;
            m.AxisExtentY = 平均正数(new double[]
            {
                m.Faces[2].Width - padW, m.Faces[3].Width - padW,
                m.Faces[4].Height - padH, m.Faces[5].Height - padH
            }) / s0;
            m.AxisExtentZ = 平均正数(new double[]
            {
                m.Faces[0].Height - padH, m.Faces[1].Height - padH,
                m.Faces[2].Height - padH, m.Faces[3].Height - padH
            }) / s0;
            if (m.AxisExtentX <= 0.0) m.AxisExtentX = Math.Max(0.0, (m.Faces[0].Width - padW) / s0);
            if (m.AxisExtentY <= 0.0) m.AxisExtentY = Math.Max(0.0, (m.Faces[2].Width - padW) / s0);
            if (m.AxisExtentZ <= 0.0) m.AxisExtentZ = Math.Max(0.0, (m.Faces[0].Height - padH) / s0);
        }

        public static int[] 取槽位面表(QuickViewMeasure m, QuickFace main)
        {
            int mi = (int)main;
            double[] R = m.FrameR[mi];
            double[] U = m.FrameU[mi];
            double sign = m.FirstAngle ? -1.0 : 1.0;

            // 第一角：放在主视图上方的，是从“下方”看（Z=-U）；放右侧的是从“右方”看（Z=-R）。
            int fUp = 匹配面(缩放向量(U, sign));
            int fDown = 匹配面(缩放向量(U, -sign));
            int fRight = 匹配面(缩放向量(R, sign));
            int fLeft = 匹配面(缩放向量(R, -sign));
            int fOpp = 找对面(mi, fUp, fDown, fLeft, fRight);

            int[] slotFace = new int[6];
            slotFace[0] = mi;
            slotFace[1] = fUp;
            slotFace[2] = fDown;
            slotFace[3] = fLeft;
            slotFace[4] = fRight;
            slotFace[5] = fOpp;
            return slotFace;
        }

        private static double 向量方向范围(QuickViewMeasure m, double[] v)
        {
            double ax = Math.Abs(v[0]), ay = Math.Abs(v[1]), az = Math.Abs(v[2]);
            return ax * m.AxisExtentX + ay * m.AxisExtentY + az * m.AxisExtentZ;
        }

        /// <summary>某个槽位（0主 1上 2下 3左 4右 5对面）在比例 1:denom 下的真实边框宽高。</summary>
        public static void 取槽位尺寸(QuickViewMeasure m, QuickFace main, int slot, double denom,
                                       out double w, out double h)
        {
            if (denom <= 0.0000001) denom = 1.0;
            int mi = (int)main;
            double[] R = m.FrameR[mi];
            double[] U = m.FrameU[mi];
            double[] V = m.FrameV[mi];
            double[] H, Vv;
            if (slot == 0 || slot == 5)
            {
                // 主视图与对面视图：横向沿主视图 R，竖向沿主视图 U
                H = R; Vv = U;
            }
            else if (slot == 1 || slot == 2)
            {
                // 上下投影：横向沿主视图 R，竖向沿主视图视线反向 V（景深展开）
                H = R; Vv = V;
            }
            else
            {
                // 左右投影：横向沿主视图景深 V，竖向保持主视图 U
                H = V; Vv = U;
            }
            w = m.BorderPadW + 向量方向范围(m, H) / denom;
            h = m.BorderPadH + 向量方向范围(m, Vv) / denom;
        }

        //-----------------------------------------------------------------
        //  布局
        //-----------------------------------------------------------------
        public static List<QuickViewSlot> 计算布局(QuickViewMeasure m, QuickFace main, bool[] selected,
                                                    double gap, double denom, out double usedW, out double usedH)
        {
            double[] w = new double[6];
            double[] h = new double[6];
            int[] slotFace = 取槽位面表(m, main);
            for (int s = 0; s < 6; s++)
            {
                int fi = slotFace[s];
                取槽位尺寸(m, main, s, denom, out w[fi], out h[fi]);
            }
            return 计算布局核心(m, main, selected, gap, w, h, out usedW, out usedH);
        }

        /// <summary>按当前比例判断是否能放进图幅（四周留 margin）。</summary>
        public static bool 能放下(QuickViewMeasure m, QuickFace main, bool[] selected, double gap, double denom,
                                  double margin, out double usedW, out double usedH)
        {
            计算布局(m, main, selected, gap, denom, out usedW, out usedH);
            return (usedW <= m.SheetLength - margin * 2.0 && usedH <= m.SheetHeight - margin * 2.0);
        }

        private static List<QuickViewSlot> 计算布局核心(QuickViewMeasure m, QuickFace main, bool[] selected,
                                                          double gap, double[] w, double[] h,
                                                          out double usedW, out double usedH)
        {
            int mi = (int)main;
            double[] R = m.FrameR[mi];
            double[] U = m.FrameU[mi];
            double sign = m.FirstAngle ? -1.0 : 1.0;

            // 第一角：放在主视图上方的，是从“下方”看（Z=-U）；放右侧的是从“右方”看（Z=-R）。
            int fUp = 匹配面(缩放向量(U, sign));
            int fDown = 匹配面(缩放向量(U, -sign));
            int fRight = 匹配面(缩放向量(R, sign));
            int fLeft = 匹配面(缩放向量(R, -sign));
            int fOpp = 找对面(mi, fUp, fDown, fLeft, fRight);

            int[] slotFace = new int[6];
            slotFace[0] = mi;
            slotFace[1] = fUp;
            slotFace[2] = fDown;
            slotFace[3] = fLeft;
            slotFace[4] = fRight;
            slotFace[5] = fOpp;

            bool[] slotSel = new bool[6];
            for (int s = 0; s < 6; s++)
            {
                int fi = slotFace[s];
                slotSel[s] = (fi == mi) || (selected != null && selected[fi]);
            }

            double[] lx = new double[6];
            double[] ly = new double[6];
            // 主视图在 (0,0)
            lx[0] = 0.0; ly[0] = 0.0;
            lx[1] = 0.0; ly[1] = h[mi] * 0.5 + gap + h[fUp] * 0.5;
            lx[2] = 0.0; ly[2] = -(h[mi] * 0.5 + gap + h[fDown] * 0.5);
            lx[3] = -(w[mi] * 0.5 + gap + w[fLeft] * 0.5); ly[3] = 0.0;
            lx[4] = w[mi] * 0.5 + gap + w[fRight] * 0.5; ly[4] = 0.0;

            // 主视图对面的视图：放在“右槽视图”的右边；右槽视图没勾选时直接贴在主视图右边。
            double xFar = w[mi] * 0.5 + gap;
            if (slotSel[4]) xFar += w[fRight] + gap;
            lx[5] = xFar + w[fOpp] * 0.5; ly[5] = 0.0;

            double minX = 1e18, minY = 1e18, maxX = -1e18, maxY = -1e18;
            for (int s = 0; s < 6; s++)
            {
                if (!slotSel[s]) continue;
                int fi = slotFace[s];
                double l = lx[s] - w[fi] * 0.5;
                double r = lx[s] + w[fi] * 0.5;
                double b = ly[s] - h[fi] * 0.5;
                double t = ly[s] + h[fi] * 0.5;
                if (l < minX) minX = l;
                if (r > maxX) maxX = r;
                if (b < minY) minY = b;
                if (t > maxY) maxY = t;
            }
            if (minX > maxX) { minX = -w[mi] * 0.5; maxX = w[mi] * 0.5; minY = -h[mi] * 0.5; maxY = h[mi] * 0.5; }

            usedW = maxX - minX;
            usedH = maxY - minY;

            // 整组视图居中放到图纸中央
            double offX = m.SheetLength * 0.5 - (minX + maxX) * 0.5;
            double offY = m.SheetHeight * 0.5 - (minY + maxY) * 0.5;

            List<QuickViewSlot> list = new List<QuickViewSlot>();
            for (int s = 0; s < 6; s++)
            {
                int fi = slotFace[s];
                QuickViewSlot slot = new QuickViewSlot();
                slot.Face = (QuickFace)fi;
                slot.Slot = s;
                slot.Selected = slotSel[s];
                slot.Width = w[fi];
                slot.Height = h[fi];
                slot.X = lx[s] + offX;
                slot.Y = ly[s] + offY;
                list.Add(slot);
            }
            return list;
        }

        /// <summary>
        /// 把整组视图平移，使主视图中心落在指定图纸坐标；并自动夹紧到图幅内（四周留 margin）。
        /// </summary>
        public static List<QuickViewSlot> 按主视图中心移动(List<QuickViewSlot> list, double 目标主视图X, double 目标主视图Y,
                                                          double sheetLen, double sheetH, double margin,
                                                          out double 实际主视图X, out double 实际主视图Y)
        {
            实际主视图X = 目标主视图X;
            实际主视图Y = 目标主视图Y;
            if (list == null || list.Count == 0) return list;

            QuickViewSlot sMain = 找槽(list, 0);
            double dx = sMain == null ? 0.0 : 目标主视图X - sMain.X;
            double dy = sMain == null ? 0.0 : 目标主视图Y - sMain.Y;
            for (int i = 0; i < list.Count; i++)
            {
                list[i].X += dx;
                list[i].Y += dy;
            }

            double minX = 1e18, minY = 1e18, maxX = -1e18, maxY = -1e18;
            bool b有选中 = false;
            for (int i = 0; i < list.Count; i++)
            {
                QuickViewSlot s = list[i];
                if (!s.Selected) continue;
                b有选中 = true;
                double l = s.X - s.Width * 0.5;
                double r = s.X + s.Width * 0.5;
                double b = s.Y - s.Height * 0.5;
                double t = s.Y + s.Height * 0.5;
                if (l < minX) minX = l;
                if (r > maxX) maxX = r;
                if (b < minY) minY = b;
                if (t > maxY) maxY = t;
            }
            if (b有选中)
            {
                double d左 = margin, d右 = sheetLen - margin, d下 = margin, d上 = sheetH - margin;
                double 可用W = Math.Max(0.0, d右 - d左);
                double 可用H = Math.Max(0.0, d上 - d下);
                double sx = 0.0, sy = 0.0;
                if ((maxX - minX) > 可用W) sx = (d左 + d右) * 0.5 - (minX + maxX) * 0.5;
                else
                {
                    if (minX < d左) sx = d左 - minX;
                    if (maxX + sx > d右) sx -= (maxX + sx) - d右;
                }
                if ((maxY - minY) > 可用H) sy = (d下 + d上) * 0.5 - (minY + maxY) * 0.5;
                else
                {
                    if (minY < d下) sy = d下 - minY;
                    if (maxY + sy > d上) sy -= (maxY + sy) - d上;
                }
                if (Math.Abs(sx) > 1e-9 || Math.Abs(sy) > 1e-9)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        list[i].X += sx;
                        list[i].Y += sy;
                    }
                }
            }
            if (sMain != null)
            {
                实际主视图X = sMain.X;
                实际主视图Y = sMain.Y;
            }
            return list;
        }

        /// <summary>自动选缩放：默认比例放不下时，依次试 1:2、1:3…，返回最小的能放进图幅的倍率；0=放不下。</summary>
        public static int 选择缩放(QuickViewMeasure m, QuickFace main, bool[] selected,
                                    double gap, double margin, out double usedW, out double usedH)
        {
            for (int n = 1; n <= 100; n++)
            {
                计算布局(m, main, selected, gap, n, out usedW, out usedH);
                if (usedW <= m.SheetLength - margin * 2.0 && usedH <= m.SheetHeight - margin * 2.0)
                    return n;
            }
            usedW = 0.0;
            usedH = 0.0;
            return 0;
        }

        private static double[] 缩放向量(double[] v, double k)
        {
            return new double[] { v[0] * k, v[1] * k, v[2] * k };
        }

        private static int 匹配面(double[] v)
        {
            int best = 0;
            double bestDot = -2.0;
            for (int i = 0; i < 6; i++)
            {
                double d = v[0] * CanonicalZ[i][0] + v[1] * CanonicalZ[i][1] + v[2] * CanonicalZ[i][2];
                if (d > bestDot)
                {
                    bestDot = d;
                    best = i;
                }
            }
            return best;
        }

        private static int 找对面(int mi, int fUp, int fDown, int fLeft, int fRight)
        {
            for (int i = 0; i < 6; i++)
            {
                if (i == mi || i == fUp || i == fDown || i == fLeft || i == fRight) continue;
                return i;
            }
            // 理论上不会走到这里；兜底返回主视图 Z 轴反向对应的面
            return mi;
        }

        //-----------------------------------------------------------------
        //  生成
        //-----------------------------------------------------------------
        public static QuickBuildResult 生成(QuickViewMeasure m, QuickFace main, bool[] selected, double gap)
        {
            return 生成比例(m, main, selected, gap, 1.0, 1.0, false, 0.0, 0.0, false);
        }

        /// <summary>兼容旧调用：denom 表示 1:denom。</summary>
        public static QuickBuildResult 生成(QuickViewMeasure m, QuickFace main, bool[] selected, double gap,
                                            double denom, bool b使用鼠标位置, double d主视图X, double d主视图Y)
        {
            return 生成比例(m, main, selected, gap, 1.0, denom, b使用鼠标位置, d主视图X, d主视图Y, false);
        }

        /// <summary>按绝对比例 比例分子:比例分母 生成全部所选视图（例如 1:1、1:2、2:1）。</summary>
        public static QuickBuildResult 生成(QuickViewMeasure m, QuickFace main, bool[] selected, double gap,
                                            double 比例分子, double 比例分母, bool b使用鼠标位置, double d主视图X, double d主视图Y)
        {
            return 生成比例(m, main, selected, gap, 比例分子, 比例分母, b使用鼠标位置, d主视图X, d主视图Y, false);
        }

        /// <summary>生成主视图真实临时预览（仅主视图，投影视图只由界面画框，避免整组视图重算卡顿）。</summary>
        public static QuickBuildResult 生成预览(QuickViewMeasure m, QuickFace main, bool[] selected, double gap,
                                              double denom, bool b使用鼠标位置, double d主视图X, double d主视图Y)
        {
            return 生成比例(m, main, selected, gap, 1.0, denom, b使用鼠标位置, d主视图X, d主视图Y, true);
        }

        public static QuickBuildResult 生成预览(QuickViewMeasure m, QuickFace main, bool[] selected, double gap,
                                              double 比例分子, double 比例分母, bool b使用鼠标位置, double d主视图X, double d主视图Y)
        {
            return 生成比例(m, main, selected, gap, 比例分子, 比例分母, b使用鼠标位置, d主视图X, d主视图Y, true);
        }

        /// <summary>
        /// 复用已有的主视图临时预览：比例没变时只移动视图，比例变了才刷视图比例；
        /// 避免每次改勾选/间距都删掉重建真实视图。
        /// </summary>
        public static bool 更新预览主视图(QuickViewMeasure m, DraftingView view, double 比例分子, double 比例分母,
                                        double 目标X, double 目标Y, out double 实际X, out double 实际Y)
        {
            实际X = 目标X;
            实际Y = 目标Y;
            if (m == null || view == null) return false;
            try
            {
                if (比例分子 <= 0.0000001) 比例分子 = 1.0;
                if (比例分母 <= 0.0000001) 比例分母 = 1.0;
                Part work = NxHelper.WorkPart;
                if (work == null) return false;

                double d缩小 = 比例转缩小倍数(比例分子, 比例分母);
                double d目标比例 = 比例分子 / 比例分母;
                double d当前比例 = 0.0;
                try { d当前比例 = view.Scale; } catch { }
                if (d当前比例 <= 0.0 || Math.Abs(d当前比例 - d目标比例) > 0.0001)
                {
                    设置视图比例(work, view, d缩小, m.DefaultScale);
                    try { view.UpdateDisplay(); } catch { }
                }
                对齐视图中心(view, 目标X, 目标Y);
                try { view.UpdateDisplay(); } catch { }
                对齐视图中心(view, 目标X, 目标Y);

                double l, b, r, t;
                if (取视图边框(view, out l, out b, out r, out t))
                {
                    实际X = (l + r) * 0.5;
                    实际Y = (b + t) * 0.5;
                }
                try { work.Views.Refresh(); } catch { }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static QuickBuildResult 生成比例(QuickViewMeasure m, QuickFace main, bool[] selected, double gap,
                                                double 比例分子, double 比例分母, bool b使用鼠标位置, double d主视图X, double d主视图Y, bool b预览)
        {
            QuickBuildResult r = new QuickBuildResult();
            Part work = null;
            try
            {
                if (比例分子 <= 0.0000001) 比例分子 = 1.0;
                if (比例分母 <= 0.0000001) 比例分母 = 1.0;
                double denom = 比例转缩小倍数(比例分子, 比例分母);
                string s比例 = 格式化比例(比例分子, 比例分母);
                work = NxHelper.WorkPart;
                if (work == null) { r.Message = "未打开部件。"; return r; }
                DrawingSheet sheet = null;
                try { sheet = work.DrawingSheets.CurrentDrawingSheet; } catch { }
                if (sheet == null || string.IsNullOrEmpty(sheet.Name) || sheet.Name != m.SheetName)
                {
                    r.Message = "当前图纸页已变化，请先点“刷新识别”。";
                    return r;
                }
                try { Session.GetSession().ApplicationSwitchImmediate("UG_APP_DRAFTING"); }
                catch { }

                double usedW, usedH;
                List<QuickViewSlot> list = 计算布局(m, main, selected, gap, denom, out usedW, out usedH);
                if (usedW > m.SheetLength - 20.0 || usedH > m.SheetHeight - 20.0)
                {
                    r.Message = "按比例 " + s比例 + " 放不下全部所选视图（占用 "
                        + usedW.ToString("0.#") + " × " + usedH.ToString("0.#") + " mm），请调整比例或减少勾选视图。";
                    return r;
                }
                double d实际主X = 0.0, d实际主Y = 0.0;
                if (b使用鼠标位置)
                {
                    list = 按主视图中心移动(list, d主视图X, d主视图Y, m.SheetLength, m.SheetHeight, 5.0, out d实际主X, out d实际主Y);
                }
                DraftingView[] arr视图 = new DraftingView[6];

                // 1) 主视图：基本视图
                QuickViewSlot sMain = 找槽(list, 0);
                BaseView vMain = 创建基本视图(work, FaceKeys[(int)sMain.Face], sMain.X, sMain.Y, denom, m.SelectedPartName, m.DefaultScale);
                arr视图[(int)sMain.Face] = vMain;
                r.CreatedViews.Add(vMain);
                对齐视图中心(vMain, sMain.X, sMain.Y);

                // 内容预览只渲染主视图，其余投影视图仍按布局画橙色框，避免每次刷新重建整组视图
                if (b预览)
                {
                    double ml, mb, mr, mt;
                    if (取视图边框(vMain, out ml, out mb, out mr, out mt))
                    {
                        d实际主X = (ml + mr) * 0.5;
                        d实际主Y = (mb + mt) * 0.5;
                    }
                    else
                    {
                        d实际主X = sMain.X;
                        d实际主Y = sMain.Y;
                    }
                    try { vMain.UpdateDisplay(); } catch { }
                    try { work.Views.Refresh(); } catch { }

                    r.Success = true;
                    r.ViewCount = 1;
                    r.Scale = 0.0;
                    try { r.Scale = vMain.Scale; } catch { }
                    r.UsedWidth = usedW;
                    r.UsedHeight = usedH;
                    r.MainCenterX = d实际主X;
                    r.MainCenterY = d实际主Y;
                    r.ViewsByFace = arr视图;
                    string s主对象 = string.IsNullOrEmpty(m.SelectedPartName) ? "整个装配体" : ("零件 " + m.SelectedPartLabel);
                    r.Message = "内容预览（仅主视图）：" + s主对象 + "，主视图：" + FaceNames[(int)main]
                        + "，比例 " + s比例 + "，占用 " + usedW.ToString("0.#") + " × " + usedH.ToString("0.#") + " mm。";
                    return r;
                }

                // 2) 上 / 下 / 左 / 右：从主视图投影，保持标准投影关系
                for (int s = 1; s <= 4; s++)
                {
                    QuickViewSlot slot = 找槽(list, s);
                    if (slot == null || !slot.Selected) continue;
                    ProjectedView pv = 创建投影视图(work, vMain, slot.X, slot.Y);
                    设置视图比例(work, pv, denom, m.DefaultScale);
                    arr视图[(int)slot.Face] = pv;
                    r.CreatedViews.Add(pv);
                    对齐视图中心(pv, slot.X, slot.Y);
                }

                // 3) 对面的视图（如后视图）：从右槽视图继续向右投影；右槽没勾选时直接用该方向的基本视图
                QuickViewSlot sFar = 找槽(list, 5);
                if (sFar != null && sFar.Selected)
                {
                    QuickViewSlot sRight = 找槽(list, 4);
                    DraftingView parent = null;
                    if (sRight != null && sRight.Selected) parent = arr视图[(int)sRight.Face];
                    DraftingView far;
                    if (parent != null)
                    {
                        ProjectedView pv = 创建投影视图(work, parent, sFar.X, sFar.Y);
                        设置视图比例(work, pv, denom, m.DefaultScale);
                        far = pv;
                    }
                    else
                    {
                        far = 创建基本视图(work, FaceKeys[(int)sFar.Face], sFar.X, sFar.Y, denom, m.SelectedPartName, m.DefaultScale);
                    }
                    arr视图[(int)sFar.Face] = far;
                    r.CreatedViews.Add(far);
                    对齐视图中心(far, sFar.X, sFar.Y);
                }

                // 4) 二次校正：用创建后的真实边框重算一次位置，保证视图边界正好贴住（间距=gap）
                double[] w2 = new double[6];
                double[] h2 = new double[6];
                int[] slotFace = 取槽位面表(m, main);
                for (int s = 0; s < 6; s++)
                    取槽位尺寸(m, main, s, denom, out w2[slotFace[s]], out h2[slotFace[s]]);
                for (int i = 0; i < 6; i++)
                {
                    if (arr视图[i] != null)
                    {
                        double l, b, rt, t;
                        if (取视图边框(arr视图[i], out l, out b, out rt, out t))
                        {
                            w2[i] = rt - l;
                            h2[i] = t - b;
                        }
                    }
                }
                List<QuickViewSlot> list2 = 计算布局核心(m, main, selected, gap, w2, h2, out usedW, out usedH);
                if (b使用鼠标位置)
                {
                    list2 = 按主视图中心移动(list2, d主视图X, d主视图Y, m.SheetLength, m.SheetHeight, 5.0, out d实际主X, out d实际主Y);
                }
                for (int i = 0; i < 6; i++)
                {
                    if (arr视图[i] == null) continue;
                    QuickViewSlot s = 找面(list2, (QuickFace)i);
                    if (s == null) continue;
                    对齐视图中心(arr视图[i], s.X, s.Y);
                    try { arr视图[i].UpdateDisplay(); } catch { }
                }
                double ml2, mb2, mr2, mt2;
                if (取视图边框(vMain, out ml2, out mb2, out mr2, out mt2))
                {
                    d实际主X = (ml2 + mr2) * 0.5;
                    d实际主Y = (mb2 + mt2) * 0.5;
                }
                try { work.Views.Refresh(); } catch { }

                r.Success = true;
                r.ViewCount = r.CreatedViews.Count;
                r.Scale = 0.0;
                try { r.Scale = vMain.Scale; } catch { }
                r.UsedWidth = usedW;
                r.UsedHeight = usedH;
                r.MainCenterX = d实际主X;
                r.MainCenterY = d实际主Y;
                r.ViewsByFace = arr视图;

                string s对象 = string.IsNullOrEmpty(m.SelectedPartName) ? "整个装配体" : ("零件 " + m.SelectedPartLabel);
                string msg = "已生成 " + r.CreatedViews.Count + " 个视图（" + s对象 + "，主视图：" + FaceNames[(int)main] + "），间距 " + gap.ToString("0.##") + " mm"
                    + (gap <= 0.0001 ? "（贴最近）" : "") + "，比例 " + s比例
                    + "，占用 " + usedW.ToString("0.#") + " × " + usedH.ToString("0.#") + " mm，"
                    + (b使用鼠标位置 ? ("主视图中心 (" + d实际主X.ToString("0.#") + ", " + d实际主Y.ToString("0.#") + ") mm") : "已居中布置") + "。";
                r.Message = msg;
                return r;
            }
            catch (Exception ex)
            {
                if (b预览)
                {
                    try { 删除临时视图(work, r.CreatedViews); } catch { }
                    r.CreatedViews.Clear();
                    r.Message = "预览生成失败：" + ex.Message;
                }
                else
                {
                    r.Message = "生成失败：" + ex.Message + "（已创建 " + r.CreatedViews.Count + " 个视图）";
                }
                return r;
            }
        }
        /// <summary>删除临时预览视图（按创建反序删，先删投影子视图再删主视图）。</summary>
        public static void 删除临时视图(Part work, IList<DraftingView> views)
        {
            if (work == null || views == null || views.Count == 0) return;
            DrawingSheet sheet = null;
            try { sheet = work.DrawingSheets.CurrentDrawingSheet; } catch { }
            for (int i = views.Count - 1; i >= 0; i--)
            {
                DraftingView v = views[i];
                if (v == null) continue;
                try { if (sheet != null) sheet.SheetDraftingViews.DeleteView(v); } catch { }
            }
            views.Clear();
            try { work.Views.Refresh(); } catch { }
            try { UFSession.GetUFSession().Disp.Refresh(); } catch { }
        }

        private static QuickViewSlot 找槽(List<QuickViewSlot> list, int slot)
        {
            for (int i = 0; i < list.Count; i++) if (list[i].Slot == slot) return list[i];
            return null;
        }

        private static QuickViewSlot 找面(List<QuickViewSlot> list, QuickFace face)
        {
            for (int i = 0; i < list.Count; i++) if (list[i].Face == face) return list[i];
            return null;
        }

        /// <summary>把目标绝对比例 1:denom 换算成 NX ViewScaleBuilder 相对图纸默认比例的倍率。</summary>
        private static double 比例倍率(double denom, double 图纸默认比例)
        {
            if (denom <= 0.0000001) denom = 1.0;
            double s0 = 图纸默认比例 > 0.0000001 ? 图纸默认比例 : 1.0;
            return 1.0 / (denom * s0);
        }

        private static void 写入视图比例(ViewScaleBuilder sc, double 倍率)
        {
            sc.ScaleType = ViewScaleBuilder.Type.Ratio;
            sc.Numerator = 倍率;
            sc.Denominator = 1.0;
        }

        private static BaseView 创建基本视图(Part work, string faceKey, double x, double y, double denom, string s零件文件, double 图纸默认比例)
        {
            ModelingView mv = null;
            try { mv = work.ModelingViews.FindObject(faceKey); }
            catch { }
            if (mv == null) throw new Exception("找不到模型视图：" + faceKey);

            BaseViewBuilder bvb = null;
            try
            {
                bvb = work.DraftingViews.CreateBaseViewBuilder(null);
                bvb.SelectModelView.SelectedView = mv;
                if (!string.IsNullOrEmpty(s零件文件))
                {
                    bvb.Style.ViewStyleBase.PartName = s零件文件;
                }
                写入视图比例(bvb.Scale, 比例倍率(denom, 图纸默认比例));
                bvb.Placement.Placement.SetValue(null, work.Views.WorkView, new Point3d(x, y, 0.0));
                BaseView v = (BaseView)bvb.Commit();
                bvb.Destroy();
                bvb = null;
                return v;
            }
            finally
            {
                if (bvb != null) { try { bvb.Destroy(); } catch { } }
            }
        }

        private static ProjectedView 创建投影视图(Part work, DraftingView parent, double x, double y)
        {
            ProjectedViewBuilder pvb = null;
            try
            {
                pvb = work.DraftingViews.CreateProjectedViewBuilder(null);
                pvb.Parent.View.Value = parent;
                pvb.Placement.Placement.SetValue(null, work.Views.WorkView, new Point3d(x, y, 0.0));
                ProjectedView v = (ProjectedView)pvb.Commit();
                pvb.Destroy();
                pvb = null;
                return v;
            }
            finally
            {
                if (pvb != null) { try { pvb.Destroy(); } catch { } }
            }
        }

        /// <summary>投影视图不会继承父视图比例；不管是不是 1:1，都要走“编辑视图设置”把 1:denom 的比例刷进去。</summary>
        private static void 设置视图比例(Part work, DraftingView view, double denom, double 图纸默认比例)
        {
            if (view == null) return;
            EditViewSettingsBuilder ev = null;
            try
            {
                ev = work.SettingsManager.CreateDrawingEditViewSettingsBuilder(new NXOpen.View[] { view });
                写入视图比例(ev.ViewStyle.ViewStyleGeneral.Scale, 比例倍率(denom, 图纸默认比例));
                ev.Commit();
            }
            catch
            {
            }
            finally
            {
                if (ev != null) { try { ev.Destroy(); } catch { } }
            }
        }

        private static void 对齐视图中心(DraftingView view, double tx, double ty)
        {
            if (view == null) return;
            double l, b, r, t;
            if (!取视图边框(view, out l, out b, out r, out t)) return;
            double cx = (l + r) * 0.5;
            double cy = (b + t) * 0.5;
            double dx = tx - cx;
            double dy = ty - cy;
            if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01) return;
            Point3d rp = view.GetDrawingReferencePoint();
            view.MoveView(new Point3d(rp.X + dx, rp.Y + dy, rp.Z));
        }

        public static bool 取视图边框(DraftingView view, out double left, out double bottom, out double right, out double top)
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
    }

    /// <summary>左侧“主视图选择”的六选一按钮。</summary>
    internal class QuickMainCell : Control
    {
        public int FaceIndex = 0;
        public bool Selected = false;
        public event EventHandler SelectedRequested;

        private bool hover = false;

        public QuickMainCell()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei", 8f);
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (SelectedRequested != null) SelectedRequested(this, EventArgs.Empty);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                if (SelectedRequested != null) SelectedRequested(this, EventArgs.Empty);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? UiTheme.Bg : Parent.BackColor);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(3, (int)(6f * g.DpiX / 96f));
            Color fill = Selected ? UiTheme.Accent : (hover ? UiTheme.SelectionBg : UiTheme.Card);
            Color border = (Selected || hover || Focused) ? UiTheme.Accent : UiTheme.Border;
            Color textColor = Selected ? Color.White : UiTheme.Text;
            using (GraphicsPath path = UiDraw.RoundRect(r, radius))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                using (Pen p = new Pen(border)) g.DrawPath(p, path);
            }

            int d = 13;
            Rectangle radio = new Rectangle(5, (Height - d) / 2, d, d);
            if (Selected)
            {
                using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, radio);
                Rectangle inner = new Rectangle(radio.X + 4, radio.Y + 4, d - 8, d - 8);
                using (SolidBrush b = new SolidBrush(UiTheme.Accent)) g.FillEllipse(b, inner);
            }
            else
            {
                using (Pen p = new Pen(hover ? UiTheme.Accent : UiTheme.Border, Math.Max(1.2f, 1.2f * g.DpiX / 96f)))
                    g.DrawEllipse(p, radio);
            }

            int rightPad = Selected ? 17 : 4;
            Rectangle tr = new Rectangle(21, 0, Math.Max(1, Width - 21 - rightPad), Height);
            TextRenderer.DrawText(g, QuickViewEngine.FaceNames[FaceIndex], Font, tr, textColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (Selected)
            {
                Rectangle br = new Rectangle(Width - 16, 0, 12, Height);
                TextRenderer.DrawText(g, "主", Font, br, Color.White,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>右侧“六面视图选择”的勾选按钮；主视图对应的一项自动勾选并锁定。</summary>
    internal class QuickCheckCell : Control
    {
        public int FaceIndex = 0;
        public bool Checked = true;
        public bool LockedMain = false;
        public event Action<bool> CheckRequested;

        private bool hover = false;

        public QuickCheckCell()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei", 8f);
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (LockedMain)
            {
                if (CheckRequested != null) CheckRequested(false);
                return;
            }
            Checked = !Checked;
            Invalidate();
            if (CheckRequested != null) CheckRequested(Checked);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space)
            {
                if (LockedMain)
                {
                    if (CheckRequested != null) CheckRequested(false);
                }
                else
                {
                    Checked = !Checked;
                    Invalidate();
                    if (CheckRequested != null) CheckRequested(Checked);
                }
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? UiTheme.Bg : Parent.BackColor);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(3, (int)(6f * g.DpiX / 96f));
            Color fill = hover && !LockedMain ? UiTheme.SelectionBg : UiTheme.Card;
            Color border = (Checked || Focused || hover) ? UiTheme.Accent : UiTheme.Border;
            Color textColor = Checked ? UiTheme.Text : UiTheme.SubText;
            using (GraphicsPath path = UiDraw.RoundRect(r, radius))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                using (Pen p = new Pen(border)) g.DrawPath(p, path);
            }

            int box = 13;
            Rectangle cb = new Rectangle(4, (Height - box) / 2, box, box);
            using (GraphicsPath cp = UiDraw.RoundRect(cb, 3))
            {
                if (Checked)
                {
                    using (SolidBrush b = new SolidBrush(UiTheme.Accent)) g.FillPath(b, cp);
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(UiTheme.Card)) g.FillPath(b, cp);
                    using (Pen p = new Pen(hover ? UiTheme.Accent : UiTheme.Border)) g.DrawPath(p, cp);
                }
            }
            if (Checked)
            {
                using (Pen p = new Pen(Color.White, Math.Max(1.6f, 1.6f * g.DpiX / 96f)))
                {
                    g.DrawLine(p, cb.X + box * 0.25f, cb.Y + box * 0.56f, cb.X + box * 0.44f, cb.Y + box * 0.75f);
                    g.DrawLine(p, cb.X + box * 0.44f, cb.Y + box * 0.75f, cb.X + box * 0.78f, cb.Y + box * 0.30f);
                }
            }

            int rightPad = LockedMain ? 15 : 4;
            Rectangle tr = new Rectangle(20, 0, Math.Max(1, Width - 20 - rightPad), Height);
            TextRenderer.DrawText(g, QuickViewEngine.FaceNames[FaceIndex], Font, tr, textColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (LockedMain)
            {
                Rectangle br = new Rectangle(Width - 14, 0, 11, Height);
                TextRenderer.DrawText(g, "主", Font, br, UiTheme.Accent,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>
    /// 快速视图面板：主视图可选、六面视图勾选，改任意选项都会立刻在图纸上重画橙色预览框。
    /// </summary>
    public class QuickViewForm : Form
    {
        public static string IconBaseDir = "";

        private Label lblPart;
        private Label lblTarget;
        private Label lblScope;
        private Label lblMainGroup;
        private Label lblFaceGroup;
        private Label lblGap;
        private Label lblScale;
        private Label lblScaleColon;
        private Label lblScaleHint;
        private Label lblUnit;
        private Label lblPos;
        private Label lblStatus;
        private RoundButton btnTheme;
        private PillToggle chkTopMost;
        private PillToggle chkContent;
        private RoundButton btnTarget;
        private QuickMainCell[] cellMain = new QuickMainCell[6];
        private QuickCheckCell[] cellCheck = new QuickCheckCell[6];
        private Panel pnlDivider;
        private RoundButton btnPickPos;
        private RoundButton btnAutoPos;
        private TextBox txtScaleNum;
        private TextBox txtScaleDen;
        private InputShell shellScaleNum;
        private InputShell shellScaleDen;
        private TextBox txtGap;
        private InputShell shellGap;
        private RoundButton btnApply;
        private RoundButton btnRefresh;
        private RoundButton btnClose;
        private System.Windows.Forms.Timer uiTimer;
        private List<DraftingView> list预览视图 = new List<DraftingView>();
        private bool b有预览主视图 = false;
        private QuickFace e预览主视图面 = QuickFace.Front;

        private bool b更新界面 = false;
        private bool b预览脏 = false;
        private int i延迟计数 = 0;
        private int i计时 = 0;
        private string s环境键 = "";
        private bool b允许生成 = false;
        private bool b落点中 = false;
        private DateTime dt上次跟随 = DateTime.MinValue;
        private double d上次跟随X = 0.0;
        private double d上次跟随Y = 0.0;

        private QuickViewMeasure m测量 = null;
        private bool b已识别 = false;
        private QuickFace e主视图 = QuickFace.Front;
        // 勾选按“相对位置槽位”保存：0主 1上 2下 3左 4右 5对面。
        // 换主视图时槽位上的勾选保持不变，只把该槽位对应的实际视图面换掉。
        private bool[] arr槽选 = new bool[] { true, true, true, true, true, true };
        // 兼容旧版按绝对面保存的 checked=，识别成功后按当前主视图换算成槽位勾选。
        private bool[] arr旧面勾选 = null;
        private double d间距 = 0.0;
        private double d比例分子 = 1.0;
        private double d比例分母 = 1.0;
        private bool b内容预览 = true;
        private string s主题 = "auto";
        private bool b置顶 = true;
        private string s指定零件 = "";
        private bool b使用鼠标位置 = false;
        private double d主视图X = 0.0;
        private double d主视图Y = 0.0;

        public QuickViewForm()
        {
            读设置();
            UiTheme.Apply(s主题);
            Icon = PluginIcon.Load(IconBaseDir, "nx_quick_32");

            Text = "HTNX工具箱 · 快速视图";
            Font = new Font("Microsoft YaHei", 9f);
            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(660, 612);
            MinimumSize = new Size(620, 582);
            TopMost = b置顶;

            建界面();
            应用主题();
            排界面();
            更新位置按钮();

            Resize += delegate { 排界面(); };

            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 180;
            uiTimer.Tick += delegate
            {
                i计时++;
                if (i计时 % 5 == 0)
                {
                    string key = 取环境键();
                    if (!string.IsNullOrEmpty(s环境键) && key != s环境键 && Visible)
                    {
                        s环境键 = key;
                        重新识别();
                        return;
                    }
                }
                if (b预览脏)
                {
                    if (i延迟计数 > 0)
                    {
                        i延迟计数--;
                        return;
                    }
                    b预览脏 = false;
                    刷新预览();
                }
            };
            uiTimer.Start();

            Shown += delegate { 重新识别(); };

            FormClosed += delegate
            {
                清真实预览();
                清预览显示();
                if (uiTimer != null)
                {
                    uiTimer.Stop();
                    uiTimer.Dispose();
                    uiTimer = null;
                }
            };
        }

        //-----------------------------------------------------------------
        //  界面
        //-----------------------------------------------------------------
        private void 建界面()
        {
            lblPart = new Label();
            lblPart.AutoSize = false;
            lblPart.TextAlign = ContentAlignment.MiddleLeft;
            lblPart.Font = new Font("Microsoft YaHei", 9f, FontStyle.Bold);
            Controls.Add(lblPart);

            btnTheme = new RoundButton();
            btnTheme.Text = "◐";
            btnTheme.Click += delegate { 切主题(); };
            Controls.Add(btnTheme);

            chkTopMost = new PillToggle();
            chkTopMost.Text = "置顶";
            chkTopMost.Checked = b置顶;
            chkTopMost.CheckedChanged += delegate
            {
                b置顶 = chkTopMost.Checked;
                TopMost = b置顶;
                存设置();
            };
            Controls.Add(chkTopMost);

            lblScope = new Label();
            lblScope.AutoSize = false;
            lblScope.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblScope);

            lblTarget = new Label();
            lblTarget.AutoSize = false;
            lblTarget.TextAlign = ContentAlignment.MiddleLeft;
            lblTarget.Text = "识别对象";
            Controls.Add(lblTarget);

            btnTarget = new RoundButton();
            btnTarget.AlignLeft = true;
            btnTarget.Text = "识别对象：正在识别... ▾";
            btnTarget.Click += delegate { 弹出零件菜单(); };
            Controls.Add(btnTarget);

            lblMainGroup = new Label();
            lblMainGroup.AutoSize = false;
            lblMainGroup.TextAlign = ContentAlignment.MiddleLeft;
            lblMainGroup.Font = new Font("Microsoft YaHei", 9f, FontStyle.Bold);
            lblMainGroup.Text = "主视图选择";
            Controls.Add(lblMainGroup);

            lblFaceGroup = new Label();
            lblFaceGroup.AutoSize = false;
            lblFaceGroup.TextAlign = ContentAlignment.MiddleLeft;
            lblFaceGroup.Font = new Font("Microsoft YaHei", 9f, FontStyle.Bold);
            lblFaceGroup.Text = "六面视图选择（按相对位置勾选）";
            Controls.Add(lblFaceGroup);

            int[] arr初始槽位 = 计算面槽位();
            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                cellMain[i] = new QuickMainCell();
                cellMain[i].FaceIndex = i;
                cellMain[i].Selected = (i == (int)e主视图);
                cellMain[i].SelectedRequested += delegate { 选主视图((QuickFace)idx); };
                Controls.Add(cellMain[i]);

                cellCheck[i] = new QuickCheckCell();
                cellCheck[i].FaceIndex = i;
                cellCheck[i].Checked = (i == (int)e主视图) || arr槽选[arr初始槽位[i]];
                cellCheck[i].LockedMain = (i == (int)e主视图);
                cellCheck[i].CheckRequested += delegate(bool b勾) { 勾选变化(idx, b勾); };
                Controls.Add(cellCheck[i]);
            }

            pnlDivider = new Panel();
            pnlDivider.BackColor = UiTheme.Border;
            Controls.Add(pnlDivider);

            btnPickPos = new RoundButton();
            btnPickPos.Text = "鼠标落点";
            btnPickPos.Click += delegate { 进入鼠标落点(); };
            Controls.Add(btnPickPos);

            btnAutoPos = new RoundButton();
            btnAutoPos.Text = "居中";
            btnAutoPos.Click += delegate { 恢复居中位置(); };
            Controls.Add(btnAutoPos);

            lblPos = new Label();
            lblPos.AutoSize = false;
            lblPos.TextAlign = ContentAlignment.MiddleLeft;
            lblPos.Text = "主视图位置：图纸居中";
            Controls.Add(lblPos);

            lblScale = new Label();
            lblScale.AutoSize = false;
            lblScale.TextAlign = ContentAlignment.MiddleLeft;
            lblScale.Text = "比例";
            Controls.Add(lblScale);

            txtScaleNum = new TextBox();
            txtScaleNum.BorderStyle = BorderStyle.None;
            txtScaleNum.TextAlign = HorizontalAlignment.Center;
            txtScaleNum.Text = d比例分子.ToString("0.##", CultureInfo.InvariantCulture);
            txtScaleNum.TextChanged += delegate { 比例改变(); };
            shellScaleNum = new InputShell(txtScaleNum);
            Controls.Add(shellScaleNum);

            lblScaleColon = new Label();
            lblScaleColon.AutoSize = false;
            lblScaleColon.TextAlign = ContentAlignment.MiddleCenter;
            lblScaleColon.Text = "：";
            Controls.Add(lblScaleColon);

            txtScaleDen = new TextBox();
            txtScaleDen.BorderStyle = BorderStyle.None;
            txtScaleDen.TextAlign = HorizontalAlignment.Center;
            txtScaleDen.Text = d比例分母.ToString("0.##", CultureInfo.InvariantCulture);
            txtScaleDen.TextChanged += delegate { 比例改变(); };
            shellScaleDen = new InputShell(txtScaleDen);
            Controls.Add(shellScaleDen);

            lblScaleHint = new Label();
            lblScaleHint.AutoSize = false;
            lblScaleHint.TextAlign = ContentAlignment.MiddleLeft;
            lblScaleHint.Text = "可输 1:1、1:2、2:1 等";
            Controls.Add(lblScaleHint);

            chkContent = new PillToggle();
            chkContent.Text = "内容预览";
            chkContent.Checked = b内容预览;
            chkContent.CheckedChanged += delegate
            {
                b内容预览 = chkContent.Checked;
                存设置();
                安排预览();
            };
            Controls.Add(chkContent);

            lblGap = new Label();
            lblGap.AutoSize = false;
            lblGap.TextAlign = ContentAlignment.MiddleLeft;
            lblGap.Text = "视图间距";
            Controls.Add(lblGap);

            txtGap = new TextBox();
            txtGap.BorderStyle = BorderStyle.None;
            txtGap.TextAlign = HorizontalAlignment.Left;
            txtGap.Text = d间距.ToString("0.##", CultureInfo.InvariantCulture);
            txtGap.TextChanged += delegate { 间距改变(); };
            shellGap = new InputShell(txtGap);
            Controls.Add(shellGap);

            lblUnit = new Label();
            lblUnit.AutoSize = false;
            lblUnit.TextAlign = ContentAlignment.MiddleLeft;
            lblUnit.Text = "mm（默认 0 = 贴最近）";
            Controls.Add(lblUnit);

            lblStatus = new Label();
            lblStatus.AutoSize = false;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Text = "正在准备...";
            Controls.Add(lblStatus);

            btnApply = new RoundButton();
            btnApply.Text = "生成视图";
            btnApply.Accent = true;
            btnApply.Enabled = false;
            btnApply.Click += delegate { 生成视图(); };
            Controls.Add(btnApply);

            btnRefresh = new RoundButton();
            btnRefresh.Text = "刷新识别";
            btnRefresh.Click += delegate { 重新识别(); };
            Controls.Add(btnRefresh);

            btnClose = new RoundButton();
            btnClose.Text = "关闭";
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);
        }

        private void 排界面()
        {
            if (lblPart == null) return;
            int m = 18;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int top = m;

            btnTheme.SetBounds(w - m - 30, top, 30, 24);
            chkTopMost.SetBounds(btnTheme.Left - 8 - 68, top, 68, 24);
            lblPart.SetBounds(m, top, chkTopMost.Left - m - 8, 24);

            lblTarget.SetBounds(m, top + 30, 66, 28);
            btnTarget.SetBounds(m + 68, top + 30, w - 2 * m - 68, 28);

            lblScope.SetBounds(m, top + 64, w - 2 * m, 42);

            // 左侧主视图单选 / 右侧六面视图勾选，中间竖线分隔；
            // 两侧都保持之前六视图展开布局：当前主视图居中，上下左右和对面按 4 列 × 3 行十字排布。
            int secTop = top + 112;
            int divGap = 16;
            int groupW = (w - 2 * m - divGap) / 2;
            int rightX = m + groupW + divGap;
            int gap = 4;
            int colW = (groupW - gap * 3) / 4;
            int cellH = 30;
            int gridH = cellH * 3 + gap * 2;

            lblMainGroup.SetBounds(m, secTop, groupW, 20);
            lblFaceGroup.SetBounds(rightX, secTop, groupW, 20);
            pnlDivider.SetBounds(m + groupW + divGap / 2, secTop + 2, 1, 18 + gridH + 4);

            int gridTop = secTop + 24;
            int[] arr槽位 = 计算面槽位();
            for (int i = 0; i < 6; i++)
            {
                int slot = arr槽位[i];
                int col = 1, row = 1;
                switch (slot)
                {
                    case 1: col = 1; row = 0; break;
                    case 2: col = 1; row = 2; break;
                    case 3: col = 0; row = 1; break;
                    case 4: col = 2; row = 1; break;
                    case 5: col = 3; row = 1; break;
                    default: col = 1; row = 1; break;
                }
                int cx = m + col * (colW + gap);
                int cy = gridTop + row * (cellH + gap);
                cellMain[i].SetBounds(cx, cy, colW, cellH);
                cellCheck[i].SetBounds(rightX + col * (colW + gap), cy, colW, cellH);
            }

            int posTop = gridTop + gridH + 10;
            btnPickPos.SetBounds(m, posTop, 92, 28);
            btnAutoPos.SetBounds(m + 100, posTop, 56, 28);
            lblPos.SetBounds(m + 164, posTop, w - 2 * m - 164, 28);

            int scaleTop = posTop + 34;
            lblScale.SetBounds(m, scaleTop, 40, 24);
            shellScaleNum.SetBounds(m + 42, scaleTop, 50, 24);
            lblScaleColon.SetBounds(m + 92, scaleTop, 14, 24);
            shellScaleDen.SetBounds(m + 106, scaleTop, 50, 24);
            chkContent.SetBounds(w - m - 96, scaleTop, 96, 24);
            lblScaleHint.SetBounds(m + 164, scaleTop, chkContent.Left - 10 - (m + 164), 24);

            int gapTop = scaleTop + 30;
            lblGap.SetBounds(m, gapTop, 60, 24);
            shellGap.SetBounds(m + 64, gapTop, 66, 24);
            lblUnit.SetBounds(m + 136, gapTop, w - 2 * m - 136, 24);

            int by = h - m - 30;
            int statusTop = gapTop + 30;
            int statusHeight = Math.Max(44, by - 12 - statusTop);
            lblStatus.SetBounds(m, statusTop, w - 2 * m, statusHeight);

            btnClose.SetBounds(w - m - 68, by, 68, 30);
            btnRefresh.SetBounds(btnClose.Left - 8 - 86, by, 86, 30);
            btnApply.SetBounds(btnRefresh.Left - 8 - 108, by, 108, 30);
        }

        /// <summary>兜底：第一角、主视图 Front 时的展开位置（面→槽）。</summary>
        private static int[] 默认面槽位()
        {
            int[] arr槽 = new int[6];
            arr槽[(int)QuickFace.Front] = 0;
            arr槽[(int)QuickFace.Bottom] = 1;
            arr槽[(int)QuickFace.Top] = 2;
            arr槽[(int)QuickFace.Right] = 3;
            arr槽[(int)QuickFace.Left] = 4;
            arr槽[(int)QuickFace.Back] = 5;
            return arr槽;
        }

        private bool 有有效测量()
        {
            return b已识别 && m测量 != null && m测量.Valid && m测量.Faces != null && m测量.Faces[0] != null;
        }

        /// <summary>按当前主视图/投影角计算每个面按钮在六视图展开布局里的槽位（面→槽，0主 1上 2下 3左 4右 5最右）。</summary>
        private int[] 计算面槽位()
        {
            int[] arr槽 = 默认面槽位();
            if (有有效测量())
            {
                try
                {
                    int[] 槽面 = QuickViewEngine.取槽位面表(m测量, e主视图);
                    bool b有效 = 槽面 != null && 槽面.Length == 6;
                    bool[] b已用 = new bool[6];
                    if (b有效)
                    {
                        for (int s = 0; s < 6; s++)
                        {
                            int fi = 槽面[s];
                            if (fi < 0 || fi > 5 || b已用[fi]) { b有效 = false; break; }
                            b已用[fi] = true;
                        }
                    }
                    if (b有效)
                    {
                        int[] arr新 = new int[6];
                        for (int s = 0; s < 6; s++) arr新[槽面[s]] = s;
                        arr槽 = arr新;
                    }
                }
                catch { }
            }
            return arr槽;
        }

        /// <summary>当前六视图展开布局下，槽位→实际视图面。</summary>
        private int[] 取当前槽位面表()
        {
            int[] 面槽 = 计算面槽位();
            int[] 槽面 = new int[6];
            for (int i = 0; i < 6; i++) 槽面[面槽[i]] = i;
            return 槽面;
        }

        /// <summary>把按相对槽位保存的勾选换算成引擎需要的按绝对面勾选。</summary>
        private bool[] 当前面勾选()
        {
            bool[] 面选 = new bool[6];
            int[] 槽面 = 取当前槽位面表();
            for (int s = 0; s < 6; s++)
                面选[槽面[s]] = (s == 0) || arr槽选[s];
            return 面选;
        }

        private void 应用主题()
        {
            UiTheme.Apply(s主题);
            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;

            Label[] labels = new Label[] { lblPart, lblTarget, lblScope, lblMainGroup, lblFaceGroup, lblGap, lblScale, lblScaleColon, lblScaleHint, lblUnit, lblPos, lblStatus };
            for (int i = 0; i < labels.Length; i++)
            {
                if (labels[i] == null) continue;
                labels[i].BackColor = Color.Transparent;
                if (labels[i] == lblScope || labels[i] == lblStatus || labels[i] == lblUnit || labels[i] == lblScaleHint || labels[i] == lblPos || labels[i] == lblTarget)
                    labels[i].ForeColor = UiTheme.SubText;
                else
                    labels[i].ForeColor = UiTheme.Text;
            }
            if (pnlDivider != null) pnlDivider.BackColor = UiTheme.Border;

            if (btnTheme != null) btnTheme.Invalidate();
            if (chkTopMost != null) chkTopMost.Invalidate();
            if (chkContent != null) chkContent.Invalidate();
            if (shellGap != null) shellGap.ApplyTheme();
            if (shellScaleNum != null) shellScaleNum.ApplyTheme();
            if (shellScaleDen != null) shellScaleDen.ApplyTheme();
            if (btnTarget != null) btnTarget.Invalidate();
            for (int i = 0; i < 6; i++)
            {
                if (cellMain[i] != null) cellMain[i].Invalidate();
                if (cellCheck[i] != null) cellCheck[i].Invalidate();
            }
            if (btnPickPos != null) btnPickPos.Invalidate();
            if (btnAutoPos != null) btnAutoPos.Invalidate();
            if (btnApply != null) btnApply.Invalidate();
            if (btnRefresh != null) btnRefresh.Invalidate();
            if (btnClose != null) btnClose.Invalidate();
        }

        private void 切主题()
        {
            if (s主题 == "auto") s主题 = "light";
            else if (s主题 == "light") s主题 = "dark";
            else s主题 = "auto";
            应用主题();
            存设置();
            string label = s主题 == "auto" ? "跟随系统" : (s主题 == "light" ? "浅色" : "深色");
        }

        //-----------------------------------------------------------------
        //  状态 / 交互
        //-----------------------------------------------------------------
        private string 取环境键()
        {
            try
            {
                Part work = NxHelper.WorkPart;
                if (work == null) return "";
                string key = work.Leaf;
                try
                {
                    DrawingSheet sheet = work.DrawingSheets.CurrentDrawingSheet;
                    key += "|" + (sheet == null ? "" : sheet.Name);
                }
                catch { }
                return key;
            }
            catch
            {
                return "";
            }
        }

        private void 选主视图(QuickFace f)
        {
            if (e主视图 == f) return;
            e主视图 = f;
            // 勾选按相对槽位保留：换主视图后仍是“中间主视图 + 原来勾选的上/下/左/右/对面位置”，
            // 只把各槽位对应的实际视图面换成新主视图的投影关系。槽位 0 永远勾选。
            arr槽选[0] = true;
            更新六面按钮();
            排界面();
            存设置();
            安排预览();
        }

        private void 更新六面按钮()
        {
            int[] arr槽位 = 计算面槽位();
            for (int i = 0; i < 6; i++)
            {
                bool b主 = (i == (int)e主视图);
                int slot = arr槽位[i];
                if (cellMain[i] != null)
                {
                    cellMain[i].Selected = b主;
                    cellMain[i].Invalidate();
                }
                if (cellCheck[i] != null)
                {
                    cellCheck[i].Checked = b主 || slot == 0 || arr槽选[slot];
                    cellCheck[i].LockedMain = b主;
                    cellCheck[i].Invalidate();
                }
            }
        }

        private void 勾选变化(int idx, bool b勾)
        {
            if (b更新界面) return;
            int[] arr槽位 = 计算面槽位();
            int slot = arr槽位[idx];
            if (idx == (int)e主视图 || slot == 0)
            {
                arr槽选[0] = true;
                if (cellCheck[idx] != null)
                {
                    cellCheck[idx].Checked = true;
                    cellCheck[idx].Invalidate();
                }
                lblStatus.Text = "主视图是必选项，右侧已自动锁定勾选；要换主视图请在左侧重新选择。";
                return;
            }
            arr槽选[slot] = b勾;
            if (cellCheck[idx] != null)
            {
                cellCheck[idx].Checked = b勾;
                cellCheck[idx].Invalidate();
            }
            存设置();
            安排预览();
        }

        private void 弹出零件菜单()
        {
            if (m测量 == null || m测量.PartOptions == null || m测量.PartOptions.Count == 0) return;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new ThemedMenuRenderer();
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = false;
            menu.Font = new Font("Microsoft YaHei", 9f);
            menu.BackColor = UiTheme.Card;
            menu.ForeColor = UiTheme.Text;
            menu.MinimumSize = new Size(280, 0);

            string s当前 = m测量.SelectedPartName == null ? "" : m测量.SelectedPartName;
            for (int i = 0; i < m测量.PartOptions.Count; i++)
            {
                QuickViewPartOption opt = m测量.PartOptions[i];
                ToolStripMenuItem item = new ToolStripMenuItem();
                bool b选中 = string.Equals(opt.Key, s当前, StringComparison.OrdinalIgnoreCase);
                string s前缀 = b选中 ? "● " : "　 ";
                string s文字;
                if (string.IsNullOrEmpty(opt.Key))
                {
                    s文字 = "整个装配体（" + m测量.PartOptionCount + " 个零件）";
                }
                else
                {
                    s文字 = opt.DisplayName;
                }
                if (i == 1)
                {
                    ToolStripSeparator sep = new ToolStripSeparator();
                    menu.Items.Add(sep);
                }
                item.Text = s前缀 + s文字;
                item.ForeColor = UiTheme.Text;
                item.BackColor = UiTheme.Card;
                string s键 = opt.Key;
                item.Click += delegate { 切换零件(s键); };
                menu.Items.Add(item);
            }
            menu.Show(btnTarget, new System.Drawing.Point(0, btnTarget.Height + 2));
        }

        private void 切换零件(string s零件键)
        {
            if (s零件键 == null) s零件键 = "";
            if (string.Equals(s零件键, s指定零件, StringComparison.OrdinalIgnoreCase)) return;
            s指定零件 = s零件键;
            存设置();
            重新识别();
        }

        private void 恢复居中位置()
        {
            if (!b使用鼠标位置) return;
            b使用鼠标位置 = false;
            更新位置按钮();
            安排预览();
        }

        private void 更新位置按钮()
        {
            if (btnPickPos != null)
            {
                if (btnPickPos.Accent != b使用鼠标位置)
                {
                    btnPickPos.Accent = b使用鼠标位置;
                    btnPickPos.Invalidate();
                }
            }
            if (btnAutoPos != null) btnAutoPos.Enabled = b使用鼠标位置;
            if (lblPos != null && !b使用鼠标位置)
                lblPos.Text = "主视图位置：图纸居中";
        }

        private bool 读间距(out double d)
        {
            d = 0.0;
            string s = txtGap == null ? "" : txtGap.Text.Trim();
            if (s.Length == 0) return false;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return false;
            if (d < 0.0 || d > 500.0) return false;
            return true;
        }

        private void 间距改变()
        {
            double d;
            if (!读间距(out d))
            {
                if (txtGap != null && txtGap.Text.Trim().Length > 0)
                    lblStatus.Text = "视图间距请输入 0~500 之间的数字（mm）。";
                return;
            }
            if (Math.Abs(d - d间距) < 1e-9) return;
            d间距 = d;
            存设置();
            安排预览();
        }

        private static bool 解析比例数字(string s, out double d)
        {
            d = 1.0;
            if (s == null) return false;
            s = s.Trim().Replace("：", ":");
            if (s.Length == 0) return false;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)
                && !double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out d)) return false;
            if (double.IsNaN(d) || double.IsInfinity(d)) return false;
            if (d < 0.05 || d > 1000.0) return false;
            return true;
        }

        private bool 读比例(out double 分子, out double 分母)
        {
            分子 = 1.0;
            分母 = 1.0;
            string sNum = txtScaleNum == null ? "" : txtScaleNum.Text;
            string sDen = txtScaleDen == null ? "" : txtScaleDen.Text;
            // 兼容把整段 "1:2" 粘到其中一个框里的情况
            if (sNum.Contains(":") || sNum.Contains("："))
            {
                string[] parts = sNum.Replace("：", ":").Split(':');
                if (parts.Length != 2) return false;
                sNum = parts[0];
                if (string.IsNullOrWhiteSpace(sDen)) sDen = parts[1];
            }
            if (sDen.Contains(":") || sDen.Contains("："))
            {
                string[] parts = sDen.Replace("：", ":").Split(':');
                if (parts.Length != 2) return false;
                if (string.IsNullOrWhiteSpace(sNum)) sNum = parts[0];
                sDen = parts[1];
            }
            if (!解析比例数字(sNum, out 分子)) return false;
            if (!解析比例数字(sDen, out 分母)) return false;
            return true;
        }

        private void 比例改变()
        {
            double n, dn;
            if (!读比例(out n, out dn))
            {
                if ((txtScaleNum != null && txtScaleNum.Text.Trim().Length > 0)
                    && (txtScaleDen != null && txtScaleDen.Text.Trim().Length > 0))
                    lblStatus.Text = "比例分子和分母请输入 0.05~1000 之间的数字（如 1:1、1:2、2:1）。";
                return;
            }
            if (Math.Abs(n - d比例分子) < 1e-9 && Math.Abs(dn - d比例分母) < 1e-9) return;
            d比例分子 = n;
            d比例分母 = dn;
            存设置();
            安排预览(true);
        }

        private void 进入鼠标落点()
        {
            if (!b已识别 || m测量 == null || b落点中) return;
            double d旧X = d主视图X, d旧Y = d主视图Y;
            bool b旧使用 = b使用鼠标位置;

            bool b已锁定 = false;
            int i旧游标视图 = 1;
            UFSession uf = UFSession.GetUFSession();
            string s错误 = "";
            try
            {
                try { uf.Ui.AskCursorView(out i旧游标视图); }
                catch { i旧游标视图 = 1; }
                uf.Ui.SetCursorView(1);   // Work View：屏幕位置返回图纸坐标
                try { uf.Ui.LockUgAccess(UFConstants.UF_UI_FROM_CUSTOM); b已锁定 = true; }
                catch { }

                b落点中 = true;
                dt上次跟随 = DateTime.MinValue;
                清真实预览();
                清预览显示();
                try { Hide(); } catch { }
                lblStatus.Text = "鼠标跟随中：移动鼠标选择主视图中心，左键落点，右键取消...";
                Refresh();
                Application.DoEvents();

                double[] d屏幕点 = new double[3];
                NXOpen.Tag tag视图 = NXOpen.Tag.Null;
                int i响应 = 0;
                uf.Ui.SpecifyScreenPosition("移动鼠标选择主视图中心，左键落点 / 右键取消",
                    new UFUi.MotionFnT(鼠标移动回调), IntPtr.Zero, d屏幕点, out tag视图, out i响应);

                if (i响应 == UFConstants.UF_UI_PICK_RESPONSE && d屏幕点 != null && d屏幕点.Length >= 2
                    && !double.IsNaN(d屏幕点[0]) && !double.IsNaN(d屏幕点[1]))
                {
                    d主视图X = d屏幕点[0];
                    d主视图Y = d屏幕点[1];
                    b使用鼠标位置 = true;
                }
                else
                {
                    d主视图X = d旧X;
                    d主视图Y = d旧Y;
                    b使用鼠标位置 = b旧使用;
                }
            }
            catch (Exception ex)
            {
                d主视图X = d旧X;
                d主视图Y = d旧Y;
                b使用鼠标位置 = b旧使用;
                s错误 = "鼠标落点失败：" + ex.Message;
            }
            finally
            {
                b落点中 = false;
                if (b已锁定) { try { uf.Ui.UnlockUgAccess(UFConstants.UF_UI_FROM_CUSTOM); } catch { } }
                try { uf.Ui.SetCursorView(i旧游标视图); } catch { }
                try { if (!Visible) { Show(); Activate(); } } catch { }
                更新位置按钮();
                b预览脏 = false;
                刷新预览();
                if (s错误.Length > 0) lblStatus.Text = s错误;
            }
        }

        private void 鼠标移动回调(double[] d屏幕点, ref UFUi.MotionCbData 数据, IntPtr 用户数据)
        {
            try
            {
                if (d屏幕点 == null || d屏幕点.Length < 2) return;
                double x = d屏幕点[0], y = d屏幕点[1];
                if (double.IsNaN(x) || double.IsNaN(y)) return;
                DateTime now = DateTime.UtcNow;
                bool b时间到 = (now - dt上次跟随).TotalMilliseconds >= 55.0;
                bool b移动够 = Math.Abs(x - d上次跟随X) >= 0.25 || Math.Abs(y - d上次跟随Y) >= 0.25;
                if (!b时间到 && !b移动够) return;
                if ((now - dt上次跟随).TotalMilliseconds < 25.0) return;

                dt上次跟随 = now;
                d上次跟随X = x;
                d上次跟随Y = y;
                d主视图X = x;
                d主视图Y = y;
                b使用鼠标位置 = true;
                刷新预览();
            }
            catch
            {
            }
        }

        private void 安排预览(bool b防抖 = false)
        {
            b预览脏 = true;
            if (b防抖) i延迟计数 = 3;
        }

        private void 重新识别()
        {
            清真实预览();
            清预览显示();
            try { Cursor = Cursors.WaitCursor; }
            catch { }
            lblStatus.Text = "正在识别当前装配体，测量六个方向的视图尺寸...";
            lblScope.Text = "";
            Refresh();
            Application.DoEvents();

            QuickViewMeasure m新;
            bool ok = QuickViewEngine.识别当前装配体(s指定零件, out m新);
            m测量 = m新;
            b已识别 = ok;
            if (ok && m新 != null)
            {
                s指定零件 = m新.SelectedPartName == null ? "" : m新.SelectedPartName;
            }
            s环境键 = 取环境键();
            try { Cursor = Cursors.Default; }
            catch { }

            if (!ok)
            {
                b允许生成 = false;
                btnApply.Enabled = false;
                btnTarget.Enabled = false;
                lblPart.Text = "当前：" + (string.IsNullOrEmpty(m新.WorkName) ? "未打开部件" : m新.WorkName);
                lblScope.Text = "";
                lblStatus.Text = "识别失败：" + m新.Error;
                清预览显示();
                return;
            }

            // 兼容旧配置：把按绝对面保存的 checked= 按当前主视图换算成相对槽位勾选。
            if (arr旧面勾选 != null)
            {
                int[] 槽面 = 取当前槽位面表();
                for (int s = 0; s < 6; s++) arr槽选[s] = (s == 0) || arr旧面勾选[槽面[s]];
                arr旧面勾选 = null;
                存设置();
            }
            arr槽选[0] = true;
            更新界面数据();
            更新位置按钮();
            b预览脏 = false;
            刷新预览();
        }

        private void 更新界面数据()
        {
            lblPart.Text = "当前：" + m测量.WorkName + "  /  图纸：" + m测量.SheetName;

            bool b单零件 = !string.IsNullOrEmpty(m测量.SelectedPartName);
            btnTarget.Enabled = m测量.PartOptions != null && m测量.PartOptions.Count > 1;
            if (b单零件)
                btnTarget.Text = "识别对象：零件  " + m测量.SelectedPartLabel + "  ▾";
            else if (m测量.IsAssembly && m测量.PartOptionCount > 0)
                btnTarget.Text = "识别对象：整个装配体  " + m测量.AssemblyName + "（" + m测量.PartOptionCount + " 个零件） ▾";
            else
                btnTarget.Text = "识别对象：当前部件  " + m测量.WorkName + " ▾";

            string sScope;
            if (b单零件)
            {
                sScope = "识别范围：当前装配体 " + m测量.AssemblyName + "  →  单零件 " + m测量.SelectedPartLabel
                    + "（共 " + m测量.PartOptionCount + " 个零件可选）";
            }
            else if (m测量.IsAssembly && m测量.ComponentCount > 0)
            {
                sScope = "识别范围：当前装配体 " + m测量.AssemblyName + "（" + m测量.ComponentCount + " 个组件）";
            }
            else if (m测量.IsAssembly)
            {
                sScope = "识别范围：当前装配体 " + m测量.AssemblyName;
            }
            else
            {
                sScope = "识别范围：当前部件 " + m测量.AssemblyName;
            }
            sScope += "\r\n图纸 " + m测量.SheetName + "  " + m测量.SheetLength.ToString("0.#") + " × " + m测量.SheetHeight.ToString("0.#")
                + " mm  ·  " + (m测量.FirstAngle ? "第一角投影" : "第三角投影");
            lblScope.Text = sScope;

            b更新界面 = true;
            更新六面按钮();
            b更新界面 = false;
            排界面();
        }

        private void 清真实预览()
        {
            if (list预览视图 != null && list预览视图.Count > 0)
            {
                Part work = null;
                try { work = NxHelper.WorkPart; } catch { }
                QuickViewEngine.删除临时视图(work, list预览视图);
                list预览视图.Clear();
            }
            b有预览主视图 = false;
        }

        private static void 画槽位预览框(QuickViewSlot slot)
        {
            double left = slot.X - slot.Width * 0.5;
            double bottom = slot.Y - slot.Height * 0.5;
            double right = slot.X + slot.Width * 0.5;
            double top = slot.Y + slot.Height * 0.5;
            画临时框(left, bottom, right, top, 6);
            string label = QuickViewEngine.FaceNames[(int)slot.Face]
                + (slot.Slot == 0 ? "（主）" : "") + " "
                + slot.Width.ToString("0.#") + "×" + slot.Height.ToString("0.#");
            画临时字(label, left + 1.0, top + 1.0, 6);
        }

        private void 刷新预览()
        {
            if (!b已识别 || m测量 == null) return;
            double dGap;
            if (!读间距(out dGap))
            {
                清真实预览();
                清预览显示();
                b允许生成 = false;
                btnApply.Enabled = false;
                lblStatus.Text = "视图间距请输入 0~500 之间的数字（mm）。";
                return;
            }
            d间距 = dGap;
            double dNum, dDen;
            if (!读比例(out dNum, out dDen))
            {
                清真实预览();
                清预览显示();
                b允许生成 = false;
                btnApply.Enabled = false;
                lblStatus.Text = "比例分子和分母请输入 0.05~1000 之间的数字（默认 1:1，可输 1:2、2:1 等）。";
                return;
            }
            d比例分子 = dNum;
            d比例分母 = dDen;
            string s比例 = QuickViewEngine.格式化比例(dNum, dDen);
            double d缩小 = QuickViewEngine.比例转缩小倍数(dNum, dDen);

            double dW, dH;
            bool[] b面勾选 = 当前面勾选();
            List<QuickViewSlot> list = QuickViewEngine.计算布局(m测量, e主视图, b面勾选, dGap, d缩小, out dW, out dH);
            if (dW > m测量.SheetLength - 20.0 || dH > m测量.SheetHeight - 20.0)
            {
                清真实预览();
                清预览显示();
                b允许生成 = false;
                btnApply.Enabled = false;
                lblStatus.Text = "按比例 " + s比例 + " 放不下所选视图（占用 "
                    + dW.ToString("0.#") + " × " + dH.ToString("0.#") + " mm，图幅可用 "
                    + (m测量.SheetLength - 20.0).ToString("0.#") + " × " + (m测量.SheetHeight - 20.0).ToString("0.#")
                    + " mm）。请调大比例分母或改小比例（例如 1:2）或减少勾选视图。";
                return;
            }

            int count = 0;
            for (int i = 0; i < list.Count; i++) if (list[i].Selected) count++;
            double d实际主X = 0.0, d实际主Y = 0.0;
            double dUsedW = dW, dUsedH = dH;
            string sMode = "";
            string s预览错误 = "";

            if (b落点中)
            {
                // 鼠标跟随阶段只画快速框线，避免每个移动点都重建真实视图；左键落点后再渲染内容。
                清预览显示();
                list = QuickViewEngine.按主视图中心移动(list, d主视图X, d主视图Y, m测量.SheetLength, m测量.SheetHeight, 5.0,
                    out d实际主X, out d实际主Y);
                for (int i = 0; i < list.Count; i++)
                {
                    if (!list[i].Selected) continue;
                    画槽位预览框(list[i]);
                }
                sMode = "鼠标跟随中（框线）";
            }
            else
            {
                清预览显示();

                // 先把整组布局按鼠标落点平移一次，主视图和其余投影框共用同一套坐标
                if (b使用鼠标位置)
                {
                    double dShiftX, dShiftY;
                    list = QuickViewEngine.按主视图中心移动(list, d主视图X, d主视图Y, m测量.SheetLength, m测量.SheetHeight, 5.0,
                        out dShiftX, out dShiftY);
                    d实际主X = dShiftX;
                    d实际主Y = dShiftY;
                }
                QuickViewSlot sMain = null;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Slot == 0) { sMain = list[i]; break; }
                }
                if (!b使用鼠标位置 && sMain != null)
                {
                    d实际主X = sMain.X;
                    d实际主Y = sMain.Y;
                }

                bool b已出内容 = false;
                DraftingView vMainShow = null;
                if (b内容预览)
                {
                    // 性能优化：主视图没换面时复用已有临时主视图，只移动/改比例，不删除重建
                    BaseView vReuse = null;
                    if (b有预览主视图 && list预览视图 != null && list预览视图.Count == 1 && e预览主视图面 == e主视图)
                        vReuse = list预览视图[0] as BaseView;

                    if (vReuse != null && sMain != null)
                    {
                        double ax = sMain.X, ay = sMain.Y;
                        if (QuickViewEngine.更新预览主视图(m测量, vReuse, dNum, dDen, sMain.X, sMain.Y, out ax, out ay))
                        {
                            d实际主X = ax;
                            d实际主Y = ay;
                            vMainShow = vReuse;
                            b已出内容 = true;
                        }
                        else
                        {
                            清真实预览();
                        }
                    }

                    if (!b已出内容)
                    {
                        清真实预览();
                        QuickBuildResult r = QuickViewEngine.生成预览(m测量, e主视图, b面勾选, dGap, dNum, dDen,
                            b使用鼠标位置, d主视图X, d主视图Y);
                        if (r.Success && r.CreatedViews != null && r.CreatedViews.Count > 0)
                        {
                            list预览视图.AddRange(r.CreatedViews);
                            b有预览主视图 = true;
                            e预览主视图面 = e主视图;
                            vMainShow = r.CreatedViews[0];
                            d实际主X = r.MainCenterX;
                            d实际主Y = r.MainCenterY;
                            dUsedW = r.UsedWidth;
                            dUsedH = r.UsedHeight;
                            b已出内容 = true;
                        }
                        else
                        {
                            s预览错误 = r.Message;
                        }
                    }

                    if (b已出内容)
                    {
                        // 只有主视图渲染真实图形内容，其余选中的投影视图只画预测橙色框
                        double left, bottom, right, top;
                        if (vMainShow != null && QuickViewEngine.取视图边框(vMainShow, out left, out bottom, out right, out top))
                        {
                            画临时框(left, bottom, right, top, 6);
                            string label = QuickViewEngine.FaceNames[(int)e主视图] + "（主） "
                                + (right - left).ToString("0.#") + "×" + (top - bottom).ToString("0.#");
                            画临时字(label, left + 1.0, top + 1.0, 6);
                        }
                        else if (sMain != null)
                        {
                            画槽位预览框(sMain);
                        }
                        for (int i = 0; i < list.Count; i++)
                        {
                            QuickViewSlot s = list[i];
                            if (!s.Selected || s.Slot == 0) continue;
                            画槽位预览框(s);
                        }
                        sMode = "实时预览（仅主视图渲染内容，其余为橙色框）";
                    }
                }

                if (!b已出内容)
                {
                    // 关闭内容预览或临时视图生成失败时，退化为准确的框线预览
                    清真实预览();
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (!list[i].Selected) continue;
                        画槽位预览框(list[i]);
                    }
                    sMode = b内容预览 ? "框线预览（内容预览不可用）" : "框线预览";
                }
            }

            b允许生成 = true;
            btnApply.Enabled = true;

            if (lblPos != null)
            {
                if (b使用鼠标位置)
                    lblPos.Text = "主视图中心：" + d实际主X.ToString("0.#") + ", " + d实际主Y.ToString("0.#") + " mm（鼠标落点）";
                else
                    lblPos.Text = "主视图位置：图纸居中";
            }
            if (btnPickPos != null)
            {
                bool sel = b使用鼠标位置;
                if (btnPickPos.Accent != sel) { btnPickPos.Accent = sel; btnPickPos.Invalidate(); }
            }
            if (btnAutoPos != null) btnAutoPos.Enabled = b使用鼠标位置;

            string msg = sMode + "：" + count + " 个视图，主视图 " + QuickViewEngine.FaceNames[(int)e主视图]
                + "，比例 " + s比例
                + "，间距 " + dGap.ToString("0.##") + " mm" + (dGap <= 0.0001 ? "（贴最近）" : "")
                + "，占用 " + dUsedW.ToString("0.#") + " × " + dUsedH.ToString("0.#") + " mm，"
                + (b使用鼠标位置 ? ("主视图中心 (" + d实际主X.ToString("0.#") + ", " + d实际主Y.ToString("0.#") + ") mm") : "已居中") + "。";
            if (s预览错误.Length > 0) msg += " " + s预览错误;
            lblStatus.Text = msg;
        }
        private void 清预览显示()
        {
            try { UFSession.GetUFSession().Disp.Refresh(); }
            catch { }
        }

        private void 生成视图()
        {
            if (!b已识别)
            {
                重新识别();
                if (!b已识别) return;
            }
            double dGap;
            if (!读间距(out dGap))
            {
                lblStatus.Text = "视图间距请输入 0~500 之间的数字（mm）。";
                return;
            }
            double dNum, dDen;
            if (!读比例(out dNum, out dDen))
            {
                lblStatus.Text = "比例分子和分母请输入 0.05~1000 之间的数字（默认 1:1）。";
                return;
            }
            if (!b允许生成)
            {
                lblStatus.Text = "当前设置下无法生成，请先调整选项。";
                return;
            }

            清真实预览();
            清预览显示();
            b预览脏 = false;
            try { Cursor = Cursors.WaitCursor; }
            catch { }
            lblStatus.Text = "正在生成视图，请稍候...";
            Refresh();
            Application.DoEvents();

            bool[] b面勾选 = 当前面勾选();
            QuickBuildResult r = QuickViewEngine.生成(m测量, e主视图, b面勾选, dGap, dNum, dDen, b使用鼠标位置, d主视图X, d主视图Y);
            try { Cursor = Cursors.Default; }
            catch { }

            if (r.Success)
            {
                b允许生成 = false;
                btnApply.Enabled = false;
                lblStatus.Text = r.Message;
            }
            else
            {
                lblStatus.Text = r.Message;
                安排预览();
            }
        }

        //-----------------------------------------------------------------
        //  临时预览线
        //-----------------------------------------------------------------
        private static UFObj.DispProps 临时属性(int color)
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

        private static void 画临时线(double x1, double y1, double x2, double y2, int color)
        {
            try
            {
                UFObj.DispProps props = 临时属性(color);
                UFDisp uf = UFSession.GetUFSession().Disp;
                uf.DisplayTemporaryLine(NXOpen.Tag.Null, UFDisp.ViewType.UseWorkView,
                    new double[] { x1, y1, 0.0 }, new double[] { x2, y2, 0.0 }, ref props);
            }
            catch
            {
            }
        }

        private static void 画临时框(double left, double bottom, double right, double top, int color)
        {
            画临时线(left, bottom, right, bottom, color);
            画临时线(right, bottom, right, top, color);
            画临时线(right, top, left, top, color);
            画临时线(left, top, left, bottom, color);
        }

        private static void 画临时字(string text, double x, double y, int color)
        {
            try
            {
                UFObj.DispProps props = 临时属性(color);
                UFDisp uf = UFSession.GetUFSession().Disp;
                uf.DisplayTemporaryText(NXOpen.Tag.Null, UFDisp.ViewType.UseWorkView, text,
                    new double[] { x, y, 0.0 }, UFDisp.TextRef.Bottomleft, ref props, 4.0, 0);
            }
            catch
            {
            }
        }

        //-----------------------------------------------------------------
        //  设置读写（%APPDATA%\NXNoteTool\quickview.cfg）
        //-----------------------------------------------------------------
        private static string 设置路径()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NXNoteTool");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return Path.Combine(dir, "quickview.cfg");
        }

        private void 读设置()
        {
            try
            {
                string path = 设置路径();
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path);
                bool b已读槽选 = false;
                arr旧面勾选 = null;
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();

                    if (key == "main")
                    {
                        for (int k = 0; k < 6; k++)
                            if (value == QuickViewEngine.FaceKeys[k]) e主视图 = (QuickFace)k;
                    }
                    else if (key == "slots")
                    {
                        if (value.Length == 6)
                        {
                            for (int k = 0; k < 6; k++) arr槽选[k] = (value[k] == '1');
                            b已读槽选 = true;
                        }
                    }
                    else if (key == "checked")
                    {
                        // 旧版 checked= 按绝对视图面保存，稍后识别出主视图投影关系后再换算成槽位勾选。
                        if (value.Length == 6)
                        {
                            arr旧面勾选 = new bool[6];
                            for (int k = 0; k < 6; k++) arr旧面勾选[k] = (value[k] == '1');
                        }
                    }
                    else if (key == "gap") double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d间距);
                    else if (key == "scale") { double d旧; if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d旧)) d比例分母 = d旧; }
                    else if (key == "scalenum") double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d比例分子);
                    else if (key == "scaleden") double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d比例分母);
                    else if (key == "contentpreview") b内容预览 = (value != "0");
                    else if (key == "theme") s主题 = value;
                    else if (key == "topmost") b置顶 = (value == "1");
                    else if (key == "part") s指定零件 = value;
                }
                if (d间距 < 0.0 || d间距 > 500.0) d间距 = 0.0;
                if (double.IsNaN(d比例分子) || double.IsInfinity(d比例分子) || d比例分子 < 0.05 || d比例分子 > 1000.0) d比例分子 = 1.0;
                if (double.IsNaN(d比例分母) || double.IsInfinity(d比例分母) || d比例分母 < 0.05 || d比例分母 > 1000.0) d比例分母 = 1.0;
                if (s主题 != "auto" && s主题 != "light" && s主题 != "dark") s主题 = "auto";
                if (b已读槽选) arr旧面勾选 = null;
                arr槽选[0] = true;
            }
            catch
            {
                d间距 = 0.0;
                d比例分子 = 1.0;
                d比例分母 = 1.0;
            }
        }

        private void 存设置()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("main=" + QuickViewEngine.FaceKeys[(int)e主视图]);
                string s槽 = "";
                for (int i = 0; i < 6; i++) s槽 += (arr槽选[i] ? "1" : "0");
                sb.AppendLine("slots=" + s槽);
                if (有有效测量())
                {
                    bool[] b面选 = 当前面勾选();
                    string s勾 = "";
                    for (int i = 0; i < 6; i++) s勾 += (b面选[i] ? "1" : "0");
                    sb.AppendLine("checked=" + s勾);
                }
                sb.AppendLine("gap=" + d间距.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("scalenum=" + d比例分子.ToString("0.####", CultureInfo.InvariantCulture));
                sb.AppendLine("scaleden=" + d比例分母.ToString("0.####", CultureInfo.InvariantCulture));
                sb.AppendLine("contentpreview=" + (b内容预览 ? "1" : "0"));
                sb.AppendLine("theme=" + s主题);
                sb.AppendLine("topmost=" + (b置顶 ? "1" : "0"));
                sb.AppendLine("part=" + (s指定零件 == null ? "" : s指定零件));
                File.WriteAllText(设置路径(), sb.ToString(), Encoding.UTF8);
            }
            catch
            {
            }
        }
    }
}