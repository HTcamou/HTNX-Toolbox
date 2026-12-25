//=====================================================================
//  HTNX工具箱 —— 视图排版（LayoutTool）
//  作用：选中多个图纸视图后，按原布局整理行列、可调间距。
//        只移动视图本身；视图上已有的尺寸/注释会跟着视图走，
//        不修改尺寸文字、公差或关联关系。
//  适用：Siemens NX 2306（NX Open .NET WinForms）
//  编译：build.ps1 会把本文件和 NoteTool.cs、TolTool.cs 一起编进
//        NoteTool.Core.dll，外层 LayoutTool.dll 负责加载本面板。
//=====================================================================
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;
using NXOpen.UF;
using Label = System.Windows.Forms.Label;

namespace NoteTool.Core
{
    /// <summary>视图排版入口：由 LayoutTool.dll 反射调用。</summary>
    public static class LayoutCoreEntry
    {
        public static Form CreateForm(string baseDir)
        {
            LayoutForm.IconBaseDir = baseDir;
            return new LayoutForm();
        }
    }

    /// <summary>
    /// 视图排版面板：保留原行列布局 + 可调水平/垂直间距 + 撤销上次排布。
    /// 尺寸不单独移动，只跟随所属视图；这样不会破坏尺寸文字/公差/关联。
    /// </summary>
    public class LayoutForm : Form
    {
        public static string IconBaseDir = "";

        private Label lblPart;
        private Label lblHint;
        private Label lblSelection;
        private Label lblStatus;

        private Label lblGapX;
        private Label lblGapY;
        private Label lblCols;
        private Label lblUnitX;
        private Label lblUnitY;
        private Label lblUnitCols;
        private Label lblCardHint;

        private TextBox txtGapX;
        private TextBox txtGapY;
        private TextBox txtCols;
        private InputShell shellGapX;
        private InputShell shellGapY;
        private InputShell shellCols;

        private CardPanel cardSettings;
        private RoundButton btnApply;
        private RoundButton btnPreview;
        private RoundButton btnUndo;
        private RoundButton btnRefresh;
        private RoundButton btnClose;
        private RoundButton btnTheme;
        private PillToggle chkTopMost;

        private System.Windows.Forms.Timer selectionTimer;
        private List<UndoMove> lastMoves = new List<UndoMove>();
        private List<AnnotationMove> lastAnnotationMoves = new List<AnnotationMove>();
        private bool previewShown = false;
        private string lastViewKey = "";
        private int lastAutoDimCount = 0;
        private int lastAutoNoteCount = 0;

        private double gapX = 20.0;
        private double gapY = 20.0;
        private int columnCount = 0;
        private string themeMode = "auto";
        private bool topMost = true;

        public LayoutForm()
        {
            LoadSettings();
            UiTheme.Apply(themeMode);
            Icon = PluginIcon.Load(IconBaseDir, "nx_layout_32");

            Text = "HTNX工具箱 · 视图排版";
            Font = new Font("Microsoft YaHei", 9f);
            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(560, 350);
            MinimumSize = new Size(500, 330);
            TopMost = topMost;

            BuildUi();
            ApplyTheme();
            LayoutUi();

            selectionTimer = new System.Windows.Forms.Timer();
            selectionTimer.Interval = 600;
            selectionTimer.Tick += delegate { if (Visible) UpdateSelectionInfo(); };
            selectionTimer.Start();

            UpdatePartInfo();
            UpdateSelectionInfo();
            lblStatus.Text = "只选视图即可；可先点“预览占用框”确认范围。";

            FormClosed += delegate
            {
                if (previewShown) ClearPreview();
                if (selectionTimer != null)
                {
                    selectionTimer.Stop();
                    selectionTimer.Dispose();
                    selectionTimer = null;
                }
            };
        }

        private void BuildUi()
        {
            lblPart = new Label();
            lblPart.AutoSize = false;
            lblPart.TextAlign = ContentAlignment.MiddleLeft;
            lblPart.Font = new Font("Microsoft YaHei", 9f, FontStyle.Bold);
            Controls.Add(lblPart);

            btnTheme = new RoundButton();
            btnTheme.Text = "◐";
            btnTheme.Click += delegate { ThemeClicked(); };
            Controls.Add(btnTheme);

            chkTopMost = new PillToggle();
            chkTopMost.Text = "置顶";
            chkTopMost.Checked = topMost;
            chkTopMost.CheckedChanged += delegate
            {
                topMost = chkTopMost.Checked;
                TopMost = topMost;
                SaveSettings();
            };
            Controls.Add(chkTopMost);

            lblHint = new Label();
            lblHint.AutoSize = false;
            lblHint.TextAlign = ContentAlignment.MiddleLeft;
            lblHint.Text = "只选视图即可；关联尺寸/注释自动带入。同列视图中心 X 对齐、同行视图中心 Y 对齐，外框只用于算间距。";
            Controls.Add(lblHint);

            cardSettings = new CardPanel();
            Controls.Add(cardSettings);

            lblGapX = MakeCardLabel("水平间距");
            lblGapY = MakeCardLabel("垂直间距");
            lblCols = MakeCardLabel("列数");
            lblUnitX = MakeCardLabel("mm");
            lblUnitY = MakeCardLabel("mm");
            lblUnitCols = MakeCardLabel("0=原布局");
            lblCardHint = MakeCardLabel("列数 0=保留原行列；同列中心 X、同行中心 Y 对齐，外框只算间距。");

            cardSettings.Controls.Add(lblGapX);
            cardSettings.Controls.Add(lblGapY);
            cardSettings.Controls.Add(lblCols);
            cardSettings.Controls.Add(lblUnitX);
            cardSettings.Controls.Add(lblUnitY);
            cardSettings.Controls.Add(lblUnitCols);
            cardSettings.Controls.Add(lblCardHint);

            txtGapX = MakeTextBox(gapX.ToString("0.##", CultureInfo.InvariantCulture));
            txtGapY = MakeTextBox(gapY.ToString("0.##", CultureInfo.InvariantCulture));
            txtCols = MakeTextBox(columnCount.ToString(CultureInfo.InvariantCulture));
            shellGapX = new InputShell(txtGapX);
            shellGapY = new InputShell(txtGapY);
            shellCols = new InputShell(txtCols);
            cardSettings.Controls.Add(shellGapX);
            cardSettings.Controls.Add(shellGapY);
            cardSettings.Controls.Add(shellCols);

            lblSelection = new Label();
            lblSelection.AutoSize = false;
            lblSelection.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblSelection);

            lblStatus = new Label();
            lblStatus.AutoSize = false;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lblStatus);

            btnApply = new RoundButton();
            btnApply.Text = "重新排布";
            btnApply.Accent = true;
            btnApply.Click += delegate { ApplyClicked(); };
            Controls.Add(btnApply);

            btnPreview = new RoundButton();
            btnPreview.Text = "预览占用框";
            btnPreview.Click += delegate { PreviewClicked(); };
            Controls.Add(btnPreview);

            btnUndo = new RoundButton();
            btnUndo.Text = "撤销上次";
            btnUndo.Enabled = false;
            btnUndo.Click += delegate { UndoClicked(); };
            Controls.Add(btnUndo);

            btnRefresh = new RoundButton();
            btnRefresh.Text = "刷新选择";
            btnRefresh.Click += delegate
            {
                UpdatePartInfo();
                UpdateSelectionInfo();
                lblStatus.Text = "已刷新当前选择。";
            };
            Controls.Add(btnRefresh);

            btnClose = new RoundButton();
            btnClose.Text = "关闭";
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);
        }

        private static Label MakeCardLabel(string text)
        {
            Label label = new Label();
            label.AutoSize = false;
            label.Text = text;
            label.TextAlign = ContentAlignment.MiddleLeft;
            return label;
        }

        private static TextBox MakeTextBox(string text)
        {
            TextBox box = new TextBox();
            box.Text = text;
            box.BorderStyle = BorderStyle.None;
            box.TextAlign = HorizontalAlignment.Left;
            return box;
        }

        private void LayoutUi()
        {
            int m = 18;
            int w = ClientSize.Width;
            int top = m;

            btnTheme.SetBounds(w - m - 30, top, 30, 24);
            chkTopMost.SetBounds(btnTheme.Left - 8 - 68, top, 68, 24);
            lblPart.SetBounds(m, top, chkTopMost.Left - m - 8, 24);

            lblHint.SetBounds(m, top + 30, w - 2 * m, 22);

            cardSettings.SetBounds(m, top + 62, w - 2 * m, 109);
            int cw = cardSettings.Width;
            int cx = 12;
            int cy = 12;

            lblGapX.SetBounds(cx, cy, 62, 24);
            shellGapX.SetBounds(cx + 62, cy, 66, 24);
            lblUnitX.SetBounds(cx + 132, cy, 30, 24);

            lblGapY.SetBounds(cx + 178, cy, 62, 24);
            shellGapY.SetBounds(cx + 240, cy, 66, 24);
            lblUnitY.SetBounds(cx + 310, cy, 30, 24);

            lblCols.SetBounds(cx + 356, cy, 36, 24);
            shellCols.SetBounds(cx + 392, cy, 58, 24);
            lblUnitCols.SetBounds(cx + 454, cy, 64, 24);

            lblCardHint.SetBounds(cx, cy + 42, cw - 2 * cx, 22);

            int sy = cardSettings.Bottom + 14;
            lblSelection.SetBounds(m, sy, w - 2 * m, 24);
            lblStatus.SetBounds(m, sy + 28, w - 2 * m, 44);

            int bh = 30;
            int by = ClientSize.Height - m - bh;
            btnClose.SetBounds(w - m - 68, by, 68, bh);
            btnRefresh.SetBounds(btnClose.Left - 8 - 86, by, 86, bh);
            btnUndo.SetBounds(btnRefresh.Left - 8 - 92, by, 92, bh);
            btnPreview.SetBounds(btnUndo.Left - 8 - 94, by, 94, bh);
            btnApply.SetBounds(btnPreview.Left - 8 - 108, by, 108, bh);
        }

        private void ApplyTheme()
        {
            UiTheme.Apply(themeMode);
            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;

            Label[] labels = new Label[] { lblPart, lblHint, lblSelection, lblStatus,
                lblGapX, lblGapY, lblCols, lblUnitX, lblUnitY, lblUnitCols, lblCardHint };
            for (int i = 0; i < labels.Length; i++)
            {
                if (labels[i] == null) continue;
                labels[i].ForeColor = (labels[i] == lblStatus || labels[i] == lblHint || labels[i] == lblCardHint)
                    ? UiTheme.SubText : UiTheme.Text;
                labels[i].BackColor = Color.Transparent;
            }

            if (cardSettings != null) cardSettings.Invalidate();
            if (shellGapX != null) shellGapX.ApplyTheme();
            if (shellGapY != null) shellGapY.ApplyTheme();
            if (shellCols != null) shellCols.ApplyTheme();
            if (chkTopMost != null) chkTopMost.Invalidate();
            if (btnTheme != null) btnTheme.Invalidate();
            if (btnApply != null) btnApply.Invalidate();
            if (btnPreview != null) btnPreview.Invalidate();
            if (btnUndo != null) btnUndo.Invalidate();
            if (btnRefresh != null) btnRefresh.Invalidate();
            if (btnClose != null) btnClose.Invalidate();
        }

        private void ThemeClicked()
        {
            if (themeMode == "auto") themeMode = "light";
            else if (themeMode == "light") themeMode = "dark";
            else themeMode = "auto";

            ApplyTheme();
            SaveSettings();
            string label = themeMode == "auto" ? "跟随系统" : (themeMode == "light" ? "浅色" : "深色");
            lblStatus.Text = "界面主题：" + label;
        }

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
                try
                {
                    DrawingSheet sheet = work.DrawingSheets.CurrentDrawingSheet;
                    if (sheet != null && !string.IsNullOrEmpty(sheet.Name)) info += "  /  图纸：" + sheet.Name;
                }
                catch
                {
                }
                lblPart.Text = info;
            }
            catch
            {
                lblPart.Text = "未打开部件";
            }
        }

        private void UpdateSelectionInfo()
        {
            int viewCount = 0;
            int dimCount = 0;
            int noteCount = 0;
            try
            {
                List<DraftingView> views = NxHelper.GetSelectedViews();
                viewCount = views.Count;

                // 只在“选中的视图集合”发生变化时统计一次，避免 600ms 定时器反复扫全图尺寸。
                string viewKey = "";
                for (int i = 0; i < views.Count; i++)
                {
                    try { viewKey += views[i].Tag.ToString() + "|"; }
                    catch { }
                }
                if (viewKey != lastViewKey)
                {
                    lastViewKey = viewKey;
                    lastAutoDimCount = 0;
                    lastAutoNoteCount = 0;
                    if (views.Count > 0)
                        CountAssociatedObjects(views, out lastAutoDimCount, out lastAutoNoteCount);
                }
                dimCount = lastAutoDimCount;
                noteCount = lastAutoNoteCount;
            }
            catch
            {
                viewCount = 0;
                dimCount = 0;
                noteCount = 0;
                lastViewKey = "";
            }

            if (viewCount == 0)
            {
                lblSelection.Text = "已选：视图 0 个   ·   先选视图，尺寸/注释会自动关联";
            }
            else
            {
                lblSelection.Text = "已选：视图 " + viewCount + " 个   ·   自动关联：尺寸 "
                    + dimCount + " 个、注释 " + noteCount + " 个";
            }
            btnApply.Enabled = viewCount >= 2;
        }

        /// <summary>
        /// 统计选中视图自动关联的尺寸/注释数量，仅用于面板提示。
        /// 真正排布时由 AddDimensionAndAnnotationBounds 再按同一关联规则取外框。
        /// </summary>
        private static void CountAssociatedObjects(List<DraftingView> views, out int dimCount, out int noteCount)
        {
            dimCount = 0;
            noteCount = 0;
            Part work = NxHelper.WorkPart;
            if (work == null || views == null || views.Count == 0) return;

            List<Tag> viewTags = new List<Tag>();
            List<double[]> viewBoxes = new List<double[]>();
            for (int i = 0; i < views.Count; i++)
            {
                viewTags.Add(views[i].Tag);
                double left, bottom, right, top;
                if (TryGetViewBounds(views[i], out left, out bottom, out right, out top))
                    viewBoxes.Add(new double[] { left, bottom, right, top });
                else
                    viewBoxes.Add(null);
            }

            List<Tag> countedDims = new List<Tag>();
            try
            {
                Dimension[] dims = work.Dimensions.ToArray();
                for (int i = 0; i < dims.Length; i++)
                {
                    Dimension dim = dims[i];
                    if (dim == null) continue;
                    bool associated = false;

                    try
                    {
                        Associativity a = dim.GetFirstAssociativity();
                        if (a != null)
                        {
                            DraftingView dv = a.ObjectView as DraftingView;
                            if (dv != null && viewTags.Contains(dv.Tag)) associated = true;
                        }
                    }
                    catch
                    {
                    }
                    if (!associated)
                    {
                        try
                        {
                            Associativity a = dim.GetSecondAssociativity();
                            if (a != null)
                            {
                                DraftingView dv = a.ObjectView as DraftingView;
                                if (dv != null && viewTags.Contains(dv.Tag)) associated = true;
                            }
                        }
                        catch
                        {
                        }
                    }
                    if (!associated)
                    {
                        try
                        {
                            Point3d origin = dim.AnnotationOrigin;
                            for (int j = 0; j < viewBoxes.Count; j++)
                            {
                                double[] b = viewBoxes[j];
                                if (b == null) continue;
                                if (origin.X >= b[0] - 25.0 && origin.X <= b[2] + 25.0 &&
                                    origin.Y >= b[1] - 25.0 && origin.Y <= b[3] + 25.0)
                                {
                                    associated = true;
                                    break;
                                }
                            }
                        }
                        catch
                        {
                        }
                    }

                    if (associated && !countedDims.Contains(dim.Tag)) countedDims.Add(dim.Tag);
                }
            }
            catch
            {
            }
            dimCount = countedDims.Count;

            List<Tag> countedNotes = new List<Tag>();
            UFSession uf = UFSession.GetUFSession();
            for (int i = 0; i < views.Count; i++)
            {
                try
                {
                    int count;
                    Tag[] tags;
                    uf.Draw.AskViewNotes(views[i].Tag, out count, out tags);
                    for (int j = 0; j < count; j++)
                        if (!countedNotes.Contains(tags[j])) countedNotes.Add(tags[j]);
                }
                catch
                {
                }
            }
            noteCount = countedNotes.Count;
        }

        private bool ParseSettings()
        {
            double x, y;
            int cols;
            if (!double.TryParse(txtGapX.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out x))
            {
                lblStatus.Text = "水平间距不是数字。";
                txtGapX.Focus();
                return false;
            }
            if (!double.TryParse(txtGapY.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out y))
            {
                lblStatus.Text = "垂直间距不是数字。";
                txtGapY.Focus();
                return false;
            }
            if (!int.TryParse(txtCols.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out cols))
            {
                lblStatus.Text = "列数不是整数（0 表示自动）。";
                txtCols.Focus();
                return false;
            }

            if (x < 0.0) x = 0.0;
            if (y < 0.0) y = 0.0;
            if (x > 500.0) x = 500.0;
            if (y > 500.0) y = 500.0;
            if (cols < 0) cols = 0;
            if (cols > 20) cols = 20;

            gapX = x;
            gapY = y;
            columnCount = cols;
            txtGapX.Text = gapX.ToString("0.##", CultureInfo.InvariantCulture);
            txtGapY.Text = gapY.ToString("0.##", CultureInfo.InvariantCulture);
            txtCols.Text = columnCount.ToString(CultureInfo.InvariantCulture);
            SaveSettings();
            return true;
        }

        /// <summary>
        /// 在图纸上画临时预览框：橙色=视图+关联尺寸/注释的占用外框。
        /// 预览只是临时显示，不会移动视图，也不会改图纸对象。
        /// </summary>
        private void PreviewClicked()
        {
            if (previewShown)
            {
                ClearPreview();
                lblStatus.Text = "已清除预览框。";
                return;
            }

            List<DraftingView> selected = NxHelper.GetSelectedViews();
            if (selected.Count < 1)
            {
                lblStatus.Text = "先选中至少 1 个视图，再预览占用框。";
                return;
            }

            List<string> errors = new List<string>();
            lblStatus.Text = "正在计算视图 + 尺寸外框...";
            Application.DoEvents();
            int dimensionCount = 0;
            List<ViewBox> boxes = BuildBoxes(selected, errors, out dimensionCount);
            if (boxes.Count < 1)
            {
                lblStatus.Text = "没有取到有效视图边框，无法预览。";
                return;
            }

            // 预览也按“当前间距/列数”先算一遍目标位置，画的是排布后的占用框；
            // 这样把间距改成 0 时，预览框之间就能直接看到贴边，而不是仍然显示当前位置。
            double sheetLength = 0.0;
            double sheetHeight = 0.0;
            try
            {
                Part work = NxHelper.WorkPart;
                if (work != null && work.DrawingSheets.CurrentDrawingSheet != null)
                {
                    sheetLength = work.DrawingSheets.CurrentDrawingSheet.Length;
                    sheetHeight = work.DrawingSheets.CurrentDrawingSheet.Height;
                }
            }
            catch
            {
            }

            int previewCols;
            int previewRows;
            if (columnCount > 0)
            {
                previewCols = Math.Min(columnCount, boxes.Count);
                if (previewCols < 1) previewCols = 1;
                previewRows = BuildForcedGrid(boxes, previewCols, gapX, gapY, sheetLength, sheetHeight);
            }
            else
            {
                previewRows = BuildPreservedGrid(boxes, gapX, gapY, sheetLength, sheetHeight, out previewCols);
            }

            // 重画前先清掉上一轮临时线，避免预览框叠在一起。
            ClearPreview();
            for (int i = 0; i < boxes.Count; i++)
            {
                ViewBox box = boxes[i];
                double dx = box.TargetLeft - box.ViewLeft;
                double dy = box.TargetTop - box.ViewTop;

                // 只画“视图 + 尺寸/注释”的占用框，不再把视图边框也画成一个大框，
                // 避免和图框/选择框混在一起看不清。
                DrawTempRect(box.Left + dx, box.Bottom + dy,
                             box.Right + dx, box.Top + dy, 6);

                string name = "";
                try { name = box.View.Name; } catch { name = "视图" + (i + 1); }
                string text = name + "  " + box.Width.ToString("0.#") + "×" + box.Height.ToString("0.#");
                DrawTempText(text, box.Left + dx + 1.0, box.Top + dy + 1.0, 6);
            }

            previewShown = true;
            if (btnPreview != null) btnPreview.Text = "清除预览";
            string msg = "预览：" + boxes.Count + " 个视图，按 " + previewCols + " 列 × " + previewRows +
                         " 行、水平 " + gapX.ToString("0.##") + " / 垂直 " + gapY.ToString("0.##") +
                         " mm 排布后的占用框（橙色）。";
            if (dimensionCount > 0) msg += " 关联尺寸 " + dimensionCount + " 个。";
            if (errors.Count > 0) msg += " 有 " + errors.Count + " 个视图取框失败。";
            lblStatus.Text = msg;
        }

        private void ClearPreview()
        {
            try { UFSession.GetUFSession().Disp.Refresh(); }
            catch { }
            previewShown = false;
            if (btnPreview != null) btnPreview.Text = "预览占用框";
        }

        private static void DrawTempRect(double left, double bottom, double right, double top, int color)
        {
            DrawTempLine(left, bottom, right, bottom, color);
            DrawTempLine(right, bottom, right, top, color);
            DrawTempLine(right, top, left, top, color);
            DrawTempLine(left, top, left, bottom, color);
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
                uf.DisplayTemporaryLine(NXOpen.Tag.Null, UFDisp.ViewType.UseWorkView,
                    new double[] { x1, y1, 0.0 }, new double[] { x2, y2, 0.0 }, ref props);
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
                uf.DisplayTemporaryText(NXOpen.Tag.Null, UFDisp.ViewType.UseWorkView, text,
                    new double[] { x, y, 0.0 }, UFDisp.TextRef.Bottomleft, ref props, 4.0, 0);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 从当前选中的视图构建排版用 ViewBox，并把关联尺寸/注释的外框并进去。
        /// 预览和真正排布共用这一份计算，避免“预览看到的”和“实际排的”不一致。
        /// </summary>
        private static List<ViewBox> BuildBoxes(List<DraftingView> selected, List<string> errors,
                                                out int dimensionCount)
        {
            dimensionCount = 0;
            List<ViewBox> boxes = new List<ViewBox>();
            if (selected == null) return boxes;
            if (errors == null) errors = new List<string>();

            for (int i = 0; i < selected.Count; i++)
            {
                DraftingView view = selected[i];
                double left, bottom, right, top;
                if (!TryGetViewBounds(view, out left, out bottom, out right, out top))
                {
                    string name = "";
                    try { name = view.Name; } catch { }
                    errors.Add((string.IsNullOrEmpty(name) ? "第" + (i + 1) + "个视图" : name) + "：取不到视图边框");
                    continue;
                }

                ViewBox box = new ViewBox();
                box.View = view;
                box.ViewLeft = left;
                box.ViewBottom = bottom;
                box.ViewRight = right;
                box.ViewTop = top;
                box.ViewWidth = right - left;
                box.ViewHeight = top - bottom;
                box.Left = left;
                box.Bottom = bottom;
                box.Right = right;
                box.Top = top;
                box.Width = right - left;
                box.Height = top - bottom;
                try { box.Reference = view.GetDrawingReferencePoint(); }
                catch { box.Reference = new Point3d((left + right) / 2.0, (bottom + top) / 2.0, 0.0); }
                boxes.Add(box);
            }

            if (boxes.Count > 0)
            {
                try { dimensionCount = AddDimensionAndAnnotationBounds(NxHelper.WorkPart, boxes); }
                catch { }
            }
            return boxes;
        }

        private void ApplyClicked()
        {
            if (!ParseSettings()) return;
            if (previewShown) ClearPreview();

            List<DraftingView> selected = NxHelper.GetSelectedViews();
            if (selected.Count < 2)
            {
                lblStatus.Text = "至少选中 2 个视图再排布。";
                return;
            }

            List<string> errors = new List<string>();
            lblStatus.Text = "正在计算视图 + 尺寸外框...";
            Application.DoEvents();
            int dimensionCount = 0;
            List<ViewBox> boxes = BuildBoxes(selected, errors, out dimensionCount);

            if (boxes.Count < 2)
            {
                lblStatus.Text = "有效视图不足 2 个，未排布。";
                return;
            }

            double sheetLength = 0.0;
            double sheetHeight = 0.0;
            try
            {
                Part work = NxHelper.WorkPart;
                if (work != null && work.DrawingSheets.CurrentDrawingSheet != null)
                {
                    sheetLength = work.DrawingSheets.CurrentDrawingSheet.Length;
                    sheetHeight = work.DrawingSheets.CurrentDrawingSheet.Height;
                }
            }
            catch
            {
            }

            int cols;
            int rows;
            if (columnCount > 0)
            {
                // 用户明确填了列数：才做强制网格重排；0 默认保留原行列。
                cols = Math.Min(columnCount, boxes.Count);
                if (cols < 1) cols = 1;
                rows = BuildForcedGrid(boxes, cols, gapX, gapY, sheetLength, sheetHeight);
            }
            else
            {
                rows = BuildPreservedGrid(boxes, gapX, gapY, sheetLength, sheetHeight, out cols);
            }

            List<UndoMove> originals = new List<UndoMove>();
            Part workPart = null;
            try { workPart = NxHelper.WorkPart; } catch { }
            // 在移动视图前把关联尺寸/注释的原始原点记下来：
            // MoveView 有时只带视图几何，个别尺寸或自由注释不会跟着走，
            // 后面统一按“原点 + 视图位移”校正；撤销时也按原始原点恢复。
            List<AnnotationMove> annotationMoves = CollectAnnotationMoves(workPart, boxes);
            int moved = 0;
            for (int i = 0; i < boxes.Count; i++)
            {
                ViewBox box = boxes[i];
                // TargetLeft/TargetTop 是“视图边框”的目标位置；box.Left/Top 此时
                // 已经并入了尺寸外框，不能用它相减，否则视图会额外偏出外框边距。
                double dx = box.TargetLeft - box.ViewLeft;
                double dy = box.TargetTop - box.ViewTop;

                UndoMove undo = new UndoMove();
                undo.View = box.View;
                undo.Reference = box.Reference;

                try
                {
                    box.View.MoveView(new Point3d(box.Reference.X + dx,
                        box.Reference.Y + dy, box.Reference.Z));
                    // MoveView 只改视图；必须刷新显示，尺寸/注释才会跟着重画到新位置。
                    try { box.View.UpdateDisplay(); } catch { }
                    originals.Add(undo);
                    moved++;
                }
                catch (Exception ex)
                {
                    string name = "";
                    try { name = box.View.Name; } catch { }
                    errors.Add((string.IsNullOrEmpty(name) ? "第" + (i + 1) + "个视图" : name)
                        + "：" + ex.Message);
                }
            }

            lastMoves = originals;
            lastAnnotationMoves = annotationMoves;
            btnUndo.Enabled = lastMoves.Count > 0;

            // MoveView 之后统一校正一遍：已经跟过去的不会重复移动，
            // 没跟过去的尺寸/注释按原位移一次补齐。
            ApplyAnnotationMoves(workPart, annotationMoves);

            try
            {
                Part work = NxHelper.WorkPart;
                if (work != null) work.Views.Refresh();
            }
            catch
            {
            }

            string msg = (columnCount > 0 ? "已按 " + cols + " 列强制排布 " : "已按原行列整理 ")
                + moved + "/" + boxes.Count + " 个视图，"
                + cols + " 列 × " + rows + " 行，间距 " + gapX.ToString("0.##") + " / " + gapY.ToString("0.##") + " mm；同列中心/同行中心已对齐。";
            if (dimensionCount > 0)
                msg += " 已计入 " + dimensionCount + " 个尺寸外框。";
            if (annotationMoves.Count > 0)
                msg += " 已核对 " + annotationMoves.Count + " 个尺寸/注释位置。";
            if (errors.Count > 0)
            {
                msg += " 异常 " + errors.Count + " 个：" + errors[0];
                if (errors.Count > 1) msg += " 等";
            }
            lblStatus.Text = msg;
            UpdateSelectionInfo();
        }

        private static int BuildForcedGrid(List<ViewBox> boxes, int cols, double gapX, double gapY,
                                           double sheetLength, double sheetHeight)
        {
            // 只有用户明确填了列数才走这里：保持原来的“从上到下、从左到右”排序。
            boxes.Sort(delegate(ViewBox a, ViewBox b)
            {
                if (Math.Abs(a.Top - b.Top) > 0.01) return b.Top.CompareTo(a.Top);
                return a.Left.CompareTo(b.Left);
            });

            int rows = (boxes.Count + cols - 1) / cols;
            for (int i = 0; i < boxes.Count; i++)
            {
                boxes[i].Row = i / cols;
                boxes[i].Col = i % cols;
            }
            ApplyGridTargets(boxes, cols, rows, gapX, gapY, sheetLength, sheetHeight);
            return rows;
        }

        /// <summary>
        /// 保留原行列：先按视图中心 Y 分行、按中心 X 分列，行列顺序不变；
        /// 只把同一行/同一列里的间距整理到设定值，不再把所有视图压成新的网格。
        /// </summary>
        private static int BuildPreservedGrid(List<ViewBox> boxes, double gapX, double gapY,
                                               double sheetLength, double sheetHeight,
                                               out int cols)
        {
            List<List<ViewBox>> rows = GroupRows(boxes);
            List<List<ViewBox>> columns = GroupColumns(boxes);

            for (int r = 0; r < rows.Count; r++)
                for (int i = 0; i < rows[r].Count; i++)
                    rows[r][i].Row = r;

            for (int c = 0; c < columns.Count; c++)
                for (int i = 0; i < columns[c].Count; i++)
                    columns[c][i].Col = c;

            cols = Math.Max(1, columns.Count);
            int rowCount = Math.Max(1, rows.Count);
            ApplyGridTargets(boxes, cols, rowCount, gapX, gapY, sheetLength, sheetHeight);
            return rowCount;
        }

        private static List<List<ViewBox>> GroupRows(List<ViewBox> boxes)
        {
            List<ViewBox> sorted = new List<ViewBox>(boxes);
            sorted.Sort(delegate(ViewBox a, ViewBox b)
            {
                // 先按视图中心 Y 分行，中心相同再按顶边/左边；
                // 这样高度不同的视图也不会因为顶边对齐被误判成同一行。
                double ac = (a.ViewTop + a.ViewBottom) * 0.5;
                double bc = (b.ViewTop + b.ViewBottom) * 0.5;
                if (Math.Abs(ac - bc) > 0.01) return bc.CompareTo(ac);
                if (Math.Abs(a.ViewTop - b.ViewTop) > 0.01) return b.ViewTop.CompareTo(a.ViewTop);
                return a.ViewLeft.CompareTo(b.ViewLeft);
            });

            List<List<ViewBox>> groups = new List<List<ViewBox>>();
            for (int i = 0; i < sorted.Count; i++)
            {
                ViewBox box = sorted[i];
                bool placed = false;
                if (groups.Count > 0)
                {
                    List<ViewBox> last = groups[groups.Count - 1];
                    double sumTop = 0.0;
                    double sumCenter = 0.0;
                    double maxHeight = 0.0;
                    for (int j = 0; j < last.Count; j++)
                    {
                        sumTop += last[j].ViewTop;
                        sumCenter += (last[j].ViewTop + last[j].ViewBottom) / 2.0;
                        if (last[j].ViewHeight > maxHeight) maxHeight = last[j].ViewHeight;
                    }
                    double avgTop = sumTop / last.Count;
                    double avgCenter = sumCenter / last.Count;
                    double center = (box.ViewTop + box.ViewBottom) / 2.0;
                    bool sameCenter = Math.Abs(center - avgCenter) <=
                                      Math.Max(8.0, 0.30 * Math.Max(box.ViewHeight, maxHeight));
                    bool sameTop = Math.Abs(box.ViewTop - avgTop) <= 8.0;
                    if (sameCenter || sameTop)
                    {
                        last.Add(box);
                        placed = true;
                    }
                }
                if (!placed)
                {
                    List<ViewBox> group = new List<ViewBox>();
                    group.Add(box);
                    groups.Add(group);
                }
            }
            return groups;
        }

        private static List<List<ViewBox>> GroupColumns(List<ViewBox> boxes)
        {
            List<ViewBox> sorted = new List<ViewBox>(boxes);
            sorted.Sort(delegate(ViewBox a, ViewBox b)
            {
                // 先按视图中心 X 分列，中心相同再按左边/上边；
                // 这样宽度不同的视图不会因为左边对齐被误判成同一列。
                double ac = (a.ViewLeft + a.ViewRight) * 0.5;
                double bc = (b.ViewLeft + b.ViewRight) * 0.5;
                if (Math.Abs(ac - bc) > 0.01) return ac.CompareTo(bc);
                if (Math.Abs(a.ViewLeft - b.ViewLeft) > 0.01) return a.ViewLeft.CompareTo(b.ViewLeft);
                return a.ViewTop.CompareTo(b.ViewTop);
            });

            List<List<ViewBox>> groups = new List<List<ViewBox>>();
            for (int i = 0; i < sorted.Count; i++)
            {
                ViewBox box = sorted[i];
                bool placed = false;
                if (groups.Count > 0)
                {
                    List<ViewBox> last = groups[groups.Count - 1];
                    double sumLeft = 0.0;
                    double sumCenter = 0.0;
                    double maxWidth = 0.0;
                    for (int j = 0; j < last.Count; j++)
                    {
                        sumLeft += last[j].ViewLeft;
                        sumCenter += (last[j].ViewLeft + last[j].ViewRight) / 2.0;
                        if (last[j].ViewWidth > maxWidth) maxWidth = last[j].ViewWidth;
                    }
                    double avgLeft = sumLeft / last.Count;
                    double avgCenter = sumCenter / last.Count;
                    double center = (box.ViewLeft + box.ViewRight) / 2.0;
                    bool sameCenter = Math.Abs(center - avgCenter) <=
                                      Math.Max(8.0, 0.30 * Math.Max(box.ViewWidth, maxWidth));
                    bool sameLeft = Math.Abs(box.ViewLeft - avgLeft) <= 8.0;
                    if (sameCenter || sameLeft)
                    {
                        last.Add(box);
                        placed = true;
                    }
                }
                if (!placed)
                {
                    List<ViewBox> group = new List<ViewBox>();
                    group.Add(box);
                    groups.Add(group);
                }
            }
            return groups;
        }

        /// <summary>
        /// 把“视图关联的尺寸、注释、视图标签”的真实外框并进视图占用框。
        /// 尺寸的 UFModl.AskBoundingBox 返回图纸坐标，包含尺寸线、箭头和文字，
        /// 所以不会只按视图边框算间距而导致尺寸互相压住。
        /// </summary>
        private static int AddDimensionAndAnnotationBounds(Part work, List<ViewBox> boxes)
        {
            if (work == null || boxes == null || boxes.Count == 0) return 0;

            Dictionary<Tag, ViewBox> byTag = new Dictionary<Tag, ViewBox>();
            for (int i = 0; i < boxes.Count; i++)
            {
                try { byTag[boxes[i].View.Tag] = boxes[i]; }
                catch { }
            }

            List<Tag> counted = new List<Tag>();
            Dimension[] dimensions = null;
            try { dimensions = work.Dimensions.ToArray(); }
            catch { }

            if (dimensions != null)
            {
                for (int i = 0; i < dimensions.Length; i++)
                {
                    Dimension dim = dimensions[i];
                    if (dim == null) continue;

                    DraftingView primaryView = GetOwnerView(dim, true);
                    DraftingView secondaryView = GetOwnerView(dim, false);
                    bool hasAnyOwner = primaryView != null || secondaryView != null;
                    ViewBox primaryBox = null;
                    ViewBox secondaryBox = null;
                    if (primaryView != null) byTag.TryGetValue(primaryView.Tag, out primaryBox);
                    if (secondaryView != null) byTag.TryGetValue(secondaryView.Tag, out secondaryBox);

                    List<ViewBox> owners = new List<ViewBox>();
                    if (primaryBox != null) owners.Add(primaryBox);
                    if (secondaryBox != null && secondaryBox != primaryBox) owners.Add(secondaryBox);

                    if (owners.Count == 0 && !hasAnyOwner)
                    {
                        // 只有确实没有归属视图的尺寸才按原点兜底；兜底范围也要收紧，
                        // 否则只选下方视图时，会把上方视图的尺寸也吞进来。
                        try
                        {
                            Point3d origin = dim.AnnotationOrigin;
                            for (int j = 0; j < boxes.Count; j++)
                            {
                                ViewBox box = boxes[j];
                                if (origin.X >= box.ViewLeft - 5.0 && origin.X <= box.ViewRight + 5.0 &&
                                    origin.Y >= box.ViewBottom - 5.0 && origin.Y <= box.ViewTop + 5.0)
                                {
                                    owners.Add(box);
                                }
                            }
                        }
                        catch
                        {
                        }
                    }
                    else if (primaryBox == null && secondaryBox != null)
                    {
                        // 只选中了“第二关联视图”，第一关联视图在别的视图上：
                        // 只有标注原点确实落在这个视图里才算，避免把邻近视图的尺寸带进来。
                        if (!IsAnnotationNearView(dim, secondaryBox, 3.0))
                            owners.Clear();
                    }

                    if (owners.Count == 0) continue;

                    double left, bottom, right, top;
                    if (!TryGetObjectBounds(dim.Tag, out left, out bottom, out right, out top)) continue;

                    for (int j = 0; j < owners.Count; j++)
                        UnionBoundsClipped(owners[j], left, bottom, right, top);

                    if (!counted.Contains(dim.Tag)) counted.Add(dim.Tag);
                }
            }

            // 视图自己的注释/标签也占地方；只取 AskViewNotes 返回的、确实挂在视图上的对象。
            UFSession uf = UFSession.GetUFSession();
            for (int i = 0; i < boxes.Count; i++)
            {
                DraftingView view = boxes[i].View;
                try
                {
                    int noteCount;
                    Tag[] noteTags;
                    uf.Draw.AskViewNotes(view.Tag, out noteCount, out noteTags);
                    for (int j = 0; j < noteCount; j++)
                    {
                        double left, bottom, right, top;
                        if (TryGetObjectBounds(noteTags[j], out left, out bottom, out right, out top))
                            UnionBoundsClipped(boxes[i], left, bottom, right, top);
                    }
                }
                catch
                {
                }

                try
                {
                    Tag labelTag;
                    uf.Draw.AskViewLabel(view.Tag, out labelTag);
                    double left, bottom, right, top;
                    if (TryGetObjectBounds(labelTag, out left, out bottom, out right, out top))
                        UnionBoundsClipped(boxes[i], left, bottom, right, top);
                }
                catch
                {
                }
            }

            for (int i = 0; i < boxes.Count; i++)
            {
                boxes[i].Width = boxes[i].Right - boxes[i].Left;
                boxes[i].Height = boxes[i].Top - boxes[i].Bottom;
            }
            return counted.Count;
        }

        private static void AddOwner(Dictionary<Tag, ViewBox> byTag, List<ViewBox> owners, Associativity a)
        {
            if (a == null) return;
            DraftingView view = a.ObjectView as DraftingView;
            if (view == null) return;
            ViewBox box;
            if (byTag.TryGetValue(view.Tag, out box) && !owners.Contains(box))
                owners.Add(box);
        }

        private static DraftingView GetOwnerView(Dimension dim, bool first)
        {
            try
            {
                Associativity a = first ? dim.GetFirstAssociativity() : dim.GetSecondAssociativity();
                if (a == null) return null;
                return a.ObjectView as DraftingView;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsAnnotationNearView(Dimension dim, ViewBox box, double margin)
        {
            if (dim == null || box == null) return false;
            try
            {
                Point3d origin = dim.AnnotationOrigin;
                return origin.X >= box.ViewLeft - margin && origin.X <= box.ViewRight + margin &&
                       origin.Y >= box.ViewBottom - margin && origin.Y <= box.ViewTop + margin;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetObjectBounds(Tag tag, out double left, out double bottom,
                                               out double right, out double top)
        {
            left = bottom = right = top = 0.0;
            UFSession uf = UFSession.GetUFSession();

            bool hasBox = false;
            double boxLeft = 0.0, boxBottom = 0.0, boxRight = 0.0, boxTop = 0.0;

            // 优先用 UFModl：尺寸/注释的完整外框（含尺寸线、箭头、文字）。
            try
            {
                double[] box = new double[6];
                uf.Modl.AskBoundingBox(tag, box);
                if (box != null && box.Length >= 6)
                {
                    boxLeft = Math.Min(box[0], box[3]);
                    boxBottom = Math.Min(box[1], box[4]);
                    boxRight = Math.Max(box[0], box[3]);
                    boxTop = Math.Max(box[1], box[4]);
                    hasBox = boxRight - boxLeft > 0.001 && boxTop - boxBottom > 0.001;
                }
            }
            catch
            {
            }

            bool hasText = false;
            double textLeft = 0.0, textBottom = 0.0, textRight = 0.0, textTop = 0.0;

            // 再用文字框补一层，防止某些尺寸只返回了线框、没把文字算全。
            try
            {
                double[] upperLeft = new double[3];
                double length, height;
                uf.Drf.AskAnnotationTextBox(tag, upperLeft, out length, out height);
                if (upperLeft != null && length > 0.01 && height > 0.01)
                {
                    double l = upperLeft[0];
                    double r = upperLeft[0] + Math.Abs(length);
                    double t = upperLeft[1];
                    double b = upperLeft[1] - Math.Abs(height);
                    textLeft = Math.Min(l, r);
                    textBottom = Math.Min(b, t);
                    textRight = Math.Max(l, r);
                    textTop = Math.Max(b, t);
                    hasText = textRight - textLeft > 0.001 && textTop - textBottom > 0.001;
                }
            }
            catch
            {
            }

            if (!hasBox && !hasText) return false;

            // 个别尺寸的 AskBoundingBox 会返回模型坐标，而文字框是图纸坐标，
            // 两者直接并起来会横跨半张图。正常尺寸的文字一定落在外框内，
            // 文字中心不在外框里就丢弃外框，只保留文字框。
            if (hasBox && hasText)
            {
                double textCenterX = (textLeft + textRight) * 0.5;
                double textCenterY = (textBottom + textTop) * 0.5;
                bool containsText = textCenterX >= boxLeft - 1.0 && textCenterX <= boxRight + 1.0 &&
                                    textCenterY >= boxBottom - 1.0 && textCenterY <= boxTop + 1.0;
                if (!containsText)
                    hasBox = false;
            }

            if (hasBox)
            {
                left = boxLeft; bottom = boxBottom; right = boxRight; top = boxTop;
            }
            if (hasText)
            {
                if (!hasBox)
                {
                    left = textLeft; bottom = textBottom; right = textRight; top = textTop;
                }
                else
                {
                    UnionRaw(ref left, ref bottom, ref right, ref top,
                        textLeft, textBottom, textRight, textTop);
                }
            }

            if (right - left < 0.001 || top - bottom < 0.001) return false;
            if (right - left > 100000.0 || top - bottom > 100000.0) return false;
            return true;
        }

        private static void UnionBounds(ViewBox box, double left, double bottom, double right, double top)
        {
            box.Left = Math.Min(box.Left, left);
            box.Bottom = Math.Min(box.Bottom, bottom);
            box.Right = Math.Max(box.Right, right);
            box.Top = Math.Max(box.Top, top);
        }

        /// <summary>
        /// 尺寸外框偶尔会带回很远的外延线，或者把模型坐标当图纸坐标返回。
        /// 这种情况下不能简单裁剪：裁剪后仍会得到一个横跨半张图的假外框。
        /// 先要求对象外框和视图附近有足够的实际交集，交集太小就整条忽略。
        /// </summary>
        private static void UnionBoundsClipped(ViewBox box, double left, double bottom, double right, double top)
        {
            double limitX = Math.Max(50.0, box.ViewWidth * 2.0);
            double limitY = Math.Max(50.0, box.ViewHeight * 2.0);
            double allowedLeft = box.ViewLeft - limitX;
            double allowedRight = box.ViewRight + limitX;
            double allowedBottom = box.ViewBottom - limitY;
            double allowedTop = box.ViewTop + limitY;

            double l = Math.Max(left, allowedLeft);
            double r = Math.Min(right, allowedRight);
            double b = Math.Max(bottom, allowedBottom);
            double t = Math.Min(top, allowedTop);
            if (r - l < 0.001 || t - b < 0.001) return;

            double objectArea = Math.Max(0.001, (right - left) * (top - bottom));
            double intersectArea = (r - l) * (t - b);
            if (intersectArea < objectArea * 0.05) return;

            UnionBounds(box, l, b, r, t);
        }

        private static void UnionRaw(ref double left, ref double bottom, ref double right, ref double top,
                                     double l, double b, double r, double t)
        {
            left = Math.Min(left, l);
            bottom = Math.Min(bottom, b);
            right = Math.Max(right, r);
            top = Math.Max(top, t);
        }

        private static void ApplyGridTargets(List<ViewBox> boxes, int cols, int rows,
                                             double gapX, double gapY,
                                             double sheetLength, double sheetHeight)
        {
            if (cols < 1) cols = 1;
            if (rows < 1) rows = 1;
            if (boxes.Count == 0) return;

            double[] colLeftExtent = new double[cols];
            double[] colRightExtent = new double[cols];
            double[] rowBottomExtent = new double[rows];
            double[] rowTopExtent = new double[rows];
            double[] colCenterSum = new double[cols];
            double[] rowCenterSum = new double[rows];
            int[] colCounts = new int[cols];
            int[] rowCounts = new int[rows];

            for (int i = 0; i < boxes.Count; i++)
            {
                ViewBox box = boxes[i];
                if (box.Col < 0 || box.Col >= cols) box.Col = 0;
                if (box.Row < 0 || box.Row >= rows) box.Row = 0;

                double viewCenterX = (box.ViewLeft + box.ViewRight) * 0.5;
                double viewCenterY = (box.ViewBottom + box.ViewTop) * 0.5;

                // 占用框只用来分别算左右、上下伸出视图中心多少；
                // 不能把占用框的中心当作视图中心。
                double leftExtent = Math.Max(0.0, viewCenterX - box.Left);
                double rightExtent = Math.Max(0.0, box.Right - viewCenterX);
                double bottomExtent = Math.Max(0.0, viewCenterY - box.Bottom);
                double topExtent = Math.Max(0.0, box.Top - viewCenterY);

                if (leftExtent > colLeftExtent[box.Col]) colLeftExtent[box.Col] = leftExtent;
                if (rightExtent > colRightExtent[box.Col]) colRightExtent[box.Col] = rightExtent;
                if (bottomExtent > rowBottomExtent[box.Row]) rowBottomExtent[box.Row] = bottomExtent;
                if (topExtent > rowTopExtent[box.Row]) rowTopExtent[box.Row] = topExtent;

                colCenterSum[box.Col] += viewCenterX;
                rowCenterSum[box.Row] += viewCenterY;
                colCounts[box.Col]++;
                rowCounts[box.Row]++;
            }

            double[] colCenter = new double[cols];
            double[] rowCenter = new double[rows];
            for (int i = 0; i < cols; i++)
                colCenter[i] = colCounts[i] > 0 ? colCenterSum[i] / colCounts[i] : 0.0;
            for (int i = 0; i < rows; i++)
                rowCenter[i] = rowCounts[i] > 0 ? rowCenterSum[i] / rowCounts[i] : 0.0;

            // 同一列的视图共用一条中心线，同一行的视图共用一条中心线。
            // 从第一列/第一行的原中心线起，按设定间距逐列/逐行排；
            // 这样间距既能调大，也能从 10 调回 5，不会被上一次的位置卡住。
            for (int i = 1; i < cols; i++)
            {
                colCenter[i] = colCenter[i - 1] + colRightExtent[i - 1] + colLeftExtent[i] + gapX;
            }
            for (int i = 1; i < rows; i++)
            {
                rowCenter[i] = rowCenter[i - 1] - rowBottomExtent[i - 1] - rowTopExtent[i] - gapY;
            }

            // 整组超出图纸时平移整组，不改变各行/各列的中心对齐关系。
            double margin = 10.0;
            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            for (int i = 0; i < cols; i++)
            {
                if (colCenter[i] - colLeftExtent[i] < minX) minX = colCenter[i] - colLeftExtent[i];
                if (colCenter[i] + colRightExtent[i] > maxX) maxX = colCenter[i] + colRightExtent[i];
            }
            for (int i = 0; i < rows; i++)
            {
                if (rowCenter[i] - rowBottomExtent[i] < minY) minY = rowCenter[i] - rowBottomExtent[i];
                if (rowCenter[i] + rowTopExtent[i] > maxY) maxY = rowCenter[i] + rowTopExtent[i];
            }

            double shiftX = 0.0, shiftY = 0.0;
            if (sheetLength > 1.0)
            {
                if (maxX > sheetLength - margin) shiftX = sheetLength - margin - maxX;
                if (minX + shiftX < margin) shiftX = margin - minX;
            }
            if (sheetHeight > 1.0)
            {
                if (maxY > sheetHeight - margin) shiftY = sheetHeight - margin - maxY;
                if (minY + shiftY < margin) shiftY = margin - minY;
            }

            for (int i = 0; i < boxes.Count; i++)
            {
                ViewBox box = boxes[i];
                // 目标位置按“视图边框”的中心计算；占用框只负责列宽/行高和间距。
                box.TargetLeft = colCenter[box.Col] - box.ViewWidth * 0.5 + shiftX;
                box.TargetTop = rowCenter[box.Row] + box.ViewHeight * 0.5 + shiftY;
            }
        }

        private static int AutoColumns(List<ViewBox> boxes, double gapX, double sheetLength)
        {
            int n = boxes.Count;
            if (n < 2) return 1;

            int nearSquare = (int)Math.Ceiling(Math.Sqrt(n));
            int fit = n;
            double maxWidth = 0.0;
            for (int i = 0; i < boxes.Count; i++)
                if (boxes[i].Width > maxWidth) maxWidth = boxes[i].Width;

            if (sheetLength > 1.0 && maxWidth > 0.01)
            {
                double usable = sheetLength - 20.0;
                if (usable < maxWidth) usable = maxWidth;
                fit = (int)Math.Floor((usable + gapX) / (maxWidth + gapX));
                if (fit < 1) fit = 1;
            }

            int cols = Math.Min(nearSquare, fit);
            if (cols < 1) cols = 1;
            if (cols > n) cols = n;
            return cols;
        }

        private static bool TryGetViewBounds(DraftingView view, out double left, out double bottom,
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
        /// 收集这次排布应该跟着视图走的尺寸/注释。
        /// MoveView 对大多数尺寸有效，但自由注释、个别关联异常的尺寸不会自动跟随，
        /// 所以先记录它们的原点和所在视图的位移，移动后统一校正。
        /// </summary>
        private static List<AnnotationMove> CollectAnnotationMoves(Part work, List<ViewBox> boxes)
        {
            List<AnnotationMove> result = new List<AnnotationMove>();
            if (work == null || boxes == null || boxes.Count == 0) return result;

            Dictionary<Tag, ViewBox> selected = new Dictionary<Tag, ViewBox>();
            for (int i = 0; i < boxes.Count; i++)
            {
                try { selected[boxes[i].View.Tag] = boxes[i]; }
                catch { }
            }

            HashSet<Tag> seen = new HashSet<Tag>();
            Dimension[] dimensions = null;
            try { dimensions = work.Dimensions.ToArray(); } catch { }
            if (dimensions != null)
            {
                for (int i = 0; i < dimensions.Length; i++)
                {
                    Dimension dim = dimensions[i];
                    if (dim == null) continue;

                    DraftingView primary = GetOwnerView(dim, true);
                    DraftingView secondary = GetOwnerView(dim, false);
                    ViewBox ownerBox = null;
                    if (primary != null) selected.TryGetValue(primary.Tag, out ownerBox);
                    if (ownerBox == null && secondary != null)
                    {
                        selected.TryGetValue(secondary.Tag, out ownerBox);
                        if (ownerBox != null && !IsAnnotationNearView(dim, ownerBox, 8.0))
                            ownerBox = null;
                    }
                    if (ownerBox == null && primary == null && secondary == null)
                    {
                        // 无归属尺寸只在原点确实贴着视图时跟随。
                        Point3d origin;
                        try { origin = dim.AnnotationOrigin; }
                        catch { continue; }
                        ownerBox = FindNearestBox(boxes, origin, 8.0);
                    }

                    if (ownerBox != null) AddAnnotationMove(result, seen, ownerBox, dim.Tag);
                }
            }

            UFSession uf = UFSession.GetUFSession();
            for (int i = 0; i < boxes.Count; i++)
            {
                ViewBox box = boxes[i];
                try
                {
                    int noteCount;
                    Tag[] noteTags;
                    uf.Draw.AskViewNotes(box.View.Tag, out noteCount, out noteTags);
                    if (noteTags != null)
                        for (int j = 0; j < noteCount && j < noteTags.Length; j++)
                            AddAnnotationMove(result, seen, box, noteTags[j]);
                }
                catch
                {
                }

                try
                {
                    Tag labelTag;
                    uf.Draw.AskViewLabel(box.View.Tag, out labelTag);
                    AddAnnotationMove(result, seen, box, labelTag);
                }
                catch
                {
                }
            }

            // 图纸上的自由注释没有 AskViewNotes 归属，按“离哪个选中视图最近”跟随。
            BaseNote[] notes = null;
            try { notes = work.Notes.ToArray(); } catch { }
            if (notes != null)
            {
                for (int i = 0; i < notes.Length; i++)
                {
                    BaseNote note = notes[i];
                    if (note == null) continue;
                    Point3d origin;
                    try { origin = note.AnnotationOrigin; }
                    catch { continue; }
                    ViewBox box = FindNearestBox(boxes, origin, 60.0);
                    if (box != null) AddAnnotationMove(result, seen, box, note.Tag);
                }
            }

            return result;
        }

        private static void AddAnnotationMove(List<AnnotationMove> result, HashSet<Tag> seen,
                                              ViewBox box, Tag tag)
        {
            if (box == null || tag == NXOpen.Tag.Null || seen.Contains(tag)) return;
            double[] origin = new double[3];
            try
            {
                UFSession.GetUFSession().Drf.AskOrigin(tag, origin);
            }
            catch
            {
                return;
            }

            AnnotationMove move = new AnnotationMove();
            move.Tag = tag;
            move.Origin = new double[] { origin[0], origin[1], origin[2] };
            move.Dx = box.TargetLeft - box.ViewLeft;
            move.Dy = box.TargetTop - box.ViewTop;
            result.Add(move);
            seen.Add(tag);
        }

        private static ViewBox FindNearestBox(List<ViewBox> boxes, Point3d point, double maxDistance)
        {
            ViewBox best = null;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < boxes.Count; i++)
            {
                double distance = DistanceToBox(point, boxes[i]);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = boxes[i];
                }
            }
            return bestDistance <= maxDistance ? best : null;
        }

        private static double DistanceToBox(Point3d point, ViewBox box)
        {
            double dx = 0.0, dy = 0.0;
            if (point.X < box.ViewLeft) dx = box.ViewLeft - point.X;
            else if (point.X > box.ViewRight) dx = point.X - box.ViewRight;
            if (point.Y < box.ViewBottom) dy = box.ViewBottom - point.Y;
            else if (point.Y > box.ViewTop) dy = point.Y - box.ViewTop;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static void ApplyAnnotationMoves(Part work, List<AnnotationMove> moves)
        {
            if (work == null || moves == null || moves.Count == 0) return;
            UFSession uf = UFSession.GetUFSession();
            for (int i = 0; i < moves.Count; i++)
            {
                AnnotationMove move = moves[i];
                double[] current = new double[3];
                try { uf.Drf.AskOrigin(move.Tag, current); }
                catch { continue; }

                double x = move.Origin[0] + move.Dx;
                double y = move.Origin[1] + move.Dy;
                double z = move.Origin[2];
                if (Math.Abs(current[0] - x) > 0.02 || Math.Abs(current[1] - y) > 0.02)
                {
                    try { uf.Drf.SetOrigin(move.Tag, new double[] { x, y, z }); }
                    catch { }
                }
            }
        }

        private static void RestoreAnnotationOrigins(Part work, List<AnnotationMove> moves)
        {
            if (work == null || moves == null || moves.Count == 0) return;
            UFSession uf = UFSession.GetUFSession();
            for (int i = 0; i < moves.Count; i++)
            {
                AnnotationMove move = moves[i];
                double[] current = new double[3];
                try { uf.Drf.AskOrigin(move.Tag, current); }
                catch { continue; }

                if (Math.Abs(current[0] - move.Origin[0]) > 0.02 ||
                    Math.Abs(current[1] - move.Origin[1]) > 0.02 ||
                    Math.Abs(current[2] - move.Origin[2]) > 0.02)
                {
                    try { uf.Drf.SetOrigin(move.Tag, move.Origin); }
                    catch { }
                }
            }
        }

        private void UndoClicked()
        {
            if (previewShown) ClearPreview();
            if (lastMoves.Count == 0 && (lastAnnotationMoves == null || lastAnnotationMoves.Count == 0)) return;

            int restored = 0;
            for (int i = lastMoves.Count - 1; i >= 0; i--)
            {
                try
                {
                    lastMoves[i].View.MoveView(lastMoves[i].Reference);
                    // 与排布时一样刷新视图，尺寸/注释才会跟着视图一起退回去。
                    try { lastMoves[i].View.UpdateDisplay(); } catch { }
                    restored++;
                }
                catch
                {
                }
            }

            List<AnnotationMove> restoreAnnotationMoves = lastAnnotationMoves;
            int restoredAnnotations = restoreAnnotationMoves == null ? 0 : restoreAnnotationMoves.Count;
            lastMoves.Clear();
            lastAnnotationMoves = new List<AnnotationMove>();
            btnUndo.Enabled = false;
            try
            {
                Part work = NxHelper.WorkPart;
                RestoreAnnotationOrigins(work, restoreAnnotationMoves);
                if (work != null) work.Views.Refresh();
            }
            catch
            {
            }
            lblStatus.Text = "已撤销上次排布，恢复 " + restored + " 个视图" +
                (restoredAnnotations > 0 ? "和 " + restoredAnnotations + " 个尺寸/注释。" : "。");
            UpdateSelectionInfo();
        }

        private class ViewBox
        {
            public DraftingView View;
            // 视图自身边框：只用来识别原来的行/列，不受尺寸外框影响。
            public double ViewLeft;
            public double ViewBottom;
            public double ViewRight;
            public double ViewTop;
            public double ViewWidth;
            public double ViewHeight;
            // 视图 + 尺寸/注释的占用外框：用来算列宽、行高和间距。
            public double Left;
            public double Bottom;
            public double Right;
            public double Top;
            public double Width;
            public double Height;
            public Point3d Reference;
            public int Row;
            public int Col;
            public double TargetLeft;
            public double TargetTop;
        }

        private class UndoMove
        {
            public DraftingView View;
            public Point3d Reference;
        }

        private class AnnotationMove
        {
            public Tag Tag;
            public double[] Origin;
            public double Dx;
            public double Dy;
        }

        private static string ConfigPath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NXNoteTool");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return Path.Combine(dir, "layout.cfg");
        }

        private void LoadSettings()
        {
            try
            {
                string path = ConfigPath();
                if (!File.Exists(path)) return;

                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();

                    if (key == "gapx") double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out gapX);
                    else if (key == "gapy") double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out gapY);
                    else if (key == "cols") int.TryParse(value, out columnCount);
                    else if (key == "theme") themeMode = value;
                    else if (key == "topmost") topMost = (value == "1");
                }

                if (gapX < 0.0 || gapX > 500.0) gapX = 20.0;
                if (gapY < 0.0 || gapY > 500.0) gapY = 20.0;
                if (columnCount < 0 || columnCount > 20) columnCount = 0;
                if (themeMode != "auto" && themeMode != "light" && themeMode != "dark") themeMode = "auto";
            }
            catch
            {
            }
        }

        private void SaveSettings()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("theme=" + themeMode);
                sb.AppendLine("topmost=" + (topMost ? "1" : "0"));
                sb.AppendLine("gapx=" + gapX.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("gapy=" + gapY.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("cols=" + columnCount.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(ConfigPath(), sb.ToString(), Encoding.UTF8);
            }
            catch
            {
            }
        }
    }
}
