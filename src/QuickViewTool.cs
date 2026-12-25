//=====================================================================
//  HTNX工具箱 —— 快速视图（六面视图快速布置）
//  识别范围固定为当前图纸对应的装配体：
//    1) 现场临时创建六个方向的基本视图，量出默认比例下的真实视图尺寸；
//    2) 主视图可选，六面视图勾选，实时预览（橙色临时框）；
//    3) 默认间距 0（贴最近），第一角/第三角按图纸设置自动摆放；
//    4) 默认比例放不下时自动按 1:N 缩小，直到放进当前图幅。
//=====================================================================
using System;
using System.Collections.Generic;
using System.Drawing;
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

        // NX 视图边框在外形外还有一圈固定边距（默认约 12.7 mm，不随比例缩小）。
        // 缩放后的真实边框 = BorderPad + (默认边框 - BorderPad) / 倍率。
        public double BorderPadW = 12.7;
        public double BorderPadH = 12.7;

        public double WidthAt(int scaleDiv)
        {
            int d = scaleDiv < 1 ? 1 : scaleDiv;
            return BorderPadW + (Width - BorderPadW) / d;
        }

        public double HeightAt(int scaleDiv)
        {
            int d = scaleDiv < 1 ? 1 : scaleDiv;
            return BorderPadH + (Height - BorderPadH) / d;
        }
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
        public QuickFaceSize[] Faces = new QuickFaceSize[6];
        public double[][] FrameR = new double[6][];
        public double[][] FrameU = new double[6][];
        public double[][] FrameV = new double[6][];

        public string WorkName = "";
        public string AssemblyName = "";
        public bool IsAssembly = false;
        public int ComponentCount = 0;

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
    }

    /// <summary>
    /// 快速视图核心算法：识别尺寸、算布局、生成视图。
    /// 预览和真正生成共用 计算布局，保证“预览看到的就是生成出来的”。
    /// </summary>
    public static class QuickViewEngine
    {
        public static readonly string[] FaceKeys = new string[] { "Front", "Back", "Left", "Right", "Top", "Bottom" };
        public static readonly string[] FaceNames = new string[] { "前视图", "后视图", "左视图", "右视图", "俯视图", "仰视图" };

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
                    if (!测量单个方向(work, sheet, mv, 1, out w0, out h0, out s0, out err))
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
                    if (mv0 != null && 测量单个方向(work, sheet, mv0, 10, out w10, out h10, out s10, out err))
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

                if (m结果.DefaultScale <= 0.0)
                {
                    try { m结果.DefaultScale = 1.0 / 10.0; } catch { }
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

        /// <summary>临时创建一个基本视图量出真实边框，然后立刻删掉；scaleDiv=1 用默认比例。</summary>
        private static bool 测量单个方向(Part work, DrawingSheet sheet, ModelingView mv, int scaleDiv,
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
                if (scaleDiv > 1)
                {
                    bvb.Scale.ScaleType = ViewScaleBuilder.Type.Ratio;
                    bvb.Scale.Numerator = 1.0;
                    bvb.Scale.Denominator = (double)scaleDiv;
                }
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
            try
            {
                Component root = work.ComponentAssembly.RootComponent;
                if (root == null)
                {
                    m.IsAssembly = false;
                    m.AssemblyName = m.WorkName;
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
            }
            catch
            {
                m.IsAssembly = false;
                m.AssemblyName = m.WorkName;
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
        //  布局
        //-----------------------------------------------------------------
        public static List<QuickViewSlot> 计算布局(QuickViewMeasure m, QuickFace main, bool[] selected,
                                                    double gap, int scaleDiv, out double usedW, out double usedH)
        {
            double[] w = new double[6];
            double[] h = new double[6];
            int div = scaleDiv < 1 ? 1 : scaleDiv;
            for (int i = 0; i < 6; i++)
            {
                w[i] = m.Faces[i].WidthAt(div);
                h[i] = m.Faces[i].HeightAt(div);
            }
            return 计算布局核心(m, main, selected, gap, w, h, out usedW, out usedH);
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
            QuickBuildResult r = new QuickBuildResult();
            List<DraftingView> created = new List<DraftingView>();
            try
            {
                Part work = NxHelper.WorkPart;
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
                int iN = 选择缩放(m, main, selected, gap, 10.0, out usedW, out usedH);
                if (iN <= 0)
                {
                    r.Message = "按当前图幅放不下全部所选视图，请少勾选几个视图或换更大的图幅。";
                    return r;
                }

                List<QuickViewSlot> list = 计算布局(m, main, selected, gap, iN, out usedW, out usedH);
                DraftingView[] arr视图 = new DraftingView[6];

                // 1) 主视图：基本视图
                QuickViewSlot sMain = 找槽(list, 0);
                BaseView vMain = 创建基本视图(work, FaceKeys[(int)sMain.Face], sMain.X, sMain.Y, iN);
                arr视图[(int)sMain.Face] = vMain;
                created.Add(vMain);
                对齐视图中心(vMain, sMain.X, sMain.Y);

                // 2) 上 / 下 / 左 / 右：从主视图投影，保持标准投影关系
                for (int s = 1; s <= 4; s++)
                {
                    QuickViewSlot slot = 找槽(list, s);
                    if (slot == null || !slot.Selected) continue;
                    ProjectedView pv = 创建投影视图(work, vMain, slot.X, slot.Y);
                    if (iN > 1) 设置视图比例(work, pv, iN);
                    arr视图[(int)slot.Face] = pv;
                    created.Add(pv);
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
                        if (iN > 1) 设置视图比例(work, pv, iN);
                        far = pv;
                    }
                    else
                    {
                        far = 创建基本视图(work, FaceKeys[(int)sFar.Face], sFar.X, sFar.Y, iN);
                    }
                    arr视图[(int)sFar.Face] = far;
                    created.Add(far);
                    对齐视图中心(far, sFar.X, sFar.Y);
                }

                // 4) 二次校正：用创建后的真实边框重算一次位置，保证视图边界正好贴住（间距=gap）
                double[] w2 = new double[6];
                double[] h2 = new double[6];
                for (int i = 0; i < 6; i++)
                {
                    w2[i] = m.Faces[i].WidthAt(iN);
                    h2[i] = m.Faces[i].HeightAt(iN);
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
                for (int i = 0; i < 6; i++)
                {
                    if (arr视图[i] == null) continue;
                    QuickViewSlot s = 找面(list2, (QuickFace)i);
                    if (s == null) continue;
                    对齐视图中心(arr视图[i], s.X, s.Y);
                    try { arr视图[i].UpdateDisplay(); } catch { }
                }
                try { work.Views.Refresh(); } catch { }

                r.Success = true;
                r.ViewCount = created.Count;
                r.Scale = 0.0;
                try { r.Scale = vMain.Scale; } catch { }
                r.UsedWidth = usedW;
                r.UsedHeight = usedH;

                double ratio = r.Scale > 0.0000001 ? (1.0 / r.Scale) : 0.0;
                string msg = "已生成 " + created.Count + " 个视图（主视图：" + FaceNames[(int)main] + "），间距 " + gap.ToString("0.##") + " mm"
                    + (gap <= 0.0001 ? "（贴最近）" : "") + "，比例 1:" + ratio.ToString("0.##")
                    + "，占用 " + usedW.ToString("0.#") + " × " + usedH.ToString("0.#") + " mm，已居中布置。";
                if (iN > 1) msg += " 默认比例放不下，已自动缩小。";
                r.Message = msg;
                return r;
            }
            catch (Exception ex)
            {
                r.Message = "生成失败：" + ex.Message + "（已创建 " + created.Count + " 个视图）";
                return r;
            }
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

        private static BaseView 创建基本视图(Part work, string faceKey, double x, double y, int scaleDiv)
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
                if (scaleDiv > 1)
                {
                    bvb.Scale.ScaleType = ViewScaleBuilder.Type.Ratio;
                    bvb.Scale.Numerator = 1.0;
                    bvb.Scale.Denominator = (double)scaleDiv;
                }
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

        /// <summary>投影视图不会继承父视图比例；必须走“编辑视图设置”才能把 1:N 的比例刷进去。</summary>
        private static void 设置视图比例(Part work, DraftingView view, int scaleDiv)
        {
            if (view == null || scaleDiv < 1) return;
            EditViewSettingsBuilder ev = null;
            try
            {
                ev = work.SettingsManager.CreateDrawingEditViewSettingsBuilder(new NXOpen.View[] { view });
                ev.ViewStyle.ViewStyleGeneral.Scale.ScaleType = ViewScaleBuilder.Type.Ratio;
                ev.ViewStyle.ViewStyleGeneral.Scale.Numerator = 1.0;
                ev.ViewStyle.ViewStyleGeneral.Scale.Denominator = (double)scaleDiv;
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

    /// <summary>
    /// 快速视图面板：主视图可选、六面视图勾选，改任意选项都会立刻在图纸上重画橙色预览框。
    /// </summary>
    public class QuickViewForm : Form
    {
        private Label lblPart;
        private Label lblScope;
        private Label lblMain;
        private Label lblFaces;
        private Label lblGap;
        private Label lblUnit;
        private Label lblStatus;
        private RoundButton btnTheme;
        private PillToggle chkTopMost;
        private RoundButton[] btnMainView = new RoundButton[6];
        private PillToggle[] chkFace = new PillToggle[6];
        private TextBox txtGap;
        private InputShell shellGap;
        private RoundButton btnApply;
        private RoundButton btnRefresh;
        private RoundButton btnClose;
        private System.Windows.Forms.Timer uiTimer;

        private bool b更新界面 = false;
        private bool b预览脏 = false;
        private int i计时 = 0;
        private string s环境键 = "";
        private bool b允许生成 = false;

        private QuickViewMeasure m测量 = null;
        private bool b已识别 = false;
        private QuickFace e主视图 = QuickFace.Front;
        private bool[] arr勾选 = new bool[] { true, true, true, true, true, true };
        private double d间距 = 0.0;
        private string s主题 = "auto";
        private bool b置顶 = true;

        public QuickViewForm()
        {
            读设置();
            UiTheme.Apply(s主题);

            Text = "HTNX工具箱 · 快速视图";
            Font = new Font("Microsoft YaHei", 9f);
            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(580, 452);
            MinimumSize = new Size(540, 440);
            TopMost = b置顶;

            建界面();
            应用主题();
            排界面();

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
                    b预览脏 = false;
                    刷新预览();
                }
            };
            uiTimer.Start();

            Shown += delegate { 重新识别(); };

            FormClosed += delegate
            {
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

            lblMain = new Label();
            lblMain.AutoSize = false;
            lblMain.TextAlign = ContentAlignment.MiddleLeft;
            lblMain.Text = "主视图（选哪个方向作为主视图）";
            Controls.Add(lblMain);

            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                btnMainView[i] = new RoundButton();
                btnMainView[i].Text = QuickViewEngine.FaceNames[i];
                btnMainView[i].Accent = (i == (int)e主视图);
                btnMainView[i].Click += delegate { 选主视图((QuickFace)idx); };
                Controls.Add(btnMainView[i]);
            }

            lblFaces = new Label();
            lblFaces.AutoSize = false;
            lblFaces.TextAlign = ContentAlignment.MiddleLeft;
            lblFaces.Text = "六面视图（勾选要生成的视图，主视图自动保留）";
            Controls.Add(lblFaces);

            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                chkFace[i] = new PillToggle();
                chkFace[i].Text = QuickViewEngine.FaceNames[i];
                chkFace[i].Checked = arr勾选[i];
                chkFace[i].CheckedChanged += delegate { 勾选变化(idx); };
                Controls.Add(chkFace[i]);
            }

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

            lblScope.SetBounds(m, top + 30, w - 2 * m, 42);

            lblMain.SetBounds(m, top + 80, w - 2 * m, 22);
            int gap = 6;
            int bw = (w - 2 * m - gap * 5) / 6;
            for (int i = 0; i < 6; i++)
                btnMainView[i].SetBounds(m + i * (bw + gap), top + 104, bw, 28);

            lblFaces.SetBounds(m, top + 140, w - 2 * m, 22);
            int fg = 4;
            int fw = (w - 2 * m - fg * 5) / 6;
            for (int i = 0; i < 6; i++)
                chkFace[i].SetBounds(m + i * (fw + fg), top + 164, fw, 24);

            lblGap.SetBounds(m, top + 200, 60, 24);
            shellGap.SetBounds(m + 64, top + 200, 66, 24);
            lblUnit.SetBounds(m + 136, top + 200, w - 2 * m - 136, 24);

            int by = h - m - 30;
            int statusTop = top + 234;
            int statusHeight = Math.Max(40, by - 12 - statusTop);
            lblStatus.SetBounds(m, statusTop, w - 2 * m, statusHeight);

            btnClose.SetBounds(w - m - 68, by, 68, 30);
            btnRefresh.SetBounds(btnClose.Left - 8 - 86, by, 86, 30);
            btnApply.SetBounds(btnRefresh.Left - 8 - 108, by, 108, 30);
        }

        private void 应用主题()
        {
            UiTheme.Apply(s主题);
            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;

            Label[] labels = new Label[] { lblPart, lblScope, lblMain, lblFaces, lblGap, lblUnit, lblStatus };
            for (int i = 0; i < labels.Length; i++)
            {
                if (labels[i] == null) continue;
                labels[i].BackColor = Color.Transparent;
                if (labels[i] == lblScope || labels[i] == lblStatus || labels[i] == lblUnit)
                    labels[i].ForeColor = UiTheme.SubText;
                else
                    labels[i].ForeColor = UiTheme.Text;
            }

            if (btnTheme != null) btnTheme.Invalidate();
            if (chkTopMost != null) chkTopMost.Invalidate();
            if (shellGap != null) shellGap.ApplyTheme();
            for (int i = 0; i < 6; i++)
            {
                if (btnMainView[i] != null) btnMainView[i].Invalidate();
                if (chkFace[i] != null) chkFace[i].Invalidate();
            }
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
            if (!arr勾选[(int)f])
            {
                arr勾选[(int)f] = true;
                b更新界面 = true;
                chkFace[(int)f].Checked = true;
                b更新界面 = false;
            }
            更新主视图按钮();
            存设置();
            安排预览();
        }

        private void 更新主视图按钮()
        {
            for (int i = 0; i < 6; i++)
            {
                bool sel = (i == (int)e主视图);
                if (btnMainView[i].Accent != sel)
                {
                    btnMainView[i].Accent = sel;
                    btnMainView[i].Invalidate();
                }
            }
        }

        private void 勾选变化(int idx)
        {
            if (b更新界面) return;
            if (idx == (int)e主视图 && !chkFace[idx].Checked)
            {
                b更新界面 = true;
                chkFace[idx].Checked = true;
                b更新界面 = false;
                lblStatus.Text = "主视图必须保留，不能取消勾选。";
                return;
            }
            arr勾选[idx] = chkFace[idx].Checked;
            存设置();
            安排预览();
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

        private void 安排预览()
        {
            b预览脏 = true;
        }

        private void 重新识别()
        {
            try { Cursor = Cursors.WaitCursor; }
            catch { }
            lblStatus.Text = "正在识别当前装配体，测量六个方向的视图尺寸...";
            lblScope.Text = "";
            Refresh();
            Application.DoEvents();

            QuickViewMeasure m新;
            bool ok = QuickViewEngine.识别当前装配体(out m新);
            m测量 = m新;
            b已识别 = ok;
            s环境键 = 取环境键();
            try { Cursor = Cursors.Default; }
            catch { }

            if (!ok)
            {
                b允许生成 = false;
                btnApply.Enabled = false;
                lblPart.Text = "当前：" + (string.IsNullOrEmpty(m新.WorkName) ? "未打开部件" : m新.WorkName);
                lblScope.Text = "";
                lblStatus.Text = "识别失败：" + m新.Error;
                清预览显示();
                return;
            }

            if (!arr勾选[(int)e主视图]) arr勾选[(int)e主视图] = true;
            更新界面数据();
            b预览脏 = false;
            刷新预览();
        }

        private void 更新界面数据()
        {
            lblPart.Text = "当前：" + m测量.WorkName + "  /  图纸：" + m测量.SheetName;

            string sScope;
            if (m测量.IsAssembly && m测量.ComponentCount > 0)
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
                + " mm  ·  " + (m测量.FirstAngle ? "第一角投影" : "第三角投影")
                + "  ·  默认比例 1:" + (m测量.DefaultScale > 0.0000001 ? (1.0 / m测量.DefaultScale).ToString("0.##") : "?");
            lblScope.Text = sScope;

            b更新界面 = true;
            for (int i = 0; i < 6; i++)
            {
                chkFace[i].Checked = arr勾选[i];
                chkFace[i].Invalidate();
            }
            b更新界面 = false;
            更新主视图按钮();
        }

        private void 刷新预览()
        {
            if (!b已识别 || m测量 == null) return;
            double dGap;
            if (!读间距(out dGap))
            {
                b允许生成 = false;
                btnApply.Enabled = false;
                lblStatus.Text = "视图间距请输入 0~500 之间的数字（mm）。";
                return;
            }
            d间距 = dGap;

            double dW, dH;
            int iN = QuickViewEngine.选择缩放(m测量, e主视图, arr勾选, dGap, 10.0, out dW, out dH);

            清预览显示();

            if (iN <= 0)
            {
                b允许生成 = false;
                btnApply.Enabled = false;
                lblStatus.Text = "当前图幅放不下所选视图（已尝试缩到 1:100），请少勾选几个视图或换更大的图幅。";
                return;
            }

            List<QuickViewSlot> list = QuickViewEngine.计算布局(m测量, e主视图, arr勾选, dGap, iN, out dW, out dH);
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                QuickViewSlot slot = list[i];
                if (!slot.Selected) continue;
                count++;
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

            b允许生成 = true;
            btnApply.Enabled = true;

            double d实际比例 = m测量.DefaultScale / iN;
            string s比例 = d实际比例 > 0.0000001 ? "1:" + (1.0 / d实际比例).ToString("0.##") : "?";
            string msg = "实时预览（橙色）：" + count + " 个视图，主视图 " + QuickViewEngine.FaceNames[(int)e主视图]
                + "，间距 " + dGap.ToString("0.##") + " mm" + (dGap <= 0.0001 ? "（贴最近）" : "")
                + "，占用 " + dW.ToString("0.#") + " × " + dH.ToString("0.#") + " mm，已居中。";
            if (iN > 1) msg += " 默认比例放不下，自动缩小为 " + s比例 + "。";
            else msg += " 比例 " + s比例 + "。";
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
            if (!b允许生成)
            {
                lblStatus.Text = "当前设置下无法生成，请先调整选项。";
                return;
            }

            清预览显示();
            b预览脏 = false;
            try { Cursor = Cursors.WaitCursor; }
            catch { }
            lblStatus.Text = "正在生成视图，请稍候...";
            Refresh();
            Application.DoEvents();

            QuickBuildResult r = QuickViewEngine.生成(m测量, e主视图, arr勾选, dGap);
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
                    else if (key == "checked")
                    {
                        if (value.Length == 6)
                        {
                            for (int k = 0; k < 6; k++) arr勾选[k] = (value[k] == '1');
                        }
                    }
                    else if (key == "gap") double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d间距);
                    else if (key == "theme") s主题 = value;
                    else if (key == "topmost") b置顶 = (value == "1");
                }
                if (d间距 < 0.0 || d间距 > 500.0) d间距 = 0.0;
                if (s主题 != "auto" && s主题 != "light" && s主题 != "dark") s主题 = "auto";
                if (!arr勾选[(int)e主视图]) arr勾选[(int)e主视图] = true;
            }
            catch
            {
                d间距 = 0.0;
            }
        }

        private void 存设置()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("main=" + QuickViewEngine.FaceKeys[(int)e主视图]);
                string s勾 = "";
                for (int i = 0; i < 6; i++) s勾 += (arr勾选[i] ? "1" : "0");
                sb.AppendLine("checked=" + s勾);
                sb.AppendLine("gap=" + d间距.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("theme=" + s主题);
                sb.AppendLine("topmost=" + (b置顶 ? "1" : "0"));
                File.WriteAllText(设置路径(), sb.ToString(), Encoding.UTF8);
            }
            catch
            {
            }
        }
    }
}