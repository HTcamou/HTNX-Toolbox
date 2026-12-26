using System;
using System.IO;
using System.Text;
using NoteTool.Core;

// HTNX工具箱 检查更新核心逻辑自测。
// 编译：csc /nologo /target:exe /codepage:65001 /out:TestUpdateCore.exe src\UpdateCore.cs tests\TestUpdateCore.cs
// 运行：TestUpdateCore.exe                只跑离线单元测试
//       TestUpdateCore.exe --live <目录>  联网读取公开 Release、下载安装包并校验 SHA256
public static class TestUpdateCore
{
    static int passed = 0;

    static void Check(bool cond, string name)
    {
        if (!cond) throw new Exception("断言失败：" + name);
        passed++;
    }

    static void Eq(string actual, string expected, string name)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new Exception("断言失败：" + name + "，期望 [" + expected + "]，实际 [" + actual + "]");
        passed++;
    }

    public static int Main(string[] args)
    {
        try
        {
            RunUnit();
            Console.WriteLine("离线自测通过：" + passed + " 项");
            if (args.Length >= 1 && args[0] == "--live")
            {
                string dir = args.Length >= 2 ? args[1] : Path.Combine(Path.GetTempPath(), "HTNXUpdateTest");
                RunLive(dir);
                Console.WriteLine("实网检查更新与下载校验通过，累计 " + passed + " 项");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("测试失败：" + ex.Message);
            return 1;
        }
    }

    static void RunUnit()
    {
        Eq(UpdateCore.解析批次("release-2026.12.27.1"), "2026.12.27.1", "解析 release 标签");
        Eq(UpdateCore.解析批次("2026.12.27.10"), "2026.12.27.10", "解析裸批次");
        Eq(UpdateCore.解析批次(" release-2026.1.2.3 "), "2026.01.02.3", "解析并补零");
        Eq(UpdateCore.解析批次("release-1.0.0"), "", "拒绝三段版本标签");
        Eq(UpdateCore.解析批次("release-2026.13.01.1"), "", "拒绝非法月份");
        Eq(UpdateCore.解析批次("release-2026.12.27.0"), "", "拒绝序号 0");
        Eq(UpdateCore.解析批次(""), "", "空标签");

        Check(UpdateCore.比较批次("2026.12.27.2", "2026.12.27.1") > 0, "同日序号比较");
        Check(UpdateCore.比较批次("2026.12.27.10", "2026.12.27.9") > 0, "同日序号 10 在 9 后");
        Check(UpdateCore.比较批次("2026.12.28.1", "2026.12.27.99") > 0, "日期优先于序号");
        Check(UpdateCore.比较批次("2026.12.27.1", "2026.12.27.1") == 0, "批次相等");
        Check(UpdateCore.比较批次("bad", "2026.12.27.1") < 0, "非法批次排最前");

        Eq(UpdateCore.解析版本号("HTNX工具箱 1.1.0（发布批次 2026.12.27.1）"), "1.1.0", "从标题解析三段版本");
        Eq(UpdateCore.解析版本号("版本：1.2.3"), "1.2.3", "从正文解析三段版本");
        Eq(UpdateCore.解析版本号("没有版本"), "", "无版本返回空");

        string json = @"[
          {""tag_name"":""release-2026.12.27.9"",""name"":""HTNX工具箱 9.9.9"",""draft"":true,""prerelease"":false,""body"":""草稿"",""html_url"":""u0"",""published_at"":""2026-12-27T10:00:00Z"",""assets"":[]},
          {""tag_name"":""release-2026.12.27.8"",""name"":""HTNX工具箱 8.8.8"",""draft"":false,""prerelease"":true,""body"":""预发布"",""html_url"":""u1"",""published_at"":""2026-12-27T10:00:00Z"",""assets"":[]},
          {""tag_name"":""release-1.0.0"",""name"":""HTNX工具箱 1.0.0"",""draft"":false,""prerelease"":false,""body"":""旧版本标签"",""html_url"":""u2"",""published_at"":""2026-12-25T10:00:00Z"",""assets"":[]},
          {""tag_name"":""release-2026.12.27.1"",""name"":""HTNX工具箱 1.1.0（发布批次 2026.12.27.1）"",""draft"":false,""prerelease"":false,""body"":""新增检查更新。\n修复若干问题。"",""html_url"":""https://github.com/HTcamou/HTNX-Toolbox/releases/tag/release-2026.12.27.1"",""published_at"":""2026-12-27T08:00:00Z"",""assets"":[
            {""name"":""HTNXToolbox_Setup.exe"",""browser_download_url"":""https://example.invalid/setup.exe"",""size"":123456},
            {""name"":""SHA256SUMS.txt"",""browser_download_url"":""https://example.invalid/SHA256SUMS.txt"",""size"":88}
          ]},
          {""tag_name"":""release-2026.12.27.2"",""name"":""HTNX工具箱 1.2.0（发布批次 2026.12.27.2）"",""draft"":false,""prerelease"":false,""body"":""1.2.0 更新说明"",""html_url"":""https://github.com/HTcamou/HTNX-Toolbox/releases/tag/release-2026.12.27.2"",""published_at"":""2026-12-27T09:00:00Z"",""assets"":[
            {""name"":""HTNXToolbox_Setup.exe"",""browser_download_url"":""https://example.invalid/setup2.exe"",""size"":222222},
            {""name"":""SHA256SUMS.txt"",""browser_download_url"":""https://example.invalid/SHA256SUMS2.txt"",""size"":99}
          ]}
        ]";
        UpdateCheckResult r = UpdateCore.检查发布(json, "1.1.0", "2026.12.27.1");
        Check(r.成功, "检查发布成功");
        Check(r.有更新, "发现更高批次");
        Check(r.最新发布 != null, "最新发布非空");
        Eq(r.最新发布.标签, "release-2026.12.27.2", "选择最大合法批次并跳过草稿/预发布");
        Eq(r.最新发布.批次, "2026.12.27.2", "最新批次");
        Eq(r.最新发布.版本, "1.2.0", "最新版本号");
        Eq(r.最新发布.页面地址, "https://github.com/HTcamou/HTNX-Toolbox/releases/tag/release-2026.12.27.2", "Release 页面地址");
        Check(r.最新发布.查找资产("HTNXToolbox_Setup.exe") != null, "查找安装包资产");
        Eq(r.最新发布.查找资产("htnxtoolbox_setup.exe").下载地址, "https://example.invalid/setup2.exe", "资产名大小写不敏感");
        Check(r.最新发布.查找资产("HTNXToolbox_Setup.exe").大小 == 222222, "资产大小");
        Check(r.最新发布.查找资产("不存在") == null, "查找不存在的资产返回 null");

        UpdateCheckResult same = UpdateCore.检查发布(json, "1.2.0", "2026.12.27.2");
        Check(same.成功, "同批次检查成功");
        Check(!same.有更新, "同批次无更新");

        UpdateCheckResult older = UpdateCore.检查发布(json, "1.0.0", "2026.12.25.7");
        Check(older.成功 && older.有更新, "旧批次有更新");

        UpdateCheckResult noRelease = UpdateCore.检查发布(@"[{""tag_name"":""release-1.0.0"",""draft"":false,""prerelease"":false}]", "1.1.0", "2026.12.27.1");
        Check(!noRelease.成功, "没有批次 Release 时失败");
        Check(noRelease.错误.IndexOf("批次 Release") >= 0, "没有发布时的提示");

        UpdateCheckResult badJson = UpdateCore.检查发布("[not json", "1.1.0", "2026.12.27.1");
        Check(!badJson.成功, "坏 JSON 失败");
        Check(badJson.错误.IndexOf("解析 Release 信息失败") >= 0, "坏 JSON 提示");

        string hash = new string('A', 64);
        Eq(UpdateCore.提取校验值(hash + "  HTNXToolbox_Setup.exe\r\n" + new string('B', 64) + "  NoteTool.Core.dll\r\n", "HTNXToolbox_Setup.exe"), hash, "提取 name  hash 校验值");
        string hash2 = new string('c', 64);
        Eq(UpdateCore.提取校验值(hash2 + " *HTNXToolbox_Setup.exe\n", "htnxtoolbox_setup.exe"), hash2.ToUpperInvariant(), "提取 hash  *name 并转大写");
        Eq(UpdateCore.提取校验值(hash + "  Other.exe\n", "HTNXToolbox_Setup.exe"), "", "未找到校验值返回空");

        string script = UpdateCore.生成等待安装脚本(@"C:\tmp\cancel", @"C:\tmp\log");
        Check(script.IndexOf("WaitPid") >= 0, "守护脚本等待 PID");
        Check(script.IndexOf("Test-Path -LiteralPath $CancelFile") >= 0, "守护脚本检查取消文件");
        Check(script.IndexOf(UpdateCore.安装静默参数) >= 0, "守护脚本使用静默安装参数");
        Check(script.IndexOf("-Verb RunAs") >= 0, "守护脚本以管理员启动");
        Check(script.IndexOf("-Yes") < 0, "守护脚本不带旧 -Yes 参数");

        Eq(UpdateCore.当前版本, "1.1.0", "当前版本常量");
        Eq(UpdateCore.当前批次, "2026.12.27.1", "当前批次常量");
        Eq(UpdateCore.仓库, "HTcamou/HTNX-Toolbox", "仓库常量");
        Eq(UpdateCore.安装包资产名, "HTNXToolbox_Setup.exe", "安装包资产名");
    }

    static void RunLive(string dir)
    {
        IUpdateService service = new UpdateClient();
        UpdateCheckResult r = service.检查更新(UpdateCore.当前版本, UpdateCore.当前批次);
        if (!r.成功) throw new Exception("实网检查失败：" + r.错误);
        Check(r.最新发布 != null, "实网拿到最新 Release");
        Check(!r.有更新, "当前版本已是最新");
        Console.WriteLine("实网最新 Release：" + r.最新发布.标题 + " / 批次 " + r.最新发布.批次);

        UpdateDownloadResult d = service.下载安装包(r.最新发布, dir, delegate(string msg) { Console.WriteLine("  " + msg); });
        if (!d.成功) throw new Exception("实网下载失败：" + d.错误);
        Check(File.Exists(d.安装包路径), "下载安装包存在");
        Check(new FileInfo(d.安装包路径).Length > 1000000, "安装包大小合理");
        Check(d.校验值.Length == 64, "返回 SHA256 长度");
        Console.WriteLine("实网下载并校验成功：" + d.安装包路径 + "（" + new FileInfo(d.安装包路径).Length + " 字节，SHA256 " + d.校验值 + "）");
    }
}