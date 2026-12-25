//=====================================================================
//  HTNX工具箱 —— 公差快捷（TolTool）
//  作用：在图纸里选中一个或多个尺寸后，直接点预设按钮批量改公差，
//        不需要像 NX 自带格式刷那样先手写一条公差。
//  适用：Siemens NX 12 及以上（NX Open .NET）
//  编译：和 NoteTool.cs 一起编进 NoteTool.Core.dll，由 TolTool.dll 加载。
//  说明：预设写在 DLL 同目录的“公差预设.txt”里，可随时增删。
//=====================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Media;
using System.Text;
using System.Windows.Forms;
using NXOpen;
using NXOpen.Annotations;

namespace NoteTool.Core
{
    /// <summary>独立“公差快捷”入口，由 TolTool.dll 反射调用。</summary>
    public static class TolCoreEntry
    {
        public static Form CreateForm(string baseDir)
        {
            TolStore.BaseDirOverride = baseDir;
            return new TolForm();
        }
    }

    /// <summary>一条公差预设。</summary>
    public class TolPreset
    {
        public string Caption = "";
        public string Note = "";
        public ToleranceType Type = ToleranceType.None;
        public double Upper = 0.0;
        public double Lower = 0.0;
        public int Decimals = 3;
    }

    /// <summary>公差预设文件的读写。</summary>
    internal static class TolStore
    {
        public static string BaseDirOverride = "";

        public static string BaseDir
        {
            get
            {
                if (!string.IsNullOrEmpty(BaseDirOverride)) return BaseDirOverride;
                if (!string.IsNullOrEmpty(TemplateStore.BaseDirOverride)) return TemplateStore.BaseDirOverride;
                try
                {
                    string dir = Path.GetDirectoryName(typeof(TolForm).Assembly.Location);
                    if (!string.IsNullOrEmpty(dir)) return dir;
                }
                catch
                {
                }
                return AppDomain.CurrentDomain.BaseDirectory;
            }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(BaseDir, "公差预设.txt"); }
        }

        public static List<TolPreset> Load()
        {
            EnsureConfig();
            List<TolPreset> list = new List<TolPreset>();
            try
            {
                string[] lines = File.ReadAllLines(ConfigPath, Encoding.UTF8);
                foreach (string raw in lines)
                {
                    string line = (raw == null ? "" : raw.Trim());
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    if (line.StartsWith("//")) continue;

                    string[] p = line.Split('|');
                    if (p.Length < 5) continue;

                    ToleranceType type;
                    if (!Enum.TryParse<ToleranceType>(p[1].Trim(), true, out type)) continue;

                    double upper;
                    double lower;
                    int dec;
                    if (!double.TryParse(p[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out upper)) continue;
                    if (!double.TryParse(p[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lower)) continue;
                    if (!int.TryParse(p[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out dec)) dec = 3;
                    if (dec < 0) dec = 0;
                    if (dec > 8) dec = 8;

                    TolPreset item = new TolPreset();
                    item.Caption = p[0].Trim();
                    if (item.Caption.Length == 0) item.Caption = p[1].Trim();
                    item.Type = type;
                    item.Upper = upper;
                    item.Lower = lower;
                    item.Decimals = dec;
                    item.Note = p.Length > 5 ? p[5].Trim() : "";
                    list.Add(item);
                }
            }
            catch
            {
            }

            if (list.Count == 0) list = Defaults();
            return list;
        }

        private static List<TolPreset> Defaults()
        {
            List<TolPreset> list = new List<TolPreset>();
            list.Add(P("0 / +0.003", ToleranceType.UnilateralAbove, 0.003, 0.0, 3, "单边正公差"));
            list.Add(P("0 / -0.003", ToleranceType.UnilateralBelow, 0.0, -0.003, 3, "单边负公差"));
            list.Add(P("±0.003", ToleranceType.BilateralOneLine, 0.003, -0.003, 3, "双向对称"));
            list.Add(P("+0.003 / -0.001", ToleranceType.BilateralTwoLines, 0.003, -0.001, 3, "双向不对称"));
            list.Add(P("0 / +0.005", ToleranceType.UnilateralAbove, 0.005, 0.0, 3, "单边正公差"));
            list.Add(P("0 / -0.005", ToleranceType.UnilateralBelow, 0.0, -0.005, 3, "单边负公差"));
            list.Add(P("±0.005", ToleranceType.BilateralOneLine, 0.005, -0.005, 3, "双向对称"));
            list.Add(P("0 / +0.01", ToleranceType.UnilateralAbove, 0.01, 0.0, 2, "单边正公差"));
            list.Add(P("0 / -0.01", ToleranceType.UnilateralBelow, 0.0, -0.01, 2, "单边负公差"));
            list.Add(P("±0.01", ToleranceType.BilateralOneLine, 0.01, -0.01, 2, "双向对称"));
            list.Add(P("+0.01 / -0.005", ToleranceType.BilateralTwoLines, 0.01, -0.005, 3, "双向不对称"));
            return list;
        }

        private static TolPreset P(string caption, ToleranceType type, double upper, double lower, int dec, string note)
        {
            TolPreset p = new TolPreset();
            p.Caption = caption;
            p.Type = type;
            p.Upper = upper;
            p.Lower = lower;
            p.Decimals = dec;
            p.Note = note;
            return p;
        }

        public static void EnsureConfig()
        {
            try
            {
                if (File.Exists(ConfigPath)) return;
                string dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# HTNX工具箱 —— 公差预设");
                sb.AppendLine("# 格式：显示名 | 公差类型 | 上偏差 | 下偏差 | 小数位 | 说明（说明可省略）");
                sb.AppendLine("# 公差类型可选：UnilateralAbove（单边正）、UnilateralBelow（单边负）、");
                sb.AppendLine("#               BilateralOneLine（双向一行）、BilateralTwoLines（双向两行）");
                sb.AppendLine("# 偏差单位按图纸单位；小数位 0~8。改完在面板上点“重载”即可。");
                sb.AppendLine("#");
                sb.AppendLine("0 / +0.003 | UnilateralAbove | 0.003 | 0 | 3 | 单边正公差");
                sb.AppendLine("0 / -0.003 | UnilateralBelow | 0 | -0.003 | 3 | 单边负公差");
                sb.AppendLine("±0.003 | BilateralOneLine | 0.003 | -0.003 | 3 | 双向对称");
                sb.AppendLine("+0.003 / -0.001 | BilateralTwoLines | 0.003 | -0.001 | 3 | 双向不对称");
                sb.AppendLine("0 / +0.01 | UnilateralAbove | 0.01 | 0 | 3 | 单边正公差");
                sb.AppendLine("0 / -0.01 | UnilateralBelow | 0 | -0.01 | 3 | 单边负公差");
                sb.AppendLine("±0.01 | BilateralOneLine | 0.01 | -0.01 | 3 | 双向对称");
                sb.AppendLine("+0.01 / -0.005 | BilateralTwoLines | 0.01 | -0.005 | 3 | 双向不对称");

                File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(true));
            }
            catch
            {
            }
        }
    }

    /// <summary>预设按钮：上方显示公差，下方显示类型说明。</summary>
    internal class TolPresetButton : Control
    {
        public TolPreset Preset;
        private bool hover = false;
        private bool pressed = false;
        private Font fontCaption;
        private Font fontNote;

        public TolPresetButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Height = 58;
            Font = new Font("Microsoft YaHei", 9f);
            fontCaption = new Font("Microsoft YaHei", 10.5f, FontStyle.Bold);
            fontNote = new Font("Microsoft YaHei", 8.2f);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (fontCaption != null) fontCaption.Dispose();
                if (fontNote != null) fontNote.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null ? UiTheme.Card : Parent.BackColor);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = (pressed || hover) ? UiTheme.SelectionBg : UiTheme.Card;
            using (GraphicsPath path = UiDraw.RoundRect(r, Math.Max(4, (int)(7f * g.DpiX / 96f))))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                using (Pen p = new Pen(hover ? UiTheme.Accent : UiTheme.Border)) g.DrawPath(p, path);
            }

            int pad = Math.Max(8, (int)(10f * g.DpiX / 96f));
            Rectangle rc = new Rectangle(pad, 7, Width - pad * 2, 20);
            TextRenderer.DrawText(g, Preset == null ? "" : Preset.Caption, fontCaption, rc,
                UiTheme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            Rectangle rn = new Rectangle(pad, 28, Width - pad * 2, 18);
            string note = Preset == null ? "" : (Preset.Note.Length > 0 ? Preset.Note : Preset.Type.ToString());
            TextRenderer.DrawText(g, note, fontNote, rn,
                UiTheme.SubText, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>公差快捷面板。</summary>
    public class TolForm : Form
    {
        private System.Windows.Forms.Label lblStatus;
        private System.Windows.Forms.Label lblHint;
        private System.Windows.Forms.Label lblLast;
        private RoundButton btnTheme;
        private RoundButton btnClear;
        private RoundButton btnEdit;
        private RoundButton btnReload;
        private PillToggle chkTopMost;
        private CardPanel cardPresets;

        private List<TolPreset> presetList = new List<TolPreset>();
        private List<TolPresetButton> presetButtons = new List<TolPresetButton>();
        private Timer selectionTimer;
        private string themeMode = "auto";
        private bool topMostPref = true;
        private bool uiReady = false;

        public TolForm()
            : this("")
        {
        }

        public TolForm(string themeOverride)
        {
            LoadUiState();
            if (!string.IsNullOrEmpty(themeOverride)) themeMode = themeOverride;
            UiTheme.Apply(themeMode);
            Icon = PluginIcon.Load(TolStore.BaseDir, "nx_tol_32");

            BuildUi();
            LoadPresets();
            ApplyTheme();
            LayoutUi();

            selectionTimer = new Timer();
            selectionTimer.Interval = 600;
            selectionTimer.Tick += new EventHandler(SelectionTimerTick);
            Shown += new EventHandler(TolFormShown);
            FormClosed += new FormClosedEventHandler(TolFormClosed);
        }

        private void BuildUi()
        {
            Text = "HTNX工具箱 · 公差快捷";
            ClientSize = new Size(560, 600);
            MinimumSize = new Size(520, 480);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = topMostPref;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei", 9f);
            BackColor = UiTheme.Bg;
            DoubleBuffered = true;

            lblStatus = new System.Windows.Forms.Label();
            lblStatus.AutoSize = false;
            lblStatus.AutoEllipsis = true;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Font = new Font("Microsoft YaHei", 10f, FontStyle.Bold);
            lblStatus.Text = "已选 0 个尺寸";
            Controls.Add(lblStatus);

            btnTheme = new RoundButton();
            btnTheme.Text = "◐";
            btnTheme.Font = new Font("Microsoft YaHei", 11f);
            btnTheme.Click += new EventHandler(ThemeClicked);
            Controls.Add(btnTheme);

            chkTopMost = new PillToggle();
            chkTopMost.Text = "置顶";
            chkTopMost.Checked = topMostPref;
            chkTopMost.CheckedChanged += new EventHandler(TopMostChanged);
            Controls.Add(chkTopMost);

            lblHint = new System.Windows.Forms.Label();
            lblHint.AutoSize = false;
            lblHint.AutoEllipsis = true;
            lblHint.TextAlign = ContentAlignment.MiddleLeft;
            lblHint.Text = "先在图纸里选中一个或多个尺寸，再点下面的公差按钮。";
            Controls.Add(lblHint);

            cardPresets = new CardPanel();
            cardPresets.AutoScroll = true;
            cardPresets.Resize += new EventHandler(PresetsCardResized);
            Controls.Add(cardPresets);

            lblLast = new System.Windows.Forms.Label();
            lblLast.AutoSize = false;
            lblLast.AutoEllipsis = true;
            lblLast.TextAlign = ContentAlignment.MiddleLeft;
            lblLast.Text = "角度尺寸会自动跳过；预设可在“公差预设.txt”里增删。";
            Controls.Add(lblLast);

            btnClear = new RoundButton();
            btnClear.Text = "清除公差";
            btnClear.Click += new EventHandler(ClearClicked);
            Controls.Add(btnClear);

            btnEdit = new RoundButton();
            btnEdit.Text = "编辑预设";
            btnEdit.Click += new EventHandler(EditClicked);
            Controls.Add(btnEdit);

            btnReload = new RoundButton();
            btnReload.Text = "重载";
            btnReload.Click += new EventHandler(ReloadClicked);
            Controls.Add(btnReload);

            uiReady = true;
        }

        private void LoadPresets()
        {
            presetList = TolStore.Load();
            RebuildPresetButtons();
        }

        private void RebuildPresetButtons()
        {
            if (cardPresets == null) return;

            for (int i = cardPresets.Controls.Count - 1; i >= 0; i--)
            {
                Control c = cardPresets.Controls[i];
                cardPresets.Controls.RemoveAt(i);
                c.Dispose();
            }
            presetButtons.Clear();

            foreach (TolPreset p in presetList)
            {
                TolPresetButton b = new TolPresetButton();
                b.Preset = p;
                b.Click += new EventHandler(PresetClicked);
                cardPresets.Controls.Add(b);
                presetButtons.Add(b);
            }

            LayoutPresets();
        }

        private void PresetsCardResized(object sender, EventArgs e)
        {
            LayoutPresets();
        }

        private void LayoutPresets()
        {
            if (cardPresets == null || presetButtons.Count == 0) return;

            int pad = 12;
            int gap = 10;
            int available = cardPresets.ClientSize.Width - pad * 2 - gap;
            if (available < 200) available = 200;
            int btnW = Math.Max(150, available / 2);
            int btnH = 58;
            int maxBottom = pad;

            for (int i = 0; i < presetButtons.Count; i++)
            {
                int col = i % 2;
                int row = i / 2;
                int x = pad + col * (btnW + gap);
                int y = pad + row * (btnH + gap);
                presetButtons[i].SetBounds(x, y, btnW, btnH);
                if (y + btnH > maxBottom) maxBottom = y + btnH;
            }
            cardPresets.AutoScrollMinSize = new Size(0, maxBottom + pad);
        }

        private void LayoutUi()
        {
            if (!uiReady) return;

            int m = 14;
            int gap = 8;
            int w = ClientSize.Width;
            int h = ClientSize.Height;

            int topH = 24;
            int themeW = 28;
            int topChkW = 68;
            int y = m;

            btnTheme.SetBounds(w - m - themeW, y, themeW, topH);
            chkTopMost.SetBounds(btnTheme.Left - gap - topChkW, y, topChkW, topH);
            lblStatus.SetBounds(m, y, chkTopMost.Left - m - gap, topH);

            y += topH + 4;
            lblHint.SetBounds(m, y, w - 2 * m, 20);

            int bottomBtnH = 32;
            int bottomY = h - m - bottomBtnH;
            int lastH = 20;
            int lastY = bottomY - 4 - lastH;
            lblLast.SetBounds(m, lastY, w - 2 * m, lastH);

            int cardTop = y + 24;
            int cardH = lastY - 8 - cardTop;
            if (cardH < 160) cardH = 160;
            cardPresets.SetBounds(m, cardTop, w - 2 * m, cardH);

            btnClear.SetBounds(m, bottomY, 110, bottomBtnH);
            btnEdit.SetBounds(m + 118, bottomY, 100, bottomBtnH);
            btnReload.SetBounds(m + 226, bottomY, 72, bottomBtnH);

            LayoutPresets();
        }

        private void ApplyTheme()
        {
            UiTheme.Apply(themeMode);

            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;

            lblStatus.ForeColor = UiTheme.Accent;
            lblHint.ForeColor = UiTheme.SubText;
            lblLast.ForeColor = UiTheme.SubText;

            chkTopMost.ForeColor = UiTheme.Text;
            chkTopMost.BackColor = Color.Transparent;

            cardPresets.BackColor = UiTheme.Bg;
            cardPresets.Invalidate(true);

            foreach (TolPresetButton b in presetButtons) b.Invalidate();

            Invalidate(true);
        }

        private void ThemeClicked(object sender, EventArgs e)
        {
            if (themeMode == "auto") themeMode = "light";
            else if (themeMode == "light") themeMode = "dark";
            else themeMode = "auto";

            SaveUiState();
            ApplyTheme();
            LayoutUi();
        }

        private void TopMostChanged(object sender, EventArgs e)
        {
            topMostPref = chkTopMost.Checked;
            TopMost = topMostPref;
            SaveUiState();
        }

        private void TolFormShown(object sender, EventArgs e)
        {
            if (selectionTimer != null) selectionTimer.Start();
            UpdateSelectionStatus();
        }

        private void TolFormClosed(object sender, FormClosedEventArgs e)
        {
            if (selectionTimer != null)
            {
                selectionTimer.Stop();
                selectionTimer.Dispose();
                selectionTimer = null;
            }
            SaveUiState();
        }

        private void SelectionTimerTick(object sender, EventArgs e)
        {
            if (!Visible) return;
            UpdateSelectionStatus();
        }

        private void UpdateSelectionStatus()
        {
            try
            {
                int totalSelected = 0;
                List<Dimension> dims = GetSelectedDimensions(out totalSelected);

                if (dims.Count == 0)
                {
                    lblStatus.Text = "已选 0 个尺寸，请先在图纸里选尺寸";
                    lblStatus.ForeColor = UiTheme.SubText;
                }
                else
                {
                    lblStatus.Text = "已选 " + dims.Count + " 个尺寸";
                    int other = totalSelected - dims.Count;
                    if (other > 0) lblStatus.Text += "（另 " + other + " 个非尺寸对象）";
                    lblStatus.ForeColor = UiTheme.Accent;
                }
            }
            catch
            {
            }
        }

        private List<Dimension> GetSelectedDimensions(out int totalSelected)
        {
            List<Dimension> dims = new List<Dimension>();
            totalSelected = 0;
            try
            {
                Selection manager = UI.GetUI().SelectionManager;
                totalSelected = manager.GetNumSelectedObjects();
                for (int i = 0; i < totalSelected; i++)
                {
                    TaggedObject tagged = manager.GetSelectedTaggedObject(i);
                    Dimension d = tagged as Dimension;
                    if (d != null) dims.Add(d);
                }
            }
            catch
            {
            }
            return dims;
        }

        private void PresetClicked(object sender, EventArgs e)
        {
            TolPresetButton b = sender as TolPresetButton;
            if (b == null || b.Preset == null) return;
            ApplyPreset(b.Preset);
        }

        private static double MetricScaleForWorkPart()
        {
            try
            {
                Part work = Session.GetSession().Parts.Work;
                if (work == null) return 1.0;

                BasePart.Units units = work.PartUnits;
                if (units == BasePart.Units.Inches) return 25.4;
                if (units == BasePart.Units.Meters) return 1000.0;
                if (units == BasePart.Units.Micrometers) return 0.001;
            }
            catch
            {
            }
            return 1.0;
        }

        private void ApplyPreset(TolPreset preset)
        {
            int totalSelected = 0;
            List<Dimension> dims = GetSelectedDimensions(out totalSelected);
            if (dims.Count == 0)
            {
                lblStatus.Text = "没有选中尺寸，请先在图纸里选尺寸";
                lblStatus.ForeColor = Color.FromArgb(200, 80, 70);
                try { SystemSounds.Beep.Play(); } catch { }
                return;
            }

            int ok = 0;
            int skippedAngle = 0;
            int failed = 0;
            string firstError = "";
            double metricScale = MetricScaleForWorkPart();

            foreach (Dimension d in dims)
            {
                if (d is AngularDimension)
                {
                    skippedAngle++;
                    continue;
                }

                try
                {
                    d.ToleranceType = preset.Type;
                    d.UpperToleranceValue = preset.Upper;
                    d.LowerToleranceValue = preset.Lower;
                    d.ToleranceDecimalPlaces = preset.Decimals;

                    // NX 的尺寸同时存“主单位值”和“公制值”：
                    // 毫米图纸显示的是 UpperMetricToleranceValue，
                    // 只改 UpperToleranceValue 会出现 0.003 变成 0.03 的现象。
                    d.UpperMetricToleranceValue = preset.Upper * metricScale;
                    d.LowerMetricToleranceValue = preset.Lower * metricScale;
                    d.MetricToleranceDecimalPlaces = preset.Decimals;

                    try { d.RedisplayObject(); } catch { }
                    ok++;
                }
                catch (Exception ex)
                {
                    failed++;
                    if (firstError.Length == 0) firstError = ex.Message;
                }
            }

            try
            {
                Part work = Session.GetSession().Parts.Work;
                if (work != null) work.Views.Refresh();
            }
            catch
            {
            }

            string text = "已修改 " + ok + " 个尺寸";
            if (skippedAngle > 0) text += "，跳过 " + skippedAngle + " 个角度尺寸";
            if (failed > 0) text += "，失败 " + failed + " 个";

            lblStatus.Text = text;
            lblStatus.ForeColor = ok > 0 ? UiTheme.Accent : Color.FromArgb(200, 80, 70);

            if (failed > 0 && firstError.Length > 0)
                lblLast.Text = "有失败：" + firstError;
            else
                lblLast.Text = "已应用：" + preset.Caption + "（小数位 " + preset.Decimals + "）";
        }

        private void ClearClicked(object sender, EventArgs e)
        {
            TolPreset p = new TolPreset();
            p.Caption = "清除公差";
            p.Type = ToleranceType.None;
            p.Upper = 0.0;
            p.Lower = 0.0;
            p.Decimals = 3;
            p.Note = "恢复无公差";
            ApplyPreset(p);
        }

        private void EditClicked(object sender, EventArgs e)
        {
            try
            {
                TolStore.EnsureConfig();
                Process.Start(new ProcessStartInfo("notepad.exe", "\"" + TolStore.ConfigPath + "\"")
                {
                    UseShellExecute = true
                });
                lblLast.Text = "改完预设后，点“重载”即可生效。";
            }
            catch (Exception ex)
            {
                lblLast.Text = "打不开预设文件：" + ex.Message;
            }
        }

        private void ReloadClicked(object sender, EventArgs e)
        {
            LoadPresets();
            lblLast.Text = "已重载 " + presetList.Count + " 条预设。";
            UpdateSelectionStatus();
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
            return Path.Combine(dir, "tol_ui.cfg");
        }

        private void LoadUiState()
        {
            try
            {
                string path = UiStatePath();
                if (!File.Exists(path)) return;

                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = (raw == null ? "" : raw.Trim());
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim();

                    if (key == "theme") themeMode = val;
                    else if (key == "topmost") topMostPref = (val == "1" || val.ToLowerInvariant() == "true");
                }
            }
            catch
            {
            }
        }

        private void SaveUiState()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("theme=" + themeMode);
                sb.AppendLine("topmost=" + (topMostPref ? "1" : "0"));
                File.WriteAllText(UiStatePath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }
}

