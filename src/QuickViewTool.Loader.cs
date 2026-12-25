//=====================================================================
//  HTNX工具箱 · 快速视图 —— 外层加载器（编译成 QuickViewTool.dll）
//  作用：把 NoteTool.Core.dll 按字节读进来，反射创建“快速视图”面板。
//        Core 文件不会被锁，改完重编后重新点一次菜单就是新版。
//=====================================================================
using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using NXOpen;

namespace NoteTool.QuickView
{
    public class EntryPoint
    {
        private static Form liveForm = null;

        public static int Main(string[] args)
        {
            string dir = "";
            try
            {
                try
                {
                    string codeBase = Assembly.GetExecutingAssembly().CodeBase;
                    if (!string.IsNullOrEmpty(codeBase))
                    {
                        string local = new Uri(codeBase).LocalPath;
                        if (File.Exists(local)) dir = Path.GetDirectoryName(local);
                    }
                }
                catch
                {
                }

                if (string.IsNullOrEmpty(dir))
                    dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (string.IsNullOrEmpty(dir))
                    dir = AppDomain.CurrentDomain.BaseDirectory;

                string corePath = Path.Combine(dir, "NoteTool.Core.dll");
                if (!File.Exists(corePath))
                {
                    ShowError("找不到核心文件：" + corePath);
                    return 1;
                }

                if (liveForm != null && !liveForm.IsDisposed)
                {
                    try { liveForm.Close(); } catch { }
                    liveForm = null;
                }

                byte[] bytes = File.ReadAllBytes(corePath);
                Assembly core = Assembly.Load(bytes);

                Type entry = core.GetType("NoteTool.Core.QuickViewCoreEntry");
                if (entry == null)
                {
                    ShowError("NoteTool.Core.dll 里找不到 NoteTool.Core.QuickViewCoreEntry。");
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
                UI.GetUI().NXMessageBox.Show("HTNX工具箱 · 快速视图", NXMessageBox.DialogType.Error, message);
            }
            catch
            {
                try
                {
                    MessageBox.Show(message, "HTNX工具箱 · 快速视图", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch
                {
                }
            }
        }

        public static int GetUnloadOption(string arg)
        {
            return (int)Session.LibraryUnloadOption.AtTermination;
        }
    }
}