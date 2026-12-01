// OmenKey.cs — HP 光影精灵/暗影精灵 按键映射工具
//
// 支持的 4 个物理键 -> 目标键(可在 OmenKey.ini 里改,留空表示不替换):
//   OMEN 功能键  -> Home      (BIOS WMI 事件,不走键盘通道)
//   计算器键     -> End       (VK 0xB7, 键盘钩子)
//   Insert 键    -> PageUp    (VK 0x2D, 键盘钩子)
//   PrtSc 键     -> PageDown  (VK 0x2C, 键盘钩子)
//
// 首次运行会自动完成安装(需要管理员权限):
//   1. 自我复制到 %ProgramFiles%\OmenKey\OmenKey.exe
//   2. 注册计划任务「OmenKey」,登录时以最高权限启动(不弹 UAC)
//   3. 从安装目录重新启动自己,之后一直常驻后台
//
// 用法:
//   OmenKey.exe             启动(首次运行会自动安装并开机自启)
//   OmenKey.exe stop        停止
//   OmenKey.exe uninstall   取消开机自启
//
// 编译(.NET Framework 4.x 自带编译器,无需安装任何东西):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:exe /r:System.Management.dll /out:OmenKey.exe OmenKey.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

static class OmenKey
{
    // ---------- Win32 ----------
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    const uint KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002;
    const uint INPUT_KEYBOARD = 1;
    const int SW_HIDE = 0;
    const uint WM_CLOSE_MSG = 0x0010;
    const uint QS_ALLINPUT = 0x04FF;
    const uint PM_REMOVE = 0x0001;

    // 物理键
    const uint VK_CALC = 0xB7;      // 计算器键
    const uint VK_INSERT = 0x2D;
    const uint VK_PRTSC = 0x2C;
    const uint VK_LWIN = 0x5B;
    const uint VK_LSHIFT = 0xA0;
    const uint VK_F23 = 0x86;
    const uint LLKHF_INJECTED = 0x10;

    // OMEN 键的 BIOS 事件码(本机实测值;其它机型可能不同)
    const string OMEN_EVENT_DATA = "8613";
    const string OMEN_EVENT_ID = "29";

    const string APP_NAME = "OmenKey";
    const string INI_NAME = "OmenKey.ini";
    const string TASK_NAME = "OmenKey";
    const string STOP_EVENT_NAME = @"Local\OmenKeyStopEvent";
    const string MUTEX_NAME = @"Local\OmenKeyInstance";

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode; public uint scanCode; public uint flags; public uint time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
    // 联合体必须包含最大的成员(MOUSEINPUT),否则 x64 下 INPUT 会算成 32 字节(正确是 40),
    // SendInput 会因 cbSize 错误直接返回 0、一个键都发不出去。
    [StructLayout(LayoutKind.Explicit)]
    struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public INPUTUNION u; }

    delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr GetModuleHandle(string lpModuleName);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint uCode, uint uMapType);
    [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjects(uint nCount, IntPtr[] pHandles, bool fWaitAll, uint dwMilliseconds, uint dwWakeMask);
    [DllImport("user32.dll")] static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    // ---------- 状态 ----------
    static LowLevelKeyboardProc hookProc;
    static IntPtr hookId = IntPtr.Zero;
    static EventWaitHandle stopEvent;
    static ManagementEventWatcher wmiWatcher;
    static Mutex singleInstance;

    // 映射目标,0 表示不替换(保留原键功能)
    static uint omenTarget = 0x24;      // Home
    static uint calcTarget = 0x23;      // End
    static uint insertTarget = 0x21;    // PageUp
    static uint prtscTarget = 0x22;     // PageDown
    static uint copilotTarget = 0;      // 默认不替换,可在 ini 中配置如 RCtrl

    static DateTime lastOmenTrigger = DateTime.MinValue;
    static bool lwinDown = false, lshiftDown = false;
    static bool copilotHeld = false, swallowLShiftUp = false, swallowLWinUp = false;

    static readonly Dictionary<string, uint> VkByName = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
    {
        {"HOME",0x24},{"END",0x23},{"PAGEUP",0x21},{"PGUP",0x21},{"PAGEDOWN",0x22},{"PGDN",0x22},
        {"INSERT",0x2D},{"INS",0x2D},{"DELETE",0x2E},{"DEL",0x2E},{"ESC",0x1B},{"ESCAPE",0x1B},
        {"PRINTSCREEN",0x2C},{"PRTSC",0x2C},{"PAUSE",0x13},
        {"UP",0x26},{"DOWN",0x28},{"LEFT",0x25},{"RIGHT",0x27},{"APPS",0x5D},
        {"SPACE",0x20},{"ENTER",0x0D},{"TAB",0x09},{"BACKSPACE",0x08},
        {"CTRL",0xA2},{"LCTRL",0xA2},{"RCTRL",0xA3},{"ALT",0xA4},{"LALT",0xA4},{"RALT",0xA5},
        {"SHIFT",0xA0},{"LSHIFT",0xA0},{"RSHIFT",0xA1},
        {"F1",0x70},{"F2",0x71},{"F3",0x72},{"F4",0x73},{"F5",0x74},{"F6",0x75},{"F7",0x76},{"F8",0x77},
        {"F9",0x78},{"F10",0x79},{"F11",0x7A},{"F12",0x7B},{"F13",0x7C},{"F14",0x7D},{"F15",0x7E},
        {"F16",0x7F},{"F17",0x80},{"F18",0x81},{"F19",0x82},{"F20",0x83},{"F21",0x84},{"F22",0x85},{"F23",0x86},{"F24",0x87},
    };
    static readonly HashSet<uint> ExtendedKeys = new HashSet<uint>
    { 0x21,0x22,0x23,0x24,0x25,0x26,0x27,0x28,0x2D,0x2E,0x5B,0x5C,0x5D,0xA3,0xA5 };

    // ---------- 入口 ----------
    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";

        // WMI 订阅、写 Program Files、建计划任务都需要管理员权限,统一先提权
        if (!IsAdmin())
        {
            RelaunchElevated(args);
            return 0;
        }

        if (mode == "uninstall")
        {
            int rc = RunHidden("schtasks.exe", "/delete /tn \"" + TASK_NAME + "\" /f");
            try
            {
                using (EventWaitHandle ev = EventWaitHandle.OpenExisting(STOP_EVENT_NAME)) ev.Set();
            }
            catch { }
            Console.WriteLine(rc == 0
                ? "已取消开机自启。安装目录可手动删除:" + InstallDir
                : "未找到开机自启项。");
            return 0;
        }

        if (mode == "stop")
        {
            try
            {
                using (EventWaitHandle ev = EventWaitHandle.OpenExisting(STOP_EVENT_NAME))
                {
                    ev.Set();
                    Console.WriteLine("已停止 OmenKey。");
                }
            }
            catch { Console.WriteLine("OmenKey 未在运行。"); }
            return 0;
        }

        // 首次运行(或从别的目录启动)时自动安装到 Program Files 并注册开机自启,
        // 随后由安装目录里的副本接管,当前进程退出。
        if (EnsureInstalled()) return 0;

        LoadConfig();

        bool createdNew;
        singleInstance = new Mutex(true, MUTEX_NAME, out createdNew);
        if (!createdNew) return 0;   // 已在运行,静默退出

        stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, STOP_EVENT_NAME);

        hookProc = HookCallback;
        using (Process cur = Process.GetCurrentProcess())
        using (ProcessModule mod = cur.MainModule)
            hookId = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(mod.ModuleName), 0);

        if (omenTarget != 0) StartWmiWatcher();

        ShowWindow(GetConsoleWindow(), SW_HIDE);

        // 消息循环(低级键盘钩子依赖消息泵)
        IntPtr[] handles = new IntPtr[] { stopEvent.SafeWaitHandle.DangerousGetHandle() };
        while (true)
        {
            uint r = MsgWaitForMultipleObjects(1, handles, false, 0xFFFFFFFF, QS_ALLINPUT);
            if (r == 0) break;
            MSG msg;
            while (PeekMessage(out msg, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                if (msg.message == 0x0012) goto exitLoop;
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
    exitLoop:
        try { if (wmiWatcher != null) { wmiWatcher.Stop(); wmiWatcher.Dispose(); } } catch { }
        if (hookId != IntPtr.Zero) UnhookWindowsHookEx(hookId);
        return 0;
    }

    // ---------- 自动安装 + 开机自启 ----------
    static string InstallDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), APP_NAME); }
    }

    // 返回 true 表示已完成安装并从安装目录重启,当前进程应直接退出
    static bool EnsureInstalled()
    {
        try
        {
            string cur = Process.GetCurrentProcess().MainModule.FileName;
            string target = Path.Combine(InstallDir, APP_NAME + ".exe");

            if (cur.Equals(target, StringComparison.OrdinalIgnoreCase))
            {
                EnsureLogonTask(target);
                return false;   // 已经在安装目录里运行
            }

            Directory.CreateDirectory(InstallDir);

            try { File.Copy(cur, target, true); }
            catch (IOException) { }   // 目标正被旧实例占用 -> 沿用已有的副本

            string srcIni = Path.Combine(Path.GetDirectoryName(cur), INI_NAME);
            string dstIni = Path.Combine(InstallDir, INI_NAME);
            try { if (File.Exists(srcIni) && !File.Exists(dstIni)) File.Copy(srcIni, dstIni, false); }
            catch { }

            // 顺手把停止脚本带过去,方便以后从安装目录操作
            string srcStop = Path.Combine(Path.GetDirectoryName(cur), "stop.bat");
            try
            {
                if (File.Exists(srcStop) && !File.Exists(Path.Combine(InstallDir, "stop.bat")))
                    File.Copy(srcStop, Path.Combine(InstallDir, "stop.bat"), false);
            }
            catch { }

            EnsureLogonTask(target);

            if (File.Exists(target))
            {
                ProcessStartInfo psi = new ProcessStartInfo(target);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(psi);
                return true;
            }
            return false;
        }
        catch
        {
            return false;   // 安装失败(无权限等)就按便携模式继续跑,不阻塞使用
        }
    }

    // 注册「登录时以最高权限启动」的计划任务;已存在则跳过
    static void EnsureLogonTask(string exePath)
    {
        try
        {
            if (RunHidden("schtasks.exe", "/query /tn \"" + TASK_NAME + "\"") == 0) return;

            string args = "/create /tn \"" + TASK_NAME + "\""
                        + " /tr \"\\\"" + exePath + "\\\"\""
                        + " /sc onlogon /rl highest /f";
            RunHidden("schtasks.exe", args);
        }
        catch { }
    }

    static int RunHidden(string file, string args)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            using (Process p = Process.Start(psi))
            {
                if (!p.WaitForExit(8000)) return -1;
                return p.ExitCode;
            }
        }
        catch { return -1; }
    }

    // ---------- WMI: OMEN 键 ----------
    static void StartWmiWatcher()
    {
        try
        {
            ManagementScope scope = new ManagementScope(@"root\wmi");
            scope.Connect();

            // hpqBEvnt 是 BIOS 提供的外生事件,WQL 不支持对它 WHERE 过滤(加了会一条都收不到),
            // 所以订阅全量,再在代码里比对 eventId / eventData。
            wmiWatcher = new ManagementEventWatcher(scope, new WqlEventQuery("SELECT * FROM hpqBEvnt"));
            wmiWatcher.EventArrived += OnBiosEvent;
            wmiWatcher.Start();
        }
        catch (Exception ex)
        {
            MessageBox(IntPtr.Zero,
                "无法订阅 HP BIOS 事件,OMEN 键映射不可用(其余按键不受影响)。\r\n\r\n" + ex.Message,
                APP_NAME, 0x00000030 /* MB_ICONWARNING */);
        }
    }

    static void OnBiosEvent(object sender, EventArrivedEventArgs e)
    {
        ManagementBaseObject ev = e.NewEvent;
        if (!NumEquals(GetProp(ev, "eventId"), OMEN_EVENT_ID)) return;
        if (!NumEquals(GetProp(ev, "eventData"), OMEN_EVENT_DATA)) return;

        if ((DateTime.Now - lastOmenTrigger).TotalMilliseconds < 300) return;   // 同一次按下会来多条
        lastOmenTrigger = DateTime.Now;

        SendKey(omenTarget);
        CloseOmenHub();
    }

    static bool NumEquals(object actual, string expected)
    {
        if (actual == null) return false;
        string a = actual.ToString().Trim();
        if (a.Equals(expected, StringComparison.OrdinalIgnoreCase)) return true;
        long x, y;
        if (long.TryParse(a, out x) && long.TryParse(expected, out y)) return x == y;
        return false;
    }

    static object GetProp(ManagementBaseObject obj, string name)
    {
        try
        {
            PropertyData p = obj.Properties[name];
            return p != null ? p.Value : null;
        }
        catch { return null; }
    }

    // ---------- 键盘钩子: 计算器键 / Insert / PrtSc / Copilot ----------
    static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
            if ((k.flags & LLKHF_INJECTED) != 0)
                return CallNextHookEx(hookId, nCode, wParam, lParam);

            int wm = wParam.ToInt32();
            bool down = (wm == WM_KEYDOWN || wm == WM_SYSKEYDOWN);

            if (copilotTarget != 0)
            {
                if (k.vkCode == VK_LWIN)
                {
                    if (down)
                    {
                        lwinDown = true;
                        if (copilotHeld) return (IntPtr)1;
                    }
                    else
                    {
                        lwinDown = false;
                        if (swallowLWinUp) { swallowLWinUp = false; return (IntPtr)1; }
                    }
                }
                else if (k.vkCode == VK_LSHIFT)
                {
                    if (down)
                    {
                        lshiftDown = true;
                        if (copilotHeld) return (IntPtr)1;
                    }
                    else
                    {
                        lshiftDown = false;
                        if (swallowLShiftUp) { swallowLShiftUp = false; return (IntPtr)1; }
                    }
                }
                else if (k.vkCode == VK_F23)
                {
                    if (down && (copilotHeld || (lwinDown && lshiftDown)))
                    {
                        if (!copilotHeld)
                        {
                            copilotHeld = true;
                            swallowLWinUp = true;
                            swallowLShiftUp = true;
                            // 先发掩码键 0xE8 防止释放 LWin 时弹出开始菜单,再释放 LWin/LShift 并按下目标键
                            SendKey(0xE8);
                            SendKeyState(VK_LWIN, false);
                            SendKeyState(VK_LSHIFT, false);
                            SendKeyState(copilotTarget, true);
                        }
                        return (IntPtr)1;
                    }
                    else if (!down && copilotHeld)
                    {
                        copilotHeld = false;
                        SendKeyState(copilotTarget, false);
                        return (IntPtr)1;
                    }
                }
            }

            uint target = 0;
            if (k.vkCode == VK_CALC) target = calcTarget;
            else if (k.vkCode == VK_INSERT) target = insertTarget;
            else if (k.vkCode == VK_PRTSC) target = prtscTarget;

            if (target != 0)   // target==0 表示不替换,原样放行
            {
                if (down) SendKey(target);
                return (IntPtr)1;   // 连 keyup 一起吞掉,避免目标键状态残留
            }
        }
        return CallNextHookEx(hookId, nCode, wParam, lParam);
    }

    // ---------- 抑制 OMEN Gaming Hub 弹窗 ----------
    static void CloseOmenHub()
    {
        foreach (IntPtr w in FindOmenHubWindows())
            PostMessage(w, WM_CLOSE_MSG, IntPtr.Zero, IntPtr.Zero);
        try
        {
            foreach (Process p in Process.GetProcessesByName("OmenGamingHub"))
            {
                try { p.Kill(); } catch { }
            }
        }
        catch { }
    }

    static List<IntPtr> FindOmenHubWindows()
    {
        List<IntPtr> found = new List<IntPtr>();
        EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
        {
            if (!IsWindowVisible(hWnd)) return true;
            StringBuilder sb = new StringBuilder(256);
            GetWindowText(hWnd, sb, sb.Capacity);
            if (sb.ToString().IndexOf("OMEN Gaming Hub", StringComparison.OrdinalIgnoreCase) >= 0)
                found.Add(hWnd);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // ---------- 发送按键 ----------
    static void SendKey(uint vk)
    {
        uint flags = ExtendedKeys.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0;
        ushort scan = (ushort)MapVirtualKey(vk, 0);
        INPUT[] inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki.wVk = (ushort)vk;
        inputs[0].u.ki.wScan = scan;
        inputs[0].u.ki.dwFlags = flags;
        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].u.ki.wVk = (ushort)vk;
        inputs[1].u.ki.wScan = scan;
        inputs[1].u.ki.dwFlags = flags | KEYEVENTF_KEYUP;

        if (SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT))) != 2)
        {
            keybd_event((byte)vk, (byte)scan, flags, UIntPtr.Zero);
            keybd_event((byte)vk, (byte)scan, flags | KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
    }

    static void SendKeyState(uint vk, bool down)
    {
        uint flags = (ExtendedKeys.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0) | (down ? 0 : KEYEVENTF_KEYUP);
        ushort scan = (ushort)MapVirtualKey(vk, 0);
        INPUT[] inputs = new INPUT[1];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki.wVk = (ushort)vk;
        inputs[0].u.ki.wScan = scan;
        inputs[0].u.ki.dwFlags = flags;

        if (SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT))) != 1)
            keybd_event((byte)vk, (byte)scan, flags, UIntPtr.Zero);
    }

    // ---------- 配置 ----------
    static void LoadConfig()
    {
        try
        {
            string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, INI_NAME);
            if (!File.Exists(ini)) return;   // 没有配置文件也能运行,用默认映射

            foreach (string raw in File.ReadAllLines(ini, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";") || line.StartsWith("[")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();

                uint vk;
                if (!TryParseTarget(val, out vk)) continue;   // 键名打错 -> 保持默认
                if (key.Equals("Omen", StringComparison.OrdinalIgnoreCase)) omenTarget = vk;
                else if (key.Equals("Calc", StringComparison.OrdinalIgnoreCase)) calcTarget = vk;
                else if (key.Equals("Insert", StringComparison.OrdinalIgnoreCase)) insertTarget = vk;
                else if (key.Equals("PrtSc", StringComparison.OrdinalIgnoreCase)) prtscTarget = vk;
                else if (key.Equals("Copilot", StringComparison.OrdinalIgnoreCase)) copilotTarget = vk;
            }
        }
        catch { }   // 配置读不出来就按默认跑
    }

    // 空值 / none / off / 0 -> 不替换(vk=0); 无法识别的键名返回 false,调用方保持默认
    static bool TryParseTarget(string val, out uint vk)
    {
        vk = 0;
        if (val.Length == 0) return true;
        if (val.Equals("none", StringComparison.OrdinalIgnoreCase)
            || val.Equals("off", StringComparison.OrdinalIgnoreCase)
            || val == "0") return true;

        return VkByName.TryGetValue(val, out vk);
    }

    // ---------- 提权 ----------
    static bool IsAdmin()
    {
        try
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    static void RelaunchElevated(string[] args)
    {
        try
        {
            StringBuilder sb = new StringBuilder();
            foreach (string a in args) sb.Append('"').Append(a).Append("\" ");
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = Process.GetCurrentProcess().MainModule.FileName;
            psi.Arguments = sb.ToString().Trim();
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            Console.WriteLine("提权被取消或失败: " + ex.Message);
            Console.WriteLine("请右键以管理员身份运行。按任意键退出...");
            try { Console.ReadKey(true); } catch { }
        }
    }
}
