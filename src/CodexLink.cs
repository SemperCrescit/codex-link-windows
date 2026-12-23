using System;
using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Net.Sockets;
using System.Linq;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using CT = System.Threading.CancellationToken;
using CTS = System.Threading.CancellationTokenSource;

class Link : Form
{
    static string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
    static ProcessStartInfo Info(string f, string args, int port)
    {
        var s = new ProcessStartInfo(f, args)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(f)
        };
        if (port != 0)
        {
            string url = "http://127.0.0.1:" + port;
            s.EnvironmentVariables["HTTP_PROXY"] = s.EnvironmentVariables["HTTPS_PROXY"] = url;
            s.EnvironmentVariables["NO_PROXY"] = "localhost,127.0.0.1,::1," + Environment.GetEnvironmentVariable("NO_PROXY");
        }

        return s;
    }

    static string Run(string f, string args, int port, CT ct = default(CT))
    {
        ct.ThrowIfCancellationRequested();
        var s = Info(f, args, port);
        s.CreateNoWindow = true;
        s.RedirectStandardOutput = true;
        s.RedirectStandardError = true;
        using (var p = Process.Start(s))
        using (ct.Register(() =>
        {
            try
            {
                if (!p.HasExited)
                    p.Kill();
            }
            catch
            {
            }
        }))
        {
            var read = p.StandardOutput.ReadToEndAsync();
            var err = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(30000))
            {
                p.Kill();
                throw new Exception("检测超时，请检查节点后重试。");
            }

            ct.ThrowIfCancellationRequested();
            return read.Result;
        }
    }

    static string Cli()
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(d => Path.Combine(d, "codex.exe")).Where(f => f.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) && File.Exists(f));
        return paths.FirstOrDefault() ?? Directory.GetFiles(root, "codex.exe", SearchOption.AllDirectories).OrderByDescending(f => File.GetLastWriteTimeUtc(f)).First();
    }

    static string Check(int port, CT ct = default(CT))
    {
        ct.ThrowIfCancellationRequested();
        if (port != 0)
            using (var c = new TcpClient())
            using (ct.Register(c.Close))
            {
                if (!c.ConnectAsync("127.0.0.1", port).Wait(1800))
                    return "端口无响应";
                byte[] b = System.Text.Encoding.ASCII.GetBytes("CONNECT chatgpt.com:443 HTTP/1.1\r\nHost: chatgpt.com:443\r\n\r\n");
                var stream = c.GetStream();
                stream.ReadTimeout = 8000;
                stream.Write(b, 0, b.Length);
                string line = new StreamReader(stream).ReadLine();
                if (line == null || line.Split(' ').ElementAtOrDefault(1) != "200")
                    return "代理隧道失败";
            }

        var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Run(Cli(), "doctor --network-only --json", port, ct));
        var checks = (Dictionary<string, object>)data["checks"];
        return string.Join("    ", new[] { "provider", "websocket" }.Select(k =>
        {
            var r = (Dictionary<string, object>)checks["network." + k + "_reachability"];
            return (k == "provider" ? "HTTP " : "WebSocket ") + ((string)r["status"] == "ok" ? "通过" : "未通过");
        }));
    }

    const string key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    static string home = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    static string cfg = Path.Combine(home, "config.toml"), state = Path.Combine(home, "codexlink-v3.undo");
    static bool test = false;
    static int fake = 0;
    static int EnabledProxy()
    {
        if (test)
            return fake;
        using (var k = Registry.CurrentUser.OpenSubKey(key))
            return (int)k.GetValue("ProxyEnable", 0);
    }

    static string Address()
    {
        if (test)
            return "127.0.0.1:7897";
        using (var k = Registry.CurrentUser.OpenSubKey(key))
            return (string)k.GetValue("ProxyServer", "");
    }

    [DllImport("wininet.dll", SetLastError = true)]
    static extern bool InternetSetOption(IntPtr h, int option, IntPtr p, int size);
    static void Switch(int value)
    {
        if (test)
        {
            fake = value;
            return;
        }

        using (var k = Registry.CurrentUser.OpenSubKey(key, true))
            k.SetValue("ProxyEnable", value, RegistryValueKind.DWord);
        if (!InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0) || !InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0) || EnabledProxy() != value)
            throw new Exception("系统代理刷新失败，请重试恢复。");
    }

    static readonly Regex flag = new Regex(@"(?m)^[ \t]*respect_system_proxy[ \t]*=[ \t]*(true|false)[ \t]*(?:#[^\r\n]*)?\r?$");
    static readonly Regex section = new Regex(@"(?m)^[ \t]*\[features\][ \t]*(?:#[^\r\n]*)?\r?$");
    static readonly Regex added = new Regex(@"(?m)^respect_system_proxy = true # CodexLink3\r?\n?");
    static string Read()
    {
        var b = File.ReadAllBytes(cfg);
        return new System.Text.UTF8Encoding(false, true).GetString(b);
    }

    static void Write(string before, string after)
    {
        if (before == after)
            return;
        string tmp = cfg + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, after, new System.Text.UTF8Encoding(false));
            if (Read() != before)
                throw new Exception("配置刚被其他程序修改，请重试。");
            File.Replace(tmp, cfg, null);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    static string ReplaceBool(string s, Match m, string v)
    {
        var g = m.Groups[1];
        return s.Remove(g.Index, g.Length).Insert(g.Index, v);
    }

    static void ValidateFlag()
    {
        if (!Regex.IsMatch(Run(Cli(), "features list", 0), @"(?m)^respect_system_proxy\s+[^\r\n]*\btrue\s*$"))
            throw new Exception("Codex 未识别代理开关。");
    }

    static void Apply(string expected = null)
    {
        if (File.Exists(state))
            throw new Exception("已保存原状态，请先恢复再设置。");
        string addr = Address();
        if (expected != null && expected != addr) throw new Exception("代理地址已变化，请重新检测。");
        if (!Regex.IsMatch(addr, @"^127\.0\.0\.1:[1-9]\d{0,4}$"))
            throw new Exception("请先在 Clash 中配置本地系统代理地址。");
        int port = int.Parse(addr.Split(':')[1]);
        if (!test && Check(port) != "HTTP 通过    WebSocket 通过")
            throw new Exception("设置尚未保存，请检查代理软件和节点后重新设置。");
        string s = Read(), t = s, n = s.Contains("\r\n") ? "\r\n" : "\n";
        Match m = flag.Match(s), h = section.Match(s);
        string mode;
        if (flag.Matches(s).Count > 1 || added.IsMatch(s))
            throw new Exception("发现重复或旧设置，已停止。");
        if (m.Success)
        {
            if (!h.Success || m.Index < h.Index || Regex.IsMatch(s.Substring(h.Index + h.Length, m.Index - h.Index - h.Length), @"(?m)^\s*\["))
                throw new Exception("代理开关位置不明确，已停止。");
            mode = m.Groups[1].Value;
            t = ReplaceBool(s, m, "true");
        }
        else
        {
            string line = "respect_system_proxy = true # CodexLink3";
            if (h.Success)
            {
                mode = "line";
                t = s.Insert(h.Index + h.Length - (h.Value.EndsWith("\r") ? 1 : 0), n + line);
            }
            else
            {
                mode = "section";
                t = s + n + "[features] # CodexLink3" + n + line + n;
            }
        }

        int prev = EnabledProxy();
        if (Address() != addr)
            throw new Exception("代理地址已变更，请重试。");
        using (var w = new StreamWriter(new FileStream(state, FileMode.CreateNew, FileAccess.Write)))
            w.Write(prev + "|" + mode + "|" + addr);
        try
        {
            Write(s, t);
            ValidateFlag();
            if (prev == 0)
                Switch(1);
        }
        catch (Exception e)
        {
            try
            {
                Restore();
            }
            catch
            {
                throw new Exception("未能完成设置，请点击恢复原状。");
            }

            throw new Exception("已回退。" + e.Message);
        }
    }

    static void Restore()
    {
        var a = File.ReadAllText(state).Split('|');
        if (a.Length != 3 || !Regex.IsMatch(a[0], "^[01]$") || !Regex.IsMatch(a[1], "^(true|false|section|line)$"))
            throw new Exception("恢复记录无效。");
        if (a[0] == "0" && EnabledProxy() == 1 && Address() == a[2])
            Switch(0);
        string s = Read(), t = s;
        Match m = flag.Match(s);
        if (a[1] == "false" && m.Success)
            t = ReplaceBool(s, m, "false");
        if (a[1] == "line" || a[1] == "section")
        {
            if (added.IsMatch(s))
            {
                if (a[1] == "line")
                    t = Regex.Replace(s, @"\r?\nrespect_system_proxy = true # CodexLink3(?=\r?\n|$)", "");
                else
                    t = added.Replace(s, "");
                t = Regex.Replace(t, @"\r?\n\[features\] # CodexLink3\r?\n?\z", "");
            }
            else if (m.Success && m.Groups[1].Value == "true")
                throw new Exception("开关已被外部编辑，请检查 config.toml。");
        }

        if ((a[1] == "line" || a[1] == "section") && added.IsMatch(t))
            throw new Exception("配置已变化，未删除恢复记录。");
        Write(s, t);
        File.Delete(state);
    }

    Button diagnose = new Button();
    TextBox report = new TextBox();
    static string TryCheck(int port, CT ct)
    {
        try
        {
            return Check(port, ct);
        }
        catch (Exception e)
        {
            return "检测失败：" + e.GetBaseException().Message;
        }
    }

    static string Flag(CT ct)
    {
        try
        {
            var m = Regex.Match(Run(Cli(), "features list", 0, ct), @"(?m)^respect_system_proxy[ \t]+.*?\b(true|false)\s*$");
            return !m.Success ? "未知" : m.Groups[1].Value == "true" ? "开" : "关";
        }
        catch
        {
            return "读取失败";
        }
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetBestInterface(uint dest, out uint index);
    static string Route()
    {
        try {
            uint idx;
            if (GetBestInterface(0x01010101, out idx) == 0)
                foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    if (nic.Supports(System.Net.NetworkInformation.NetworkInterfaceComponent.IPv4)
                        && nic.GetIPProperties().GetIPv4Properties().Index == idx)
                        return nic.Name + (Regex.IsMatch(nic.Description + " " + nic.Name, @"(?i)tunnel|wintun|tun\b|clash|meta\b|mihomo") ? "（疑似 TUN）" : "");
        } catch { }
        return "未知";
    }

    class Result
    {
        public string address;
        public int current, proxy;
        public bool eligible { get { return current < 3 && proxy == 3 && address != null && !File.Exists(state); } }
        public override string ToString()
        {
            string summary = "当前连接 " + current + "/3" + (address == null ? "" : "    本机代理 " + proxy + "/3") + "\r\n";
            if (current == 3) return summary + "握手正常，未修改设置。若仍重连，请在故障时重测，并核对节点日志。";
            if (address == null) return summary + "未识别本机代理，请检查 Windows 保存的 HTTP 或混合端口地址。";
            if (proxy < 3) return summary + "备用连接也不稳定，未改设置。请检查分流、端口和节点的 WebSocket 支持。";
            if (!eligible) return summary + "已有修复记录。请先重启应用，仍重连可恢复原状后再检测。";
            return summary + "当前连接异常，本机代理可用。可选择「检测并修复重连」。";
        }
    }

    static async Task<Result> Diagnose(Action<string> show, CT ct = default(CT))
    {
        string addr = Address();
        int port = 0;
        bool local = Regex.IsMatch(addr, @"^127\.0\.0\.1:[1-9]\d{0,4}$") && int.TryParse(addr.Split(':')[1], out port) && port <= 65535;
        string flag = await Task.Run(() => Flag(ct));
        ct.ThrowIfCancellationRequested();
        string log = "IPv4 选路参考（1.1.1.1）  " + Route() + "\r\n系统代理：" + (EnabledProxy() == 1 ? "开" : "关") + "    Codex 跟随系统代理：" + flag + "\r\n" + (local ? "本机代理：" + addr : "未识别本机代理，仅检测当前配置") + "\r\n";
        int current = 0, explicitOk = 0;
        for (int i = 1; i <= 3; i++)
        {
            show(log + "第 " + i + " 轮检测中…");
            var x = Task.Run(() => TryCheck(0, ct));
            var y = Task.Run(() => local ? TryCheck(port, ct) : "跳过");
            string a = await x, b = await y;
            ct.ThrowIfCancellationRequested();
            if (a == "HTTP 通过    WebSocket 通过")
                current++;
            if (b == "HTTP 通过    WebSocket 通过")
                explicitOk++;
            log += i + "   当前配置   " + a + "\r\n     指定代理   " + b + "\r\n";
            if (i < 3)
            {
                show(log);
                await Task.Delay(1800, ct);
            }
        }

        show(log);
        return new Result { current=current, proxy=explicitOk, address=local ? addr : null };
    }

    static async Task<bool> Repair(string addr, Func<Task<bool>> verify)
    {
        await Task.Run(() => Apply(addr));
        bool ok = false;
        try { ok = await verify(); return ok; }
        finally { if (!ok) Restore(); }
    }

    CTS cancel;
    bool closing, writing;
    async void Inspect(bool repair = true)
    {
        if (cancel != null)
        {
            diagnose.Enabled = false;
            status.Text = "正在停止…";
            cancel.Cancel();
            return;
        }

        cancel = new CTS();
        apply.Enabled = undo.Enabled = false;
        diagnose.Text = "停止检测";
        diagnose.Enabled = true;
        status.Text = "正在比较当前连接和本机代理，检测期间不修改设置。";
        report.Clear();
        try
        {
            var result = await Diagnose(s => report.Text = s, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            status.Text = result.ToString();
            if (!repair || !result.eligible) return;
            if (MessageBox.Show(this, "当前连接仅通过 " + result.current + "/3，本机代理 " + result.address +
                " 通过 3/3。\n\n将开启 Windows 系统代理并让 Codex 跟随，其他应用也可能受影响。复测失败会尝试自动恢复。\n\n确认代理可信并修复？",
                "修复五次重连", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            { status.Text = "已取消修复，设置未变。"; return; }
            writing = true;
            diagnose.Enabled = false;
            diagnose.Text = "修复中…";
            status.Text = "正在备份设置、应用代理并复测，请稍候。";
            string before = report.Text + "\r\n修复后复测\r\n";
            bool ok = await Repair(result.address, async () => {
                var retest = await Diagnose(s => { report.Text = before + s; report.SelectionStart = report.TextLength; report.ScrollToCaret(); });
                return retest.current == 3 && Address() == result.address && EnabledProxy() == 1;
            });
            status.Text = ok ? "修复后握手通过 3/3。请从托盘完全退出 ChatGPT / Codex，重开并重试原任务。" :
                "复测未满足条件，已执行恢复。请检查节点和分流后再试。";
        }
        catch (OperationCanceledException)
        {
            status.Text = "已停止检测，设置未改变。";
            report.Text = Regex.Replace(report.Text, @"第 \d+ 轮检测中…$", "") + "检测已停止。";
        }
        catch (Exception e)
        {
            status.Text = e.GetBaseException().Message;
        }
        finally
        {
            writing = false; cancel.Dispose();
            cancel = null;
            diagnose.Text = "检测并修复重连";
            Sync();
            if (closing)
                BeginInvoke(new Action(Close));
        }
    }

    Label status = new Label();
    Button apply = new Button(), undo = new Button();
    readonly Label desc = new Label();
    void Sync()
    {

        diagnose.Enabled = true;
        apply.Enabled = true;
        undo.Enabled = File.Exists(state);
    }

    async void UndoRepair()
    {
        writing = true;
        diagnose.Enabled = apply.Enabled = undo.Enabled = false;
        status.Text = "正在恢复…";
        try {
            await Task.Run(() => Restore());
            status.Text = "已恢复，请重启 ChatGPT / Codex。";
            report.Clear();
        }
        catch (Exception e) { status.Text = e.GetBaseException().Message; }
        finally { writing = false; Sync(); }
    }

    Link()
    {
        Text = "CodexLink 4.1   /   重连修复";
        Font = new Font("Microsoft YaHei UI", 10);
        ForeColor = Color.FromArgb(25,48,68);
        BackColor = Color.White;
        AutoScroll = true;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        ClientSize = new Size(670, 630);
        var title = new Label { Text = "ChatGPT / Codex   五次重连修复", Font = new Font(Font.FontFamily, 16, FontStyle.Bold) };
        title.SetBounds(24,17,610,40);
        desc.SetBounds(26,65,618,105);
        desc.Text = "代理可以正常上网，但发消息时反复出现 Reconnecting 1/5 到 5/5？\n\n保持代理软件运行，点击下方按钮。助手会比较两组连接，异常时尝试修复。\n修复后自动复测，未通过则尝试恢复原设置。";
        diagnose.SetBounds(26,177,194,44);
        apply.SetBounds(236,177,198,44);
        undo.SetBounds(450,177,194,44);
        diagnose.Text = "检测并修复重连";
        apply.Text = "仅检测";
        undo.Text = "恢复原状";
        foreach (var btn in new [] { diagnose, apply, undo }) btn.FlatStyle = FlatStyle.Flat;
        diagnose.BackColor = Color.Teal;
        diagnose.ForeColor = Color.White;
        status.SetBounds(26,237,618,76);
        status.BackColor = Color.FromArgb(229,246,244);
        status.Padding = new Padding(10,4,8,4);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Text = "系统代理" + (EnabledProxy()==1 ? "已开启" : "已关闭") + "    ·    IPv4 选路参考   " + Route() + "\r\n" +
            (File.Exists(state) ? "已有恢复记录。可先检测，或恢复之前的设置。" : "先检测，发现可修复的异常后再确认修改。");
        apply.Click += delegate { Inspect(false); }; undo.Click += delegate { UndoRepair(); };
        diagnose.Click += delegate
        {
            Inspect();
        };
        report.SetBounds(26, 329, 618, 276);
        report.Multiline = true;
        report.ReadOnly = true;
        report.BackColor = Color.WhiteSmoke;
        report.ScrollBars = ScrollBars.Vertical;
        report.Text = "点击「检测并修复重连」比较当前配置与指定代理。\r\n共检测三轮 HTTP 和 WebSocket 握手。\r\n握手通过不代表长连接稳定。IPv4 选路仅供参考。";
        Controls.AddRange(new Control[] { title, desc, apply, undo, status, diagnose, report });
        Sync();
        FormClosing += delegate (object sender, FormClosingEventArgs e)
        {
            e.Cancel = writing || cancel != null; if (writing) return;
            if (cancel != null)
            {
                closing = true;
                cancel.Cancel();
            }
        };
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--canceltest"))
        {
            using (var src = new CTS())
            {
                try
                {
                    Diagnose(s =>
                    {
                        if (s.Contains("第 1 轮"))
                            src.CancelAfter(100);
                    }, src.Token).GetAwaiter().GetResult();
                    Console.WriteLine("FAIL");
                }
                catch (OperationCanceledException)
                {
                    Console.WriteLine("CANCEL PASS");
                }
            }

            return;
        }

        if (args.Contains("--check"))
        {
            Console.WriteLine(Diagnose(s =>
            {
                if (s.Contains("3   "))
                    Console.WriteLine(s);
            }).GetAwaiter().GetResult());
            return;
        }

        if (args.Contains("--selftest"))
        {
            try
            {
                test = true;
                home = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).FullName;
                Environment.SetEnvironmentVariable("CODEX_HOME", home);
                cfg = Path.Combine(home, "config.toml");
                state = cfg + ".undo";
                foreach (var s in new[]
                {
                    "model = \"test\"",
                    "[features]\r\n",
                    "[features]\nrespect_system_proxy = false # abc\n",
                    "[features]\nrespect_system_proxy=true\n"
                }

                )
                    foreach (int i in new[]
                    {
                        0,
                        1
                    }

                    )
                    {
                        fake = i;
                        File.WriteAllText(cfg, s);
                        Apply();
                        if (fake != 1)
                            throw new Exception("apply");
                        Restore();
                        Console.WriteLine(Read() == s && fake == i && !File.Exists(state) ? "PASS" : "FAIL");
                    }

                fake = 0;
                File.WriteAllText(cfg, "# test\n");
                var sample = new Result { address=Address(), current=3, proxy=3 };
                if (sample.eligible) throw new Exception("healthy");
                sample.current = 2;
                if (!sample.eligible) throw new Exception("eligible");
                sample.proxy = 1;
                if (sample.eligible) throw new Exception("unstable");
                foreach (bool pass in new [] { false, true }) {
                    bool done = Repair(Address(), () => Task.FromResult(pass)).GetAwaiter().GetResult();
                    if (done != pass || File.Exists(state) != pass || fake != (pass ? 1 : 0)) throw new Exception("repair");
                    if (pass) Restore();
                    if (Read() != "# test\n") throw new Exception("rollback");
                }
                Console.WriteLine("REPAIR PASS");
                File.WriteAllText(cfg, "# first\n");
                Apply();
                File.AppendAllText(cfg, "[other]\nvalue=7\n");
                Restore();
                Console.WriteLine(Read().Contains("value=7") && !flag.IsMatch(Read()) ? "EDIT PASS" : "EDIT FAIL");
                File.WriteAllText(cfg, "[invalid");
                try
                {
                    Apply();
                }
                catch
                {
                }

                Console.WriteLine(Read() == "[invalid" && !File.Exists(state) ? "ROLLBACK PASS" : "ROLLBACK FAIL");
            }
            catch (Exception e)
            {
                Console.WriteLine(e.ToString());
            }

            return;
        }

        bool first;
        using (var mutex = new System.Threading.Mutex(true, "Local\\CodexLink3", out first))
        {
            if (first)
            {
                Application.EnableVisualStyles();
                Application.Run(new Link());
            }
        }
    }
}








