//=====================================================================
//  HTNX工具箱 —— 注释助手外层加载器（编译成 NoteTool.dll）
//  作用：只负责把 NoteTool.Core.dll 按字节读进来、创建面板。
//        因为 Core 不是用 LoadFrom 加载的，文件不会被锁，
//        改完代码重编 Core，再点一次菜单就是新版，不用重启 NX。
//  注意：这个文件尽量别改；要改功能都改 NoteTool.cs（Core）。
//=====================================================================
using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using NXOpen;

namespace NoteTool
{
    public class EntryPoint
    {
        private static Form liveForm = null;

        public static int Main(string[] args)
        {
            string dir = "";
            try
            {
                // NX 可能把 DLL 影子复制到临时目录，Location 会指到副本；
                // 用 CodeBase 找回真实安装目录，Core 和模板都在那里
                try
                {
                    string codeBase = Assembly.GetExecutingAssembly().CodeBase;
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
                    dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                }
                if (string.IsNullOrEmpty(dir))
                {
                    dir = AppDomain.CurrentDomain.BaseDirectory;
                }

                string corePath = Path.Combine(dir, "NoteTool.Core.dll");
                if (!File.Exists(corePath))
                {
                    ShowError("找不到核心文件：" + corePath);
                    return 1;
                }

                // 先关掉上一次的面板，让旧代码停止工作
                if (liveForm != null && !liveForm.IsDisposed)
                {
                    try { liveForm.Close(); } catch { }
                    liveForm = null;
                }

                // 关键：按字节加载，不锁文件。重编 Core 后点菜单即可换新版。
                byte[] bytes = File.ReadAllBytes(corePath);
                Assembly core = Assembly.Load(bytes);

                Type entry = core.GetType("NoteTool.Core.CoreEntry");
                if (entry == null)
                {
                    ShowError("NoteTool.Core.dll 里找不到 NoteTool.Core.CoreEntry。");
                    return 1;
                }

                MethodInfo create = entry.GetMethod("CreateForm");
                object obj = create.Invoke(null, new object[] { dir });

                liveForm = obj as Form;
                if (liveForm == null)
                {
                    ShowError("创建面板失败：返回对象不是窗体。");
                    return 1;
                }

                liveForm.FormClosed += delegate { liveForm = null; };
                liveForm.Show();
                liveForm.Activate();
            }
            catch (Exception ex)
            {
                ShowError("启动失败：" + ex.Message +
                    (ex.InnerException == null ? "" : "\n" + ex.InnerException.Message));
            }
            return 0;
        }

        private static void ShowError(string message)
        {
            try
            {
                UI.GetUI().NXMessageBox.Show("注释助手", NXMessageBox.DialogType.Error, message);
            }
            catch
            {
                try
                {
                    MessageBox.Show(message, "注释助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch
                {
                }
            }
        }

        /// <summary>面板是无模态的，加载器要一直留到 NX 退出</summary>
        public static int GetUnloadOption(string arg)
        {
            return (int)Session.LibraryUnloadOption.AtTermination;
        }
    }
}
