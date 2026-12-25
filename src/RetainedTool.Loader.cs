//=====================================================================
//  HTNX工具箱 —— 尺寸检查外层加载器（编译成 RetainedTool.dll）
//  作用：按字节加载 NoteTool.Core.dll，调用“选中悬空尺寸”入口。
//        只做选中，不删除、不改图纸。
//=====================================================================
using System;
using System.IO;
using System.Reflection;
using NXOpen;

namespace NoteTool.Retained
{
    public class EntryPoint
    {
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

                byte[] bytes = File.ReadAllBytes(corePath);
                Assembly core = Assembly.Load(bytes);
                Type entry = core.GetType("NoteTool.Core.RetainedCoreEntry");
                if (entry == null)
                {
                    ShowError("NoteTool.Core.dll 里找不到 NoteTool.Core.RetainedCoreEntry。");
                    return 1;
                }

                MethodInfo run = entry.GetMethod("Run");
                run.Invoke(null, new object[] { dir });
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
                UI.GetUI().NXMessageBox.Show("HTNX工具箱 · 尺寸检查", NXMessageBox.DialogType.Error, message);
            }
            catch
            {
                try
                {
                    System.Windows.Forms.MessageBox.Show(message, "HTNX工具箱 · 尺寸检查",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Error);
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
