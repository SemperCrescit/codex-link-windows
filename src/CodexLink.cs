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

    static void Apply()
    {
        if (File.Exists(state))
            throw new Exception("已保存原状态，请先恢复再设置。");
        string addr = Address();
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

    static async Task<string> Diagnose(Action<string> show, CT ct = default(CT), bool afterSetup = false)
    {
        string addr = Address();
        int port = 0;
        bool local = Regex.IsMatch(addr, @"^127\.0\.0\.1:[1-9]\d{0,4}$") && int.TryParse(addr.Split(':')[1], out port) && port <= 65535;
        string flag = await Task.Run(() => Flag(ct));
        ct.ThrowIfCancellationRequested();
        string log = "系统代理：" + (EnabledProxy() == 1 ? "开" : "关") + "    Codex 跟随系统代理：" + flag + "\r\n" + (local ? "本机代理：" + addr : "未识别本机代理，仅检测当前配置") + "\r\n";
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
        return "当前通过 " + current + "/3" + (local ? "，指定代理通过 " + explicitOk + "/3" : "，未识别本机代理") + "。\r\n" + (current == 3 && explicitOk == 3 && local ? (afterSetup ? "全部通过。请从托盘完全退出 ChatGPT / Codex，再重新打开。" : "全部通过。") : "检测未全部通过，请检查代理软件和节点后重试。");
    }

    CTS cancel;
    bool closing;
    async void Inspect(bool afterSetup = false)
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
        status.Text = afterSetup ? "设置已保存，正在自动检测…" : "正在检测，不会修改设置。";
        report.Clear();
        try
        {
            status.Text = await Diagnose(s => report.Text = s, cancel.Token, afterSetup);
        }
        catch (OperationCanceledException)
        {
            status.Text = afterSetup ? "已停止检测，设置仍保留。可点击「检测连接」重试。" : "已停止检测，设置未改变。";
            report.Text = Regex.Replace(report.Text, @"第 \d+ 轮检测中…$", "") + "检测已停止。";
        }
        catch (Exception e)
        {
            status.Text = e.GetBaseException().Message;
        }
        finally
        {
            cancel.Dispose();
            cancel = null;
            diagnose.Text = "检测连接";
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
        bool saved = File.Exists(state);
        apply.Enabled = !saved;
        undo.Enabled = saved;
    }

    async void Act(bool on)
    {
        diagnose.Enabled = apply.Enabled = undo.Enabled = false;
        report.Clear();
        status.Text = on ? "正在检测代理并保存设置…" : "正在恢复…";
        try
        {
            await Task.Run(() =>
            {
                if (on)
                    Apply();
                else
                    Restore();
            });
            if (on) { Inspect(true); return; }
            status.Text = "已恢复，请重启 ChatGPT / Codex。";
        }
        catch (Exception e)
        {
            status.Text = e.GetBaseException().Message;
        }

        Sync();
    }

    Link()
    {
        Text = "ChatGPT / Codex 连接助手 3.3";
        Font = new Font("Microsoft YaHei UI", 10);
        BackColor = Color.White;
        ForeColor = Color.FromArgb(28, 46, 62);
        AutoScroll = true;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        ClientSize = new Size(612, 680);
        var title = new Label
        {
            Text = "ChatGPT / Codex 连接助手",
            Font = new Font(Font.FontFamily, 16, FontStyle.Bold)
        };
        title.SetBounds(24, 18, 410, 40);
        var purpose = new Label {
            Text = "主要用于解决代理设置导致的发消息时反复重连（1/5 到 5/5）问题。",
            ForeColor = Color.Teal
        };
        purpose.SetBounds(26, 60, 560, 33);
        Controls.Add(purpose);
        desc.SetBounds(26, 101, 560, 155);
        desc.Text = "1. 打开代理软件并开启代理。\n\n2. 点击「一键设置」，等待自动检测。\n    全部通过后，请从托盘完全退出 ChatGPT / Codex，再重新打开。\n    如有未通过的项目，请检查代理软件和节点，再点击「检测连接」。\n\n3. 如需恢复到修改前的状态，点击「恢复原状」，再重启 ChatGPT / Codex。";
        var tip = new Label {
            Text = "本机只需设置一次，无需每次重复设置。设置完成后即可关闭助手。",
            BackColor = Color.FromArgb(230, 247, 245),
            ForeColor = Color.FromArgb(0, 91, 83),
            Font = new Font(Font.FontFamily, 10, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter
        };
        tip.SetBounds(26, 254, 560, 42);
        Controls.Add(tip);
        status.SetBounds(26, 376, 560, 56);
        status.Text = File.Exists(state) ? (EnabledProxy() == 1 ? "已有恢复记录，系统代理已开启。" : "系统代理已关闭。可先恢复再设置。") : "检测连接不会修改设置。设置或恢复后请重启 Codex。";
        apply.SetBounds(26, 309, 180, 48);
        undo.SetBounds(406, 309, 180, 48);
        apply.Text = "一键设置";
        undo.Text = "恢复原状";
        apply.FlatStyle = FlatStyle.Flat;
        apply.BackColor = Color.Teal;
        apply.ForeColor = Color.White;
        apply.Click += delegate
        {
            Act(true);
        };
        undo.Click += delegate
        {
            Act(false);
        };
        diagnose.SetBounds(216, 309, 180, 48);
        diagnose.Text = "检测连接";
        diagnose.Click += delegate
        {
            Inspect();
        };
        report.SetBounds(26, 433, 560, 220);
        report.Multiline = true;
        report.ReadOnly = true;
        report.BackColor = Color.WhiteSmoke;
        report.ScrollBars = ScrollBars.Vertical;
        report.Text = "点击「检测连接」比较当前配置与指定代理。\r\n共检测三轮 HTTP 和 WebSocket 握手。\r\n当前配置也可能已经使用代理。";
        Controls.AddRange(new Control[] { title, desc, apply, undo, status, diagnose, report });
        Sync();
        FormClosing += delegate (object sender, FormClosingEventArgs e)
        {
            e.Cancel = !apply.Enabled && !undo.Enabled;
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





