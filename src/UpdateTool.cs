using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace NoteTool.Core
{
    // 外层加载器（UpdateTool.dll）反射调用：在独立 STA 线程打开非模态检查更新窗，
    // 不阻塞 NX 主界面，用户可以正常保存并关闭 NX，由后台守护进程继续自动安装。
    public static class UpdateCoreEntry
    {
        private static readonly object Sync = new object();
        private static UpdateForm LiveForm = null;

        public static void Open(string baseDir)
        {
            lock (Sync)
            {
                if (LiveForm != null && !LiveForm.IsDisposed)
                {
                    try
                    {
                        LiveForm.BeginInvoke((MethodInvoker)delegate
                        {
                            try
                            {
                                if (LiveForm.WindowState == FormWindowState.Minimized)
                                    LiveForm.WindowState = FormWindowState.Normal;
                                LiveForm.Activate();
                                LiveForm.BringToFront();
                            }
                            catch { }
                        });
                    }
                    catch { }
                    return;
                }
            }

            Thread o线程 = new Thread(delegate()
            {
                try
                {
                    UiTheme.Apply("auto");
                    UpdateForm form = new UpdateForm(baseDir);
                    lock (Sync) LiveForm = form;
                    form.FormClosed += delegate
                    {
                        lock (Sync)
                        {
                            if (object.ReferenceEquals(LiveForm, form)) LiveForm = null;
                        }
                    };
                    Application.Run(form);
                }
                catch (Exception ex)
                {
                    try
                    {
                        MessageBox.Show("启动检查更新失败：" + ex.Message,
                            "HTNX工具箱 · 检查更新", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    catch { }
                }
            });
            o线程.SetApartmentState(ApartmentState.STA);
            o线程.IsBackground = true;
            o线程.Name = "HTNX更新检查";
            o线程.Start();
        }
    }

    // 检查更新窗口：读取公开仓库的批次 Release，下载 HTNXToolbox_Setup.exe 并按 SHA256 校验；
    // 下载校验后等 NX 退出再自动启动安装包同名覆盖，不直接替换正在使用的 DLL。
    public class UpdateForm : Form
    {
        static readonly Color 色蓝 = Color.FromArgb(37, 99, 235);
        static readonly Color 色绿 = Color.FromArgb(22, 139, 78);
        static readonly Color 色橙 = Color.FromArgb(184, 102, 11);
        static readonly Color 色红 = Color.FromArgb(201, 62, 62);

        readonly IUpdateService 服务;
        readonly string s当前版本;
        readonly string s当前批次;
        readonly Func<bool> f宿主在运行;
        readonly Func<string, string> f启动等待安装;
        readonly Action<string> f启动安装程序;
        readonly string s图标目录;

        Panel 头区;
        Label lbl标题;
        Label lbl状态标题;
        Label lbl徽标;
        Label lbl当前信息;
        Label lbl最新信息;
        Label lbl发布信息;
        Label lbl说明标题;
        TextBox txt说明;
        ProgressBar bar进度;
        Label lbl进度;
        Panel 底栏;
        RoundButton btn打开Release;
        RoundButton btn打开目录;
        RoundButton btn下载;
        RoundButton btn关闭;

        UpdateReleaseInfo 最新发布 = null;
        bool b检查中 = false;
        bool b下载中 = false;
        bool b已关闭 = false;
        bool b等待宿主关闭 = false;
        bool b安装已启动 = false;
        string s取消安装文件 = "";

        public UpdateForm(string baseDir)
            : this(baseDir, new UpdateClient(), 程序版本(), UpdateCore.当前批次,
                UpdateCore.宿主在运行, UpdateCore.启动等待安装, UpdateCore.启动安装程序)
        {
        }

        // 测试用构造：可注入模拟服务和宿主回调，不联网、不真的启动安装包。
        public UpdateForm(string baseDir, IUpdateService 服务, string 当前版本, string 当前批次,
            Func<bool> 宿主在运行, Func<string, string> 启动等待安装, Action<string> 启动安装程序)
        {
            if (服务 == null) throw new ArgumentNullException("服务");
            this.服务 = 服务;
            s当前版本 = 当前版本 ?? "";
            s当前批次 = 当前批次 ?? "";
            f宿主在运行 = 宿主在运行;
            f启动等待安装 = 启动等待安装;
            f启动安装程序 = 启动安装程序;
            s图标目录 = baseDir ?? "";

            UiTheme.Apply("auto");
            Icon = PluginIcon.Load(s图标目录, "nx_update");
            Text = "HTNX工具箱 · 检查更新";
            Font = new Font("Microsoft YaHei", 9f);
            BackColor = UiTheme.Bg;
            ForeColor = UiTheme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            TopMost = false;
            ClientSize = new Size(740, 590);

            建界面();
            复位检查状态();

            Load += delegate { 开始检查(); };
            FormClosing += delegate { 取消等待安装(); };
            FormClosed += delegate { b已关闭 = true; };
        }

        static string 程序版本()
        {
            try
            {
                Version v = typeof(UpdateCoreEntry).Assembly.GetName().Version;
                if (v != null)
                    return v.Major.ToString() + "." + v.Minor.ToString() + "." + Math.Max(0, v.Build).ToString();
            }
            catch { }
            return UpdateCore.当前版本;
        }

        void 建界面()
        {
            头区 = new Panel();
            头区.Location = new Point(0, 0);
            头区.Size = new Size(740, 96);
            头区.BackColor = UiTheme.Card;
            头区.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(UiTheme.Border))
                    e.Graphics.DrawLine(p, 0, 头区.Height - 1, 头区.Width, 头区.Height - 1);
            };
            Controls.Add(头区);

            lbl标题 = new Label();
            lbl标题.Text = "HTNX工具箱 · 检查更新";
            lbl标题.Font = new Font("Microsoft YaHei", 13f, FontStyle.Bold);
            lbl标题.ForeColor = UiTheme.Text;
            lbl标题.AutoSize = true;
            lbl标题.Location = new Point(24, 14);
            头区.Controls.Add(lbl标题);

            lbl状态标题 = new Label();
            lbl状态标题.Text = "正在检查更新...";
            lbl状态标题.Font = new Font("Microsoft YaHei", 10f, FontStyle.Bold);
            lbl状态标题.ForeColor = UiTheme.Text;
            lbl状态标题.AutoSize = true;
            lbl状态标题.Location = new Point(24, 46);
            头区.Controls.Add(lbl状态标题);

            lbl当前信息 = new Label();
            lbl当前信息.Text = "当前版本：" + s当前版本 + "（批次 " + s当前批次 + "）";
            lbl当前信息.Font = new Font("Microsoft YaHei", 9f);
            lbl当前信息.ForeColor = UiTheme.SubText;
            lbl当前信息.AutoSize = true;
            lbl当前信息.Location = new Point(24, 71);
            头区.Controls.Add(lbl当前信息);

            lbl徽标 = new Label();
            lbl徽标.Text = "检查中";
            lbl徽标.Font = new Font("Microsoft YaHei", 9f, FontStyle.Bold);
            lbl徽标.AutoSize = false;
            lbl徽标.Size = new Size(96, 26);
            lbl徽标.Location = new Point(620, 20);
            lbl徽标.TextAlign = ContentAlignment.MiddleCenter;
            头区.Controls.Add(lbl徽标);

            lbl最新信息 = new Label();
            lbl最新信息.Text = "最新版本：正在获取...";
            lbl最新信息.Font = new Font("Microsoft YaHei", 9.5f, FontStyle.Bold);
            lbl最新信息.ForeColor = UiTheme.Text;
            lbl最新信息.AutoSize = false;
            lbl最新信息.AutoEllipsis = true;
            lbl最新信息.Location = new Point(24, 112);
            lbl最新信息.Size = new Size(692, 24);
            Controls.Add(lbl最新信息);

            lbl发布信息 = new Label();
            lbl发布信息.Text = "发布仓库：" + UpdateCore.仓库;
            lbl发布信息.Font = new Font("Microsoft YaHei", 9f);
            lbl发布信息.ForeColor = UiTheme.SubText;
            lbl发布信息.AutoSize = false;
            lbl发布信息.AutoEllipsis = true;
            lbl发布信息.Location = new Point(24, 140);
            lbl发布信息.Size = new Size(692, 22);
            Controls.Add(lbl发布信息);

            lbl说明标题 = new Label();
            lbl说明标题.Text = "更新说明";
            lbl说明标题.Font = new Font("Microsoft YaHei", 9f, FontStyle.Bold);
            lbl说明标题.ForeColor = UiTheme.Text;
            lbl说明标题.AutoSize = true;
            lbl说明标题.Location = new Point(24, 172);
            Controls.Add(lbl说明标题);

            txt说明 = new TextBox();
            txt说明.Location = new Point(24, 194);
            txt说明.Size = new Size(692, 200);
            txt说明.Multiline = true;
            txt说明.ReadOnly = true;
            txt说明.WordWrap = true;
            txt说明.ScrollBars = ScrollBars.Vertical;
            txt说明.BorderStyle = BorderStyle.FixedSingle;
            txt说明.BackColor = UiTheme.Card;
            txt说明.ForeColor = UiTheme.Text;
            txt说明.Font = new Font("Microsoft YaHei", 9f);
            txt说明.TabStop = false;
            Controls.Add(txt说明);

            bar进度 = new ProgressBar();
            bar进度.Location = new Point(24, 408);
            bar进度.Size = new Size(692, 18);
            bar进度.Minimum = 0;
            bar进度.Maximum = 100;
            bar进度.Style = ProgressBarStyle.Continuous;
            Controls.Add(bar进度);

            lbl进度 = new Label();
            lbl进度.Location = new Point(24, 434);
            lbl进度.Size = new Size(692, 60);
            lbl进度.AutoSize = false;
            lbl进度.Font = new Font("Microsoft YaHei", 9f);
            lbl进度.ForeColor = UiTheme.SubText;
            Controls.Add(lbl进度);

            底栏 = new Panel();
            底栏.Location = new Point(0, 508);
            底栏.Size = new Size(740, 82);
            底栏.BackColor = UiTheme.Bg;
            底栏.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(UiTheme.Border))
                    e.Graphics.DrawLine(p, 0, 0, 底栏.Width, 0);
            };
            Controls.Add(底栏);

            btn打开Release = 新建按钮("打开 Release 页面", 24, 22, 168, false);
            btn打开Release.Click += delegate { 打开Release页面(); };
            底栏.Controls.Add(btn打开Release);

            btn打开目录 = 新建按钮("打开下载目录", 202, 22, 136, false);
            btn打开目录.Click += delegate { 打开下载目录(); };
            底栏.Controls.Add(btn打开目录);

            btn下载 = 新建按钮("下载并安装", 446, 22, 154, true);
            btn下载.Click += delegate { 开始下载(); };
            底栏.Controls.Add(btn下载);

            btn关闭 = 新建按钮("关闭", 610, 22, 106, false);
            btn关闭.Click += delegate { Close(); };
            底栏.Controls.Add(btn关闭);
        }

        RoundButton 新建按钮(string 文字, int x, int y, int w, bool accent)
        {
            RoundButton b = new RoundButton();
            b.Text = 文字;
            b.Location = new Point(x, y);
            b.Size = new Size(w, 36);
            b.Accent = accent;
            b.Font = new Font("Microsoft YaHei", 9.5f);
            return b;
        }

        void 复位检查状态()
        {
            设状态("正在检查更新...", "检查中", 色蓝);
            lbl最新信息.Text = "最新版本：正在获取...";
            lbl发布信息.Text = "发布仓库：" + UpdateCore.仓库;
            txt说明.Text = "";
            bar进度.Value = 0;
            lbl进度.ForeColor = UiTheme.SubText;
            lbl进度.Text = "正在从 GitHub 读取最新发布批次...";
            btn下载.Enabled = false;
            btn下载.Text = "下载并安装";
            btn打开Release.Enabled = true;
            btn打开目录.Enabled = true;
        }

        void 设状态(string 标题, string 徽标, Color 徽标前景)
        {
            lbl状态标题.Text = 标题 ?? "";
            lbl徽标.Text = 徽标 ?? "";
            lbl徽标.ForeColor = 徽标前景;
            if (徽标前景 == 色红) lbl徽标.BackColor = Color.FromArgb(253, 236, 236);
            else if (徽标前景 == 色绿) lbl徽标.BackColor = Color.FromArgb(233, 246, 237);
            else if (徽标前景 == 色橙) lbl徽标.BackColor = Color.FromArgb(255, 243, 224);
            else lbl徽标.BackColor = Color.FromArgb(234, 242, 255);
        }

        void 在界面执行(Action a)
        {
            if (b已关闭 || IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(a);
                else a();
            }
            catch { }
        }

        void 开始检查()
        {
            if (b检查中) return;
            b检查中 = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult r;
                try
                {
                    r = 服务.检查更新(s当前版本, s当前批次);
                    if (r == null)
                    {
                        r = new UpdateCheckResult();
                        r.成功 = false;
                        r.错误 = "检查更新没有返回结果。";
                    }
                }
                catch (Exception ex)
                {
                    r = new UpdateCheckResult();
                    r.成功 = false;
                    r.错误 = ex.Message;
                }
                在界面执行(delegate { 处理检查结果(r); });
            });
        }

        void 处理检查结果(UpdateCheckResult r)
        {
            b检查中 = false;
            if (b已关闭) return;
            lbl当前信息.Text = "当前版本：" + s当前版本 + "（批次 " + s当前批次 + "）";
            if (!r.成功)
            {
                最新发布 = null;
                设状态("检查更新失败", "检查失败", 色红);
                lbl最新信息.Text = "最新版本：获取失败";
                lbl发布信息.Text = "发布仓库：" + UpdateCore.仓库;
                txt说明.Text = (r.错误 ?? "") + "\r\n\r\n可以点击「打开 Release 页面」手动下载安装包。";
                lbl进度.ForeColor = 色红;
                lbl进度.Text = r.错误 ?? "检查更新失败。";
                bar进度.Value = 0;
                btn下载.Enabled = false;
                btn下载.Text = "下载并安装";
                return;
            }

            最新发布 = r.最新发布;
            if (最新发布 == null)
            {
                设状态("检查更新失败", "无发布", 色红);
                lbl最新信息.Text = "最新版本：暂无可用发布";
                lbl发布信息.Text = "发布仓库：" + UpdateCore.仓库;
                txt说明.Text = "仓库中还没有符合批次格式（release-YYYY.MM.DD.N）的正式 Release。";
                lbl进度.ForeColor = 色红;
                lbl进度.Text = "没有可用发布。";
                btn下载.Enabled = false;
                return;
            }

            string s版本 = string.IsNullOrWhiteSpace(最新发布.版本) ? "未标注" : 最新发布.版本;
            lbl最新信息.Text = "最新版本：" + s版本 + "（批次 " + 最新发布.批次 + "）";
            string s时间 = 格式化时间(最新发布.发布时间);
            lbl发布信息.Text = "Release：" + (最新发布.标题 ?? "") + (s时间.Length > 0 ? "    发布时间：" + s时间 : "");
            string s说明 = 规范化换行(最新发布.说明 ?? "").Trim();
            if (s说明.Length == 0) s说明 = "（该 Release 没有填写更新说明）";
            txt说明.Text = s说明;
            txt说明.SelectionStart = 0;
            txt说明.SelectionLength = 0;

            if (r.有更新)
            {
                设状态("发现新版本", "可更新", 色橙);
                bar进度.Value = 0;
                lbl进度.ForeColor = UiTheme.SubText;
                lbl进度.Text = "点击「下载并安装」：安装包下载并通过 SHA256 校验后，请保存并关闭 NX，关闭后会自动启动安装程序覆盖安装。";
                btn下载.Enabled = true;
                btn下载.Text = "下载并安装";
            }
            else
            {
                设状态("当前已是最新版本", "已是最新", 色绿);
                bar进度.Value = 100;
                lbl进度.ForeColor = UiTheme.SubText;
                lbl进度.Text = "当前版本不需要更新。";
                btn下载.Enabled = false;
                btn下载.Text = "已是最新";
            }
        }

        static string 规范化换行(string 文本)
        {
            if (string.IsNullOrEmpty(文本)) return "";
            return 文本.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        }

        static string 格式化时间(string 文本)
        {
            if (string.IsNullOrWhiteSpace(文本)) return "";
            DateTime t;
            if (DateTime.TryParse(文本, out t))
                return t.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            return 文本.Trim();
        }

        void 开始下载()
        {
            if (最新发布 == null || b下载中) return;
            b下载中 = true;
            设状态("正在下载更新", "下载中", 色蓝);
            bar进度.Value = 10;
            lbl进度.ForeColor = UiTheme.SubText;
            lbl进度.Text = "正在下载安装包…";
            btn下载.Enabled = false;
            btn下载.Text = "下载中...";

            UpdateReleaseInfo 发布 = 最新发布;
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateDownloadResult r;
                try
                {
                    r = 服务.下载安装包(发布, null, delegate(string msg)
                    {
                        在界面执行(delegate
                        {
                            if (b已关闭 || !b下载中) return;
                            lbl进度.ForeColor = UiTheme.SubText;
                            lbl进度.Text = msg ?? "";
                        });
                    });
                    if (r == null)
                    {
                        r = new UpdateDownloadResult();
                        r.成功 = false;
                        r.错误 = "下载没有返回结果。";
                    }
                }
                catch (Exception ex)
                {
                    r = new UpdateDownloadResult();
                    r.成功 = false;
                    r.错误 = ex.Message;
                }
                在界面执行(delegate { 处理下载结果(r); });
            });
        }

        void 处理下载结果(UpdateDownloadResult r)
        {
            b下载中 = false;
            if (b已关闭) return;
            if (!r.成功)
            {
                设状态("下载更新失败", "下载失败", 色红);
                bar进度.Value = 0;
                lbl进度.ForeColor = 色红;
                lbl进度.Text = r.错误 ?? "下载更新失败。";
                btn下载.Enabled = true;
                btn下载.Text = "重试下载";
                return;
            }

            bar进度.Value = 100;
            lbl进度.ForeColor = UiTheme.SubText;
            try
            {
                bool b宿主在 = f宿主在运行 != null && f宿主在运行();
                if (b宿主在 && f启动等待安装 != null)
                {
                    s取消安装文件 = f启动等待安装(r.安装包路径);
                    b等待宿主关闭 = true;
                    设状态("等待关闭 NX", "待安装", 色橙);
                    lbl进度.Text = "安装包已下载并通过 SHA256 校验。\r\n请保存并关闭 NX，NX 退出后会自动启动安装程序覆盖安装；关闭本窗口可取消自动安装。";
                    btn下载.Text = "等待关闭 NX";
                    btn下载.Enabled = false;
                }
                else if (f启动安装程序 != null)
                {
                    f启动安装程序(r.安装包路径);
                    b安装已启动 = true;
                    设状态("安装程序已启动", "安装中", 色蓝);
                    lbl进度.Text = "安装包已下载并通过 SHA256 校验，安装程序已启动。";
                    btn下载.Text = "已启动安装";
                    btn下载.Enabled = false;
                }
                else
                {
                    设状态("更新包已下载", "待安装", 色橙);
                    lbl进度.Text = "安装包已下载到：\r\n" + r.安装包路径;
                    btn下载.Enabled = false;
                }
            }
            catch (Exception ex)
            {
                设状态("启动安装失败", "失败", 色红);
                lbl进度.ForeColor = 色红;
                lbl进度.Text = "安装包已下载到：\r\n" + (r.安装包路径 ?? "") + "\r\n但自动安装启动失败：" + ex.Message;
                btn下载.Enabled = false;
                btn下载.Text = "下载并安装";
            }
        }

        void 取消等待安装()
        {
            try
            {
                if (b等待宿主关闭 && !b安装已启动 && s取消安装文件.Length > 0)
                    File.WriteAllText(s取消安装文件, "cancel", new System.Text.UTF8Encoding(false));
            }
            catch { }
        }

        void 打开Release页面()
        {
            try
            {
                string s地址 = 最新发布 != null && !string.IsNullOrWhiteSpace(最新发布.页面地址)
                    ? 最新发布.页面地址 : UpdateCore.发布页面地址;
                ProcessStartInfo o = new ProcessStartInfo(s地址);
                o.UseShellExecute = true;
                Process.Start(o);
            }
            catch { }
        }

        void 打开下载目录()
        {
            try
            {
                string s根 = UpdateCore.下载根目录();
                Directory.CreateDirectory(s根);
                string s目录 = s根;
                if (最新发布 != null && !string.IsNullOrEmpty(最新发布.批次))
                {
                    string s批次目录 = Path.Combine(s根, 最新发布.批次);
                    if (Directory.Exists(s批次目录)) s目录 = s批次目录;
                }
                Process.Start("explorer.exe", "\"" + s目录 + "\"");
            }
            catch { }
        }
    }
}