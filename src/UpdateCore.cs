using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NoteTool.Core
{
    // GitHub 批次 Release 里的单个资产文件。
    public class UpdateAsset
    {
        public string 名称 = "";
        public string 下载地址 = "";
        public long 大小 = 0;
    }

    // 一个批次 Release（标签固定 release-YYYY.MM.DD.N）。
    public class UpdateReleaseInfo
    {
        public string 标签 = "";
        public string 批次 = "";
        public string 标题 = "";
        public string 版本 = "";
        public string 说明 = "";
        public string 页面地址 = "";
        public string 发布时间 = "";
        public List<UpdateAsset> 资产 = new List<UpdateAsset>();

        public UpdateAsset 查找资产(string 名称)
        {
            if (string.IsNullOrEmpty(名称) || 资产 == null) return null;
            for (int i = 0; i < 资产.Count; i++)
            {
                if (资产[i] != null && string.Equals(资产[i].名称, 名称, StringComparison.OrdinalIgnoreCase))
                    return 资产[i];
            }
            return null;
        }
    }

    public class UpdateCheckResult
    {
        public bool 成功 = false;
        public string 错误 = "";
        public string 当前版本 = "";
        public string 当前批次 = "";
        public UpdateReleaseInfo 最新发布 = null;
        public bool 有更新 = false;
    }

    public class UpdateDownloadResult
    {
        public bool 成功 = false;
        public string 错误 = "";
        public string 安装包路径 = "";
        public string 校验值 = "";
    }

    // 检查更新数据源接口：生产实现走 GitHub，测试可替换为模拟实现。
    public interface IUpdateService
    {
        UpdateCheckResult 检查更新(string 当前版本, string 当前批次);
        UpdateDownloadResult 下载安装包(UpdateReleaseInfo 发布, string 下载根目录, Action<string> 进度);
    }

    // 检查更新的纯逻辑：解析 GitHub Releases JSON、比较批次、提取校验值、等待宿主退出后安装。
    public static class UpdateCore
    {
        public const string 仓库 = "HTcamou/HTNX-Toolbox";
        public const string 发布页面地址 = "https://github.com/HTcamou/HTNX-Toolbox/releases";
        public const string 发布接口地址 = "https://api.github.com/repos/HTcamou/HTNX-Toolbox/releases?per_page=100";
        public const string 安装包资产名 = "HTNXToolbox_Setup.exe";
        public const string 校验资产名 = "SHA256SUMS.txt";
        // 当前安装包对应的发布批次；以后每个批次发布前同步更新这里。
        public const string 当前批次 = "2026.12.27.2";
        public const string 当前版本 = "1.1.0";
        public const string 安装静默参数 = "/SILENT /SUPPRESSMSGBOXES /NORESTART";

        static readonly Regex o批次 = new Regex(@"^(?:release-)?(\d{4})\.(\d{1,2})\.(\d{1,2})\.(\d+)$",
            RegexOptions.CultureInvariant);
        static readonly Regex o版本号 = new Regex(@"(\d+\.\d+\.\d+(?:\.\d+)?)",
            RegexOptions.CultureInvariant);
        static readonly Regex o校验行 = new Regex(@"^([0-9a-fA-F]{64})\s+\*?(.+)$|^(.+?)\s+([0-9a-fA-F]{64})$",
            RegexOptions.CultureInvariant);

        public static string 下载根目录()
        {
            string s环境 = Environment.GetEnvironmentVariable("HTNX_UPDATE_DIR");
            if (!string.IsNullOrWhiteSpace(s环境)) return s环境;
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HTNX工具箱", "更新");
        }

        // 接受 release-YYYY.MM.DD.N 或 YYYY.MM.DD.N，返回规范化批次；不是合法批次返回空。
        public static string 解析批次(string 标签或批次)
        {
            if (string.IsNullOrWhiteSpace(标签或批次)) return "";
            Match m = o批次.Match(标签或批次.Trim());
            if (!m.Success) return "";
            int i年, i月, i日, i序;
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out i年)) return "";
            if (!int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out i月)) return "";
            if (!int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out i日)) return "";
            if (!int.TryParse(m.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out i序)) return "";
            if (i年 < 2000 || i月 < 1 || i月 > 12 || i日 < 1 || i日 > 31 || i序 < 1) return "";
            return i年.ToString("0000", CultureInfo.InvariantCulture) + "."
                + i月.ToString("00", CultureInfo.InvariantCulture) + "."
                + i日.ToString("00", CultureInfo.InvariantCulture) + "."
                + i序.ToString(CultureInfo.InvariantCulture);
        }

        // 批次先后比较：日期逐段按数值，同日序号按数值（10 排在 9 后）。
        public static int 比较批次(string 左, string 右)
        {
            int[] a = 拆批次(左);
            int[] b = 拆批次(右);
            if (a == null && b == null) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            for (int i = 0; i < 4; i++)
            {
                if (a[i] < b[i]) return -1;
                if (a[i] > b[i]) return 1;
            }
            return 0;
        }

        static int[] 拆批次(string 文本)
        {
            string s = 解析批次(文本);
            if (s.Length == 0) return null;
            string[] a = s.Split('.');
            if (a.Length != 4) return null;
            int[] r = new int[4];
            for (int i = 0; i < 4; i++)
            {
                if (!int.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out r[i])) return null;
            }
            return r;
        }

        public static string 解析版本号(string 文本)
        {
            if (string.IsNullOrEmpty(文本)) return "";
            Match m = o版本号.Match(文本);
            return m.Success ? m.Groups[1].Value : "";
        }

        // 解析 GitHub Releases API 返回的 JSON 数组；只保留非草稿、非预发布且标签符合批次规则的 Release。
        public static List<UpdateReleaseInfo> 解析发布列表(string json)
        {
            List<UpdateReleaseInfo> l结果 = new List<UpdateReleaseInfo>();
            object o根 = UpdateJson.解析(json);
            List<object> l项 = UpdateJson.数组(o根);
            for (int i = 0; i < l项.Count; i++)
            {
                Dictionary<string, object> o = l项[i] as Dictionary<string, object>;
                if (o == null) continue;
                if (UpdateJson.布尔(o, "draft") || UpdateJson.布尔(o, "prerelease")) continue;
                string s标签 = UpdateJson.字符串(o, "tag_name");
                string s批次 = 解析批次(s标签);
                if (s批次.Length == 0) continue;

                UpdateReleaseInfo 发布 = new UpdateReleaseInfo();
                发布.标签 = s标签;
                发布.批次 = s批次;
                发布.标题 = UpdateJson.字符串(o, "name");
                if (string.IsNullOrWhiteSpace(发布.标题)) 发布.标题 = s标签;
                发布.说明 = UpdateJson.字符串(o, "body");
                发布.页面地址 = UpdateJson.字符串(o, "html_url");
                发布.发布时间 = UpdateJson.字符串(o, "published_at");
                if (发布.发布时间.Length == 0) 发布.发布时间 = UpdateJson.字符串(o, "created_at");
                发布.版本 = 解析版本号(发布.标题);
                if (发布.版本.Length == 0) 发布.版本 = 解析版本号(发布.说明);

                List<object> l资产 = UpdateJson.数组(o.ContainsKey("assets") ? o["assets"] : null);
                for (int k = 0; k < l资产.Count; k++)
                {
                    Dictionary<string, object> o资 = l资产[k] as Dictionary<string, object>;
                    if (o资 == null) continue;
                    UpdateAsset 资 = new UpdateAsset();
                    资.名称 = UpdateJson.字符串(o资, "name");
                    资.下载地址 = UpdateJson.字符串(o资, "browser_download_url");
                    if (o资.ContainsKey("size") && o资["size"] != null)
                    {
                        try { 资.大小 = Convert.ToInt64(o资["size"], CultureInfo.InvariantCulture); }
                        catch { 资.大小 = 0; }
                    }
                    if (资.名称.Length > 0) 发布.资产.Add(资);
                }
                l结果.Add(发布);
            }
            return l结果;
        }

        public static UpdateReleaseInfo 选择最新发布(List<UpdateReleaseInfo> l发布)
        {
            if (l发布 == null || l发布.Count == 0) return null;
            UpdateReleaseInfo 最新 = null;
            for (int i = 0; i < l发布.Count; i++)
            {
                UpdateReleaseInfo p = l发布[i];
                if (p == null || string.IsNullOrEmpty(p.批次)) continue;
                if (最新 == null || 比较批次(p.批次, 最新.批次) > 0) 最新 = p;
            }
            return 最新;
        }

        public static UpdateCheckResult 检查发布(string json, string 当前版本, string 当前批次)
        {
            UpdateCheckResult 结果 = new UpdateCheckResult();
            结果.当前版本 = 当前版本 ?? "";
            结果.当前批次 = 当前批次 ?? "";
            try
            {
                List<UpdateReleaseInfo> l发布 = 解析发布列表(json);
                结果.最新发布 = 选择最新发布(l发布);
                if (结果.最新发布 == null)
                {
                    结果.成功 = false;
                    结果.错误 = "仓库里还没有批次 Release（release-YYYY.MM.DD.N）。";
                    return 结果;
                }
                结果.成功 = true;
                结果.有更新 = 比较批次(结果.最新发布.批次, 结果.当前批次) > 0;
                return 结果;
            }
            catch (Exception ex)
            {
                结果.成功 = false;
                结果.错误 = "解析 Release 信息失败：" + ex.Message;
                return 结果;
            }
        }

        // 从 SHA256SUMS.txt 提取指定文件的 SHA256（支持 "name  hash" 与 "hash  name" 两种格式）。
        public static string 提取校验值(string 校验文本, string 文件名)
        {
            if (string.IsNullOrEmpty(校验文本) || string.IsNullOrEmpty(文件名)) return "";
            string[] a行 = 校验文本.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < a行.Length; i++)
            {
                string s行 = (a行[i] ?? "").Trim();
                if (s行.Length == 0) continue;
                Match m = o校验行.Match(s行);
                if (!m.Success) continue;
                string s哈希 = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value;
                string s名 = m.Groups[2].Success ? m.Groups[2].Value.Trim() : m.Groups[3].Value.Trim();
                s名 = s名.TrimStart('*').Trim();
                if (string.Equals(s名, 文件名, StringComparison.OrdinalIgnoreCase))
                    return s哈希.ToUpperInvariant();
            }
            return "";
        }

        public static string 摘要文本(UpdateReleaseInfo 发布)
        {
            if (发布 == null) return "";
            string s = 发布.标题 ?? "";
            if (!string.IsNullOrWhiteSpace(发布.说明))
            {
                s += "\r\n\r\n" + 发布.说明.Trim();
            }
            return s.Trim();
        }

        // NX 宿主是否正在运行：插件运行在 ugraf.exe 内，下载完成后需等它退出再安装。
        public static bool 宿主在运行()
        {
            try
            {
                string s本进程 = Process.GetCurrentProcess().ProcessName;
                if (string.Equals(s本进程, "ugraf", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s本进程, "nx", StringComparison.OrdinalIgnoreCase))
                    return true;
                string[] a候选 = new string[] { "ugraf", "nx" };
                for (int i = 0; i < a候选.Length; i++)
                {
                    Process[] a进程 = Process.GetProcessesByName(a候选[i]);
                    bool b找到 = a进程 != null && a进程.Length > 0;
                    if (a进程 != null)
                    {
                        for (int k = 0; k < a进程.Length; k++)
                        {
                            try { a进程[k].Dispose(); } catch { }
                        }
                    }
                    if (b找到) return true;
                }
                return false;
            }
            catch { return false; }
        }

        public static void 启动安装程序(string 安装包路径)
        {
            if (string.IsNullOrWhiteSpace(安装包路径) || !File.Exists(安装包路径))
                throw new InvalidOperationException("安装包不存在：" + (安装包路径 ?? ""));
            ProcessStartInfo o启动 = new ProcessStartInfo(安装包路径);
            o启动.Arguments = 安装静默参数;
            o启动.UseShellExecute = true;
            o启动.Verb = "RunAs";
            Process.Start(o启动);
        }

        // 生成独立 PowerShell 守护脚本内容：等待 NX 进程退出后以管理员权限启动安装包；关闭更新窗写入取消文件则放弃安装。
        public static string 生成等待安装脚本(string 取消文件, string 日志文件)
        {
            return string.Join("\r\n", new string[]
            {
                "param([string]$SetupPath, [string]$CancelFile, [string]$LogFile, [int]$WaitPid)",
                "$ErrorActionPreference = 'SilentlyContinue'",
                "function Write-Log([string]$m) { try { Add-Content -LiteralPath $LogFile -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $m) -Encoding UTF8 } catch {} }",
                "Write-Log ('watcher started pid=' + $WaitPid)",
                "while (Get-Process -Id $WaitPid -ErrorAction SilentlyContinue) {",
                "  if (Test-Path -LiteralPath $CancelFile) { Write-Log 'cancelled'; exit 0 }",
                "  Start-Sleep -Milliseconds 400",
                "}",
                "if (Test-Path -LiteralPath $CancelFile) { Write-Log 'cancelled'; exit 0 }",
                "Start-Sleep -Milliseconds 700",
                "try {",
                "  Start-Process -FilePath $SetupPath -ArgumentList '" + 安装静默参数 + "' -Verb RunAs",
                "  Write-Log ('installer started: ' + $SetupPath)",
                "} catch {",
                "  Write-Log ('installer failed: ' + $_.Exception.Message)",
                "}",
                ""
            });
        }

        // 下载校验后拉起独立隐藏 PowerShell 守护进程，返回取消文件路径；关闭更新窗时写入该文件取消自动安装。
        public static string 启动等待安装(string 安装包路径)
        {
            return 启动等待安装(安装包路径, Process.GetCurrentProcess().Id);
        }

        public static string 启动等待安装(string 安装包路径, int 等待进程Id)
        {
            if (string.IsNullOrWhiteSpace(安装包路径) || !File.Exists(安装包路径))
                throw new InvalidOperationException("安装包不存在：" + (安装包路径 ?? ""));
            string s目录 = Path.Combine(下载根目录(), "等待安装");
            if (!Directory.Exists(s目录)) Directory.CreateDirectory(s目录);
            string s脚本 = Path.Combine(s目录, "等待关闭安装.ps1");
            string s取消 = Path.Combine(s目录, "等待关闭安装.cancel");
            string s日志 = Path.Combine(s目录, "等待关闭安装.log");
            try { if (File.Exists(s取消)) File.Delete(s取消); } catch { }
            File.WriteAllText(s脚本, 生成等待安装脚本(s取消, s日志), new UTF8Encoding(false));

            string s系统 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string s程序 = Path.Combine(s系统, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(s程序)) s程序 = "powershell.exe";
            ProcessStartInfo o启动 = new ProcessStartInfo(s程序);
            o启动.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \""
                + s脚本 + "\" -SetupPath \"" + 安装包路径 + "\" -CancelFile \"" + s取消
                + "\" -LogFile \"" + s日志 + "\" -WaitPid "
                + 等待进程Id.ToString(CultureInfo.InvariantCulture);
            o启动.UseShellExecute = false;
            o启动.CreateNoWindow = true;
            o启动.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(o启动);
            return s取消;
        }
    }

    // 生产实现：通过公开 GitHub API 读取 Release，下载安装包并按 SHA256SUMS.txt 校验。
    public class UpdateClient : IUpdateService
    {
        public UpdateCheckResult 检查更新(string 当前版本, string 当前批次)
        {
            try
            {
                string sJson = 获取文本(UpdateCore.发布接口地址, 15000);
                return UpdateCore.检查发布(sJson, 当前版本, 当前批次);
            }
            catch (Exception ex)
            {
                UpdateCheckResult 结果 = new UpdateCheckResult();
                结果.成功 = false;
                结果.当前版本 = 当前版本 ?? "";
                结果.当前批次 = 当前批次 ?? "";
                结果.错误 = 友好错误(ex);
                return 结果;
            }
        }

        public UpdateDownloadResult 下载安装包(UpdateReleaseInfo 发布, string 下载根目录, Action<string> 进度)
        {
            UpdateDownloadResult 结果 = new UpdateDownloadResult();
            try
            {
                if (发布 == null) throw new InvalidOperationException("没有可下载的 Release。");
                UpdateAsset o安装包 = 发布.查找资产(UpdateCore.安装包资产名);
                if (o安装包 == null || string.IsNullOrWhiteSpace(o安装包.下载地址))
                    throw new InvalidOperationException("该 Release 缺少 " + UpdateCore.安装包资产名 + " 安装包。");
                UpdateAsset o校验 = 发布.查找资产(UpdateCore.校验资产名);
                if (o校验 == null || string.IsNullOrWhiteSpace(o校验.下载地址))
                    throw new InvalidOperationException("该 Release 缺少 " + UpdateCore.校验资产名 + " 校验文件。");

                string s根 = string.IsNullOrWhiteSpace(下载根目录) ? UpdateCore.下载根目录() : 下载根目录;
                string s目录 = Path.Combine(s根, 发布.批次);
                Directory.CreateDirectory(s目录);
                string s目标 = Path.Combine(s目录, UpdateCore.安装包资产名);
                string s临时 = s目标 + ".part";
                try { if (File.Exists(s临时)) File.Delete(s临时); } catch { }

                if (进度 != null) 进度("正在下载安装包…");
                下载文件(o安装包.下载地址, s临时);
                if (!File.Exists(s临时) || new FileInfo(s临时).Length == 0)
                    throw new InvalidOperationException("下载的安装包为空。");

                if (进度 != null) 进度("正在读取 SHA256 校验文件…");
                string s校验文本 = 获取文本(o校验.下载地址, 15000);
                string s预期 = UpdateCore.提取校验值(s校验文本, UpdateCore.安装包资产名);
                if (string.IsNullOrEmpty(s预期))
                    throw new InvalidOperationException("SHA256SUMS.txt 中没有 " + UpdateCore.安装包资产名 + " 的校验值。");

                if (进度 != null) 进度("正在校验 SHA256…");
                string s实际 = 计算SHA256(s临时);
                if (!string.Equals(s实际, s预期, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("安装包 SHA256 校验失败，已删除下载文件。");

                if (File.Exists(s目标)) File.Delete(s目标);
                File.Move(s临时, s目标);
                结果.成功 = true;
                结果.安装包路径 = s目标;
                结果.校验值 = s实际;
                return 结果;
            }
            catch (Exception ex)
            {
                try
                {
                    if (发布 != null)
                    {
                        string s根 = string.IsNullOrWhiteSpace(下载根目录) ? UpdateCore.下载根目录() : 下载根目录;
                        string s临时 = Path.Combine(s根, 发布.批次, UpdateCore.安装包资产名 + ".part");
                        if (File.Exists(s临时)) File.Delete(s临时);
                    }
                }
                catch { }
                结果.成功 = false;
                结果.错误 = 友好错误(ex);
                return 结果;
            }
        }

        static string 获取文本(string 地址, int 超时毫秒)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            HttpWebRequest o请求 = (HttpWebRequest)WebRequest.Create(地址);
            o请求.Method = "GET";
            o请求.Timeout = 超时毫秒;
            o请求.ReadWriteTimeout = 超时毫秒;
            o请求.UserAgent = "HTNXToolbox-UpdateCheck/1.0";
            o请求.Accept = "application/vnd.github+json, application/json, */*";
            using (HttpWebResponse o响应 = (HttpWebResponse)o请求.GetResponse())
            using (Stream o流 = o响应.GetResponseStream())
            using (StreamReader o读 = new StreamReader(o流, Encoding.UTF8))
                return o读.ReadToEnd();
        }

        static void 下载文件(string 地址, string 目标路径)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            HttpWebRequest o请求 = (HttpWebRequest)WebRequest.Create(地址);
            o请求.Method = "GET";
            o请求.Timeout = 60000;
            o请求.ReadWriteTimeout = 60000;
            o请求.UserAgent = "HTNXToolbox-UpdateCheck/1.0";
            o请求.Accept = "application/octet-stream, */*";
            using (HttpWebResponse o响应 = (HttpWebResponse)o请求.GetResponse())
            using (Stream o进 = o响应.GetResponseStream())
            using (FileStream o出 = new FileStream(目标路径, FileMode.Create,
                FileAccess.Write, FileShare.None))
            {
                byte[] a缓冲 = new byte[81920];
                int i读;
                while ((i读 = o进.Read(a缓冲, 0, a缓冲.Length)) > 0) o出.Write(a缓冲, 0, i读);
            }
        }

        static string 计算SHA256(string 路径)
        {
            using (SHA256 o = SHA256.Create())
            using (FileStream o流 = File.OpenRead(路径))
            {
                byte[] a = o.ComputeHash(o流);
                StringBuilder sb = new StringBuilder(a.Length * 2);
                for (int i = 0; i < a.Length; i++) sb.Append(a[i].ToString("X2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        static string 友好错误(Exception ex)
        {
            WebException o网 = ex as WebException;
            if (o网 != null)
            {
                HttpWebResponse o响应 = o网.Response as HttpWebResponse;
                if (o响应 != null)
                    return "无法访问 GitHub Release（HTTP " + (int)o响应.StatusCode + " " + o响应.StatusDescription + "）。";
                return "无法连接 GitHub：" + o网.Message;
            }
            return ex.Message;
        }
    }

    // 只处理 Release JSON 用到的最小子集，不引第三方库，保证 csc 单文件编译。
    internal static class UpdateJson
    {
        public static object 解析(string 文本)
        {
            if (文本 == null) return null;
            int i = 0;
            object 值 = 读值(文本, ref i);
            跳过空白(文本, ref i);
            if (i < 文本.Length) throw new FormatException("JSON 末尾还有多余内容。");
            return 值;
        }

        public static List<object> 数组(object 值)
        {
            List<object> l = 值 as List<object>;
            return l ?? new List<object>();
        }

        public static string 字符串(Dictionary<string, object> d, string 键)
        {
            if (d == null || !d.ContainsKey(键) || d[键] == null) return "";
            object 值 = d[键];
            if (值 is string) return (string)值;
            if (值 is bool) return ((bool)值) ? "true" : "false";
            return Convert.ToString(值, CultureInfo.InvariantCulture);
        }

        public static bool 布尔(Dictionary<string, object> d, string 键)
        {
            if (d == null || !d.ContainsKey(键)) return false;
            object 值 = d[键];
            if (值 is bool) return (bool)值;
            if (值 is string) return string.Equals((string)值, "true", StringComparison.OrdinalIgnoreCase)
                || (string)值 == "1" || (string)值 == "是";
            try { return Convert.ToInt32(值, CultureInfo.InvariantCulture) != 0; }
            catch { return false; }
        }

        static object 读值(string 文本, ref int i)
        {
            跳过空白(文本, ref i);
            if (i >= 文本.Length) throw new FormatException("JSON 为空。");
            char c = 文本[i];
            if (c == '{') return 读对象(文本, ref i);
            if (c == '[') return 读数组(文本, ref i);
            if (c == '"') return 读字符串(文本, ref i);
            if (c == 't') { 需要(文本, ref i, "true"); return true; }
            if (c == 'f') { 需要(文本, ref i, "false"); return false; }
            if (c == 'n') { 需要(文本, ref i, "null"); return null; }
            return 读数字(文本, ref i);
        }

        static Dictionary<string, object> 读对象(string 文本, ref int i)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            i++;
            跳过空白(文本, ref i);
            if (i < 文本.Length && 文本[i] == '}') { i++; return d; }
            while (true)
            {
                跳过空白(文本, ref i);
                if (i >= 文本.Length || 文本[i] != '"') throw new FormatException("JSON 对象的键必须是字符串。");
                string 键 = 读字符串(文本, ref i);
                跳过空白(文本, ref i);
                if (i >= 文本.Length || 文本[i] != ':') throw new FormatException("JSON 对象缺少冒号。");
                i++;
                d[键] = 读值(文本, ref i);
                跳过空白(文本, ref i);
                if (i >= 文本.Length) throw new FormatException("JSON 对象没有结束。");
                if (文本[i] == ',') { i++; continue; }
                if (文本[i] == '}') { i++; return d; }
                throw new FormatException("JSON 对象分隔符不对。");
            }
        }

        static List<object> 读数组(string 文本, ref int i)
        {
            List<object> l = new List<object>();
            i++;
            跳过空白(文本, ref i);
            if (i < 文本.Length && 文本[i] == ']') { i++; return l; }
            while (true)
            {
                l.Add(读值(文本, ref i));
                跳过空白(文本, ref i);
                if (i >= 文本.Length) throw new FormatException("JSON 数组没有结束。");
                if (文本[i] == ',') { i++; continue; }
                if (文本[i] == ']') { i++; return l; }
                throw new FormatException("JSON 数组分隔符不对。");
            }
        }

        static string 读字符串(string 文本, ref int i)
        {
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < 文本.Length)
            {
                char c = 文本[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= 文本.Length) throw new FormatException("JSON 字符串转义不完整。");
                char e = 文本[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > 文本.Length) throw new FormatException("JSON Unicode 转义不完整。");
                        int 码;
                        if (!int.TryParse(文本.Substring(i, 4), NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out 码))
                            throw new FormatException("JSON Unicode 转义不对。");
                        sb.Append((char)码);
                        i += 4;
                        break;
                    default: throw new FormatException("未知的 JSON 转义：" + e);
                }
            }
            throw new FormatException("JSON 字符串没有结束。");
        }

        static object 读数字(string 文本, ref int i)
        {
            int 起 = i;
            while (i < 文本.Length)
            {
                char c = 文本[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                {
                    i++;
                    continue;
                }
                break;
            }
            if (i == 起) throw new FormatException("JSON 值无法识别。");
            string s = 文本.Substring(起, i - 起);
            long l;
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
            double d;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            throw new FormatException("JSON 数字不对：" + s);
        }

        static void 跳过空白(string 文本, ref int i)
        {
            while (i < 文本.Length)
            {
                char c = 文本[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') { i++; continue; }
                break;
            }
        }

        static void 需要(string 文本, ref int i, string 词)
        {
            if (i + 词.Length > 文本.Length
                || string.Compare(文本, i, 词, 0, 词.Length, StringComparison.Ordinal) != 0)
                throw new FormatException("JSON 值不是 " + 词 + "。");
            i += 词.Length;
        }
    }
}