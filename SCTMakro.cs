using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace SctMakro
{
    internal static class Program
    {
        public const string APP_NAME = "SCT Makro";
        public const string APP_VERSION = "1.0.0";
        public const string APP_BUILD_ID = "20261127_sct_makro_v1";
        public const string GITHUB_REPO = "mrzaknafein/SCT-Makro";

        private static Mutex singleInstanceMutex;
        private static EventWaitHandle showWindowEvent;

        [STAThread]
        private static int Main(string[] args)
        {
            // Ensure TLS 1.2 on .NET Framework 4.x for GitHub HTTPS update checks
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
            }
            catch
            {
                // Ignore if runtime does not support TLS 1.2 flag
            }

            if (HasFlag(args, "--selftest"))
            {
                return SelfTestRunner.Run();
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool isMinimized = HasFlag(args, "--minimized");
            bool isUpdatedRelaunch = HasFlag(args, "--updated");

            CleanupStaleBackupExecutables();

            bool createdNew = false;
            string mutexName = @"Global\SCTMakro_SingleInstance_Mutex";
            string eventName = @"Global\SCTMakro_ShowWindow_Event";

            int maxAttempts = isUpdatedRelaunch ? 16 : 1;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    singleInstanceMutex = new Mutex(true, mutexName, out createdNew);
                }
                catch (UnauthorizedAccessException)
                {
                    mutexName = @"Local\SCTMakro_SingleInstance_Mutex";
                    eventName = @"Local\SCTMakro_ShowWindow_Event";
                    singleInstanceMutex = new Mutex(true, mutexName, out createdNew);
                }

                if (createdNew || attempt == maxAttempts - 1)
                {
                    break;
                }

                if (singleInstanceMutex != null)
                {
                    singleInstanceMutex.Dispose();
                    singleInstanceMutex = null;
                }
                Thread.Sleep(250);
            }

            try
            {
                showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            }
            catch (UnauthorizedAccessException)
            {
                eventName = @"Local\SCTMakro_ShowWindow_Event";
                showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            }

            if (!createdNew)
            {
                if (showWindowEvent != null)
                {
                    try
                    {
                        showWindowEvent.Set();
                    }
                    catch
                    {
                        // Best effort wake signal
                    }
                }
                return 0;
            }

            using (SctMakroApplicationContext ctx = new SctMakroApplicationContext(isMinimized, isUpdatedRelaunch, showWindowEvent))
            {
                Application.Run(ctx);
            }

            ReleaseMutexForSelfRestart();
            return 0;
        }

        public static void ReleaseMutexForSelfRestart()
        {
            if (singleInstanceMutex != null)
            {
                try { singleInstanceMutex.ReleaseMutex(); } catch { }
                try { singleInstanceMutex.Dispose(); } catch { }
                singleInstanceMutex = null;
            }

            if (showWindowEvent != null)
            {
                try { showWindowEvent.Dispose(); } catch { }
                showWindowEvent = null;
            }
        }

        public static bool IsRunningAsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null) return false;
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private static void CleanupStaleBackupExecutables()
        {
            try
            {
                string exePath = Application.ExecutablePath;
                string dir = Path.GetDirectoryName(exePath);
                string fileName = Path.GetFileName(exePath);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName)) return;

                string[] oldFiles = Directory.GetFiles(dir, fileName + ".old*");
                for (int i = 0; i < oldFiles.Length; i++)
                {
                    try { File.Delete(oldFiles[i]); } catch { }
                }
            }
            catch
            {
                // Best effort cleanup
            }
        }

        public static bool HasFlag(string[] args, string flag)
        {
            if (args == null) return false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal enum InputKind
    {
        Mouse = 0,
        Keyboard = 1
    }

    internal enum MouseButtonCode
    {
        Left = 1,
        Right = 2,
        Middle = 3,
        XButton1 = 4,
        XButton2 = 5
    }

    internal enum MacroTriggerMode
    {
        Toggle = 0,
        Hold = 1
    }

    internal enum CaptureMode
    {
        None = 0,
        Hotkey = 1,
        TargetKey = 2
    }

    internal sealed class InputBinding
    {
        public InputKind Kind;
        public int Code; // MouseButtonCode when Mouse; Win32 VK when Keyboard

        public InputBinding(InputKind kind, int code)
        {
            Kind = kind;
            Code = code;
        }

        public static InputBinding Mouse(MouseButtonCode btn)
        {
            return new InputBinding(InputKind.Mouse, (int)btn);
        }

        public static InputBinding Key(int vk)
        {
            return new InputBinding(InputKind.Keyboard, vk);
        }

        public bool Matches(InputBinding other)
        {
            if (other == null) return false;
            return Kind == other.Kind && Code == other.Code;
        }

        public string Serialize()
        {
            if (Kind == InputKind.Mouse)
            {
                switch ((MouseButtonCode)Code)
                {
                    case MouseButtonCode.Left: return "mouse:left";
                    case MouseButtonCode.Right: return "mouse:right";
                    case MouseButtonCode.Middle: return "mouse:middle";
                    case MouseButtonCode.XButton1: return "mouse:x1";
                    case MouseButtonCode.XButton2: return "mouse:x2";
                    default: return "mouse:left";
                }
            }
            return "key:" + Code.ToString(CultureInfo.InvariantCulture);
        }

        public static InputBinding Parse(string raw, InputBinding fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            string s = raw.Trim().ToLowerInvariant();
            if (s.StartsWith("mouse:"))
            {
                string part = s.Substring(6);
                if (part == "left") return Mouse(MouseButtonCode.Left);
                if (part == "right") return Mouse(MouseButtonCode.Right);
                if (part == "middle") return Mouse(MouseButtonCode.Middle);
                if (part == "x1" || part == "xbutton1") return Mouse(MouseButtonCode.XButton1);
                if (part == "x2" || part == "xbutton2") return Mouse(MouseButtonCode.XButton2);
                return fallback;
            }
            if (s.StartsWith("key:"))
            {
                int vk;
                if (int.TryParse(s.Substring(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out vk) && vk > 0 && vk < 256)
                {
                    return Key(vk);
                }
            }
            return fallback;
        }

        public string GetDisplayName()
        {
            if (Kind == InputKind.Mouse)
            {
                switch ((MouseButtonCode)Code)
                {
                    case MouseButtonCode.Left: return "Sol Tık";
                    case MouseButtonCode.Right: return "Sağ Tık";
                    case MouseButtonCode.Middle: return "Orta Tık";
                    case MouseButtonCode.XButton1: return "Fare Yan 1 (X1)";
                    case MouseButtonCode.XButton2: return "Fare Yan 2 (X2)";
                    default: return "Fare Tuşu";
                }
            }
            return GetVirtualKeyDisplayName(Code);
        }

        public static string GetVirtualKeyDisplayName(int vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F).ToString(CultureInfo.InvariantCulture);
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60).ToString(CultureInfo.InvariantCulture);

            switch (vk)
            {
                case 0x08: return "Backspace";
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
                case 0x10: return "Shift";
                case 0x11: return "Ctrl";
                case 0x12: return "Alt";
                case 0x13: return "Pause";
                case 0x14: return "Caps Lock";
                case 0x1B: return "ESC";
                case 0x20: return "Space";
                case 0x21: return "Page Up";
                case 0x22: return "Page Down";
                case 0x23: return "End";
                case 0x24: return "Home";
                case 0x25: return "Sol Ok";
                case 0x26: return "Yukarı Ok";
                case 0x27: return "Sağ Ok";
                case 0x28: return "Aşağı Ok";
                case 0x2C: return "PrintScreen";
                case 0x2D: return "Insert";
                case 0x2E: return "Delete";
                case 0x5B: return "Sol Win";
                case 0x5C: return "Sağ Win";
                case 0x6A: return "Num *";
                case 0x6B: return "Num +";
                case 0x6D: return "Num -";
                case 0x6E: return "Num .";
                case 0x6F: return "Num /";
                case 0x90: return "Num Lock";
                case 0x91: return "Scroll Lock";
                case 0xA0: return "Sol Shift";
                case 0xA1: return "Sağ Shift";
                case 0xA2: return "Sol Ctrl";
                case 0xA3: return "Sağ Ctrl";
                case 0xA4: return "Sol Alt";
                case 0xA5: return "AltGr";
                case 0xBA: return "Ş / ;";
                case 0xBB: return "=";
                case 0xBC: return ",";
                case 0xBD: return "-";
                case 0xBE: return ".";
                case 0xBF: return "Ö / /";
                case 0xC0: return "\" / ~";
                case 0xDB: return "Ğ / [";
                case 0xDC: return "Ç / \\";
                case 0xDD: return "Ü / ]";
                case 0xDE: return "İ / '";
            }

            string nativeName = NativeInputSender.TryGetNativeKeyName(vk);
            if (!string.IsNullOrEmpty(nativeName)) return nativeName;
            return string.Format("Tuş 0x{0:X2}", vk);
        }
    }

    internal sealed class AppConfig
    {
        public InputBinding Hotkey;
        public InputBinding TargetKey;
        public double Cps;
        public MacroTriggerMode TriggerMode;
        public bool JitterEnabled;
        public int JitterPercent;
        public bool AlwaysOnTop;
        public bool SoundFeedback;
        public string UpdateBaseUrl;

        public AppConfig()
        {
            Hotkey = InputBinding.Key(0x75); // F6
            TargetKey = InputBinding.Mouse(MouseButtonCode.Left);
            Cps = 15.0;
            TriggerMode = MacroTriggerMode.Toggle;
            JitterEnabled = true;
            JitterPercent = 15;
            AlwaysOnTop = false;
            SoundFeedback = true;
            UpdateBaseUrl = string.Empty;
        }

        public static string GetLocalConfigPath()
        {
            string baseDir = Path.GetDirectoryName(Application.ExecutablePath);
            return Path.Combine(baseDir, "config.json");
        }

        public static string GetAppDataConfigPath()
        {
            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SCTMakro"
            );
            return Path.Combine(appDir, "config.json");
        }

        public static string GetActiveConfigPathForRead()
        {
            string localPath = GetLocalConfigPath();
            if (File.Exists(localPath)) return localPath;

            string appDataPath = GetAppDataConfigPath();
            if (File.Exists(appDataPath)) return appDataPath;

            return localPath;
        }

        public string ToJson()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendFormat("  \"hotkey\": \"{0}\",\r\n", EscapeJson(Hotkey.Serialize()));
            sb.AppendFormat("  \"targetKey\": \"{0}\",\r\n", EscapeJson(TargetKey.Serialize()));
            sb.AppendFormat("  \"cps\": {0},\r\n", Cps.ToString("0.##", CultureInfo.InvariantCulture));
            sb.AppendFormat("  \"triggerMode\": \"{0}\",\r\n", TriggerMode == MacroTriggerMode.Hold ? "hold" : "toggle");
            sb.AppendFormat("  \"jitterEnabled\": {0},\r\n", JitterEnabled ? "true" : "false");
            sb.AppendFormat("  \"jitterPercent\": {0},\r\n", JitterPercent.ToString(CultureInfo.InvariantCulture));
            sb.AppendFormat("  \"alwaysOnTop\": {0},\r\n", AlwaysOnTop ? "true" : "false");
            if (!string.IsNullOrEmpty(UpdateBaseUrl))
            {
                sb.AppendFormat("  \"updateBaseUrl\": \"{0}\",\r\n", EscapeJson(UpdateBaseUrl));
            }
            sb.AppendFormat("  \"soundFeedback\": {0}\r\n", SoundFeedback ? "true" : "false");
            sb.AppendLine("}");
            return sb.ToString();
        }

        public static AppConfig FromJson(string json)
        {
            AppConfig cfg = new AppConfig();
            if (string.IsNullOrEmpty(json)) return cfg;

            try
            {
                string hk = ExtractJsonString(json, "hotkey");
                if (!string.IsNullOrEmpty(hk))
                {
                    InputBinding parsedHk = InputBinding.Parse(hk, cfg.Hotkey);
                    // Guard against accidentally loading Left/Right mouse button as hotkey
                    if (!(parsedHk.Kind == InputKind.Mouse &&
                        (parsedHk.Code == (int)MouseButtonCode.Left || parsedHk.Code == (int)MouseButtonCode.Right)))
                    {
                        cfg.Hotkey = parsedHk;
                    }
                }

                string tk = ExtractJsonString(json, "targetKey");
                if (!string.IsNullOrEmpty(tk))
                {
                    cfg.TargetKey = InputBinding.Parse(tk, cfg.TargetKey);
                }

                double? cpsVal = ExtractJsonDouble(json, "cps");
                if (cpsVal.HasValue)
                {
                    cfg.Cps = Math.Max(1.0, Math.Min(200.0, cpsVal.Value));
                }

                string modeVal = ExtractJsonString(json, "triggerMode");
                if (!string.IsNullOrEmpty(modeVal))
                {
                    cfg.TriggerMode = string.Equals(modeVal, "hold", StringComparison.OrdinalIgnoreCase)
                        ? MacroTriggerMode.Hold
                        : MacroTriggerMode.Toggle;
                }

                bool? jitEn = ExtractJsonBool(json, "jitterEnabled");
                if (jitEn.HasValue) cfg.JitterEnabled = jitEn.Value;

                double? jitPct = ExtractJsonDouble(json, "jitterPercent");
                if (jitPct.HasValue) cfg.JitterPercent = Math.Max(5, Math.Min(35, (int)Math.Round(jitPct.Value)));

                bool? aot = ExtractJsonBool(json, "alwaysOnTop");
                if (aot.HasValue) cfg.AlwaysOnTop = aot.Value;

                bool? snd = ExtractJsonBool(json, "soundFeedback");
                if (snd.HasValue) cfg.SoundFeedback = snd.Value;

                string upd = ExtractJsonString(json, "updateBaseUrl");
                if (!string.IsNullOrEmpty(upd)) cfg.UpdateBaseUrl = upd;
            }
            catch
            {
                // Fall back to defaults on malformed JSON
            }

            return cfg;
        }

        public static AppConfig Load()
        {
            string path = GetActiveConfigPathForRead();
            if (!File.Exists(path))
            {
                AppConfig fresh = new AppConfig();
                fresh.Save();
                return fresh;
            }

            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                return FromJson(json);
            }
            catch
            {
                return new AppConfig();
            }
        }

        public void Save()
        {
            string content = ToJson();
            Encoding utf8NoBom = new UTF8Encoding(false);

            string localPath = GetLocalConfigPath();
            string appDataPath = GetAppDataConfigPath();
            string primaryPath = (!File.Exists(localPath) && File.Exists(appDataPath)) ? appDataPath : localPath;

            try
            {
                string dir = Path.GetDirectoryName(primaryPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(primaryPath, content, utf8NoBom);
            }
            catch
            {
                try
                {
                    string fallbackDir = Path.GetDirectoryName(appDataPath);
                    if (!Directory.Exists(fallbackDir))
                    {
                        Directory.CreateDirectory(fallbackDir);
                    }
                    File.WriteAllText(appDataPath, content, utf8NoBom);
                }
                catch
                {
                    // Best effort persistence
                }
            }
        }

        internal static string EscapeJson(string value)
        {
            if (value == null) return string.Empty;
            StringBuilder sb = new StringBuilder(value.Length + 8);
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        sb.Append(ch < ' ' ? ' ' : ch);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string ExtractJsonString(string json, string key)
        {
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"";
            Match match = Regex.Match(json, pattern, RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            return Regex.Unescape(match.Groups[1].Value);
        }

        private static bool? ExtractJsonBool(string json, string key)
        {
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)";
            Match match = Regex.Match(json, pattern, RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            return string.Equals(match.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static double? ExtractJsonDouble(string json, string key)
        {
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+(?:\\.\\d+)?)";
            Match match = Regex.Match(json, pattern, RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            double v;
            if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            {
                return v;
            }
            return null;
        }
    }

    internal static class NativeInputSender
    {
        public static readonly IntPtr SCT_EXTRA_INFO = new IntPtr(0x5343544D); // "SCTM"

        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;

        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_SCANCODE = 0x0008;

        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_XDOWN = 0x0080;
        private const uint MOUSEEVENTF_XUP = 0x0100;

        private const uint XBUTTON1 = 0x0001;
        private const uint XBUTTON2 = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
            [FieldOffset(0)]
            public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetKeyNameTextW(int lParam, StringBuilder lpString, int nSize);

        public static string TryGetNativeKeyName(int vk)
        {
            try
            {
                uint scan = MapVirtualKeyW((uint)vk, 0);
                if (scan == 0) return string.Empty;
                int lParam = (int)(scan << 16);
                if (IsExtendedKey(vk)) lParam |= (1 << 24);
                StringBuilder sb = new StringBuilder(64);
                int len = GetKeyNameTextW(lParam, sb, sb.Capacity);
                if (len > 0) return sb.ToString();
            }
            catch
            {
                // Ignore native lookup failure
            }
            return string.Empty;
        }

        public static bool IsExtendedKey(int vk)
        {
            switch (vk)
            {
                case 0x03: // VK_CANCEL
                case 0x21: // VK_PRIOR (Page Up)
                case 0x22: // VK_NEXT (Page Down)
                case 0x23: // VK_END
                case 0x24: // VK_HOME
                case 0x25: // VK_LEFT
                case 0x26: // VK_UP
                case 0x27: // VK_RIGHT
                case 0x28: // VK_DOWN
                case 0x2C: // VK_SNAPSHOT
                case 0x2D: // VK_INSERT
                case 0x2E: // VK_DELETE
                case 0x5B: // VK_LWIN
                case 0x5C: // VK_RWIN
                case 0x5D: // VK_APPS
                case 0x6F: // VK_DIVIDE
                case 0x90: // VK_NUMLOCK
                case 0xA3: // VK_RCONTROL
                case 0xA5: // VK_RMENU
                    return true;
                default:
                    return false;
            }
        }

        public static void SendDown(InputBinding binding)
        {
            if (binding == null) return;
            SendSingle(binding, false);
        }

        public static void SendUp(InputBinding binding)
        {
            if (binding == null) return;
            SendSingle(binding, true);
        }

        private static void SendSingle(InputBinding binding, bool isUp)
        {
            INPUT[] inputs = new INPUT[1];
            if (binding.Kind == InputKind.Mouse)
            {
                inputs[0].type = INPUT_MOUSE;
                inputs[0].U.mi.dwExtraInfo = SCT_EXTRA_INFO;
                switch ((MouseButtonCode)binding.Code)
                {
                    case MouseButtonCode.Left:
                        inputs[0].U.mi.dwFlags = isUp ? MOUSEEVENTF_LEFTUP : MOUSEEVENTF_LEFTDOWN;
                        break;
                    case MouseButtonCode.Right:
                        inputs[0].U.mi.dwFlags = isUp ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_RIGHTDOWN;
                        break;
                    case MouseButtonCode.Middle:
                        inputs[0].U.mi.dwFlags = isUp ? MOUSEEVENTF_MIDDLEUP : MOUSEEVENTF_MIDDLEDOWN;
                        break;
                    case MouseButtonCode.XButton1:
                        inputs[0].U.mi.dwFlags = isUp ? MOUSEEVENTF_XUP : MOUSEEVENTF_XDOWN;
                        inputs[0].U.mi.mouseData = XBUTTON1;
                        break;
                    case MouseButtonCode.XButton2:
                        inputs[0].U.mi.dwFlags = isUp ? MOUSEEVENTF_XUP : MOUSEEVENTF_XDOWN;
                        inputs[0].U.mi.mouseData = XBUTTON2;
                        break;
                    default:
                        return;
                }
            }
            else
            {
                int vk = binding.Code;
                uint scan = MapVirtualKeyW((uint)vk, 0);
                uint flags = isUp ? KEYEVENTF_KEYUP : 0;
                if (IsExtendedKey(vk))
                {
                    flags |= KEYEVENTF_EXTENDEDKEY;
                }

                inputs[0].type = INPUT_KEYBOARD;
                inputs[0].U.ki.dwExtraInfo = SCT_EXTRA_INFO;

                // Use hardware scan code for DirectInput / RawInput game compatibility when available
                if (scan != 0)
                {
                    inputs[0].U.ki.wVk = 0;
                    inputs[0].U.ki.wScan = (ushort)scan;
                    inputs[0].U.ki.dwFlags = flags | KEYEVENTF_SCANCODE;
                }
                else
                {
                    inputs[0].U.ki.wVk = (ushort)vk;
                    inputs[0].U.ki.wScan = 0;
                    inputs[0].U.ki.dwFlags = flags;
                }
            }

            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
    }

    internal sealed class MacroEngine : IDisposable
    {
        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private readonly object stateLock = new object();
        private readonly ManualResetEvent activeEvent = new ManualResetEvent(false);
        private readonly Thread workerThread;

        private volatile bool disposed;
        private volatile bool isRunning;

        private InputBinding targetKey = InputBinding.Mouse(MouseButtonCode.Left);
        private double targetCps = 15.0;
        private bool jitterEnabled = true;
        private int jitterPercent = 15;

        private long totalClicks;
        private readonly Queue<long> recentClickTicks = new Queue<long>();
        private readonly object statsLock = new object();

        public event Action<bool> RunningStateChanged;

        public MacroEngine()
        {
            workerThread = new Thread(WorkerLoop);
            workerThread.Name = "SCTMakro_Worker";
            workerThread.IsBackground = true;
            workerThread.Priority = ThreadPriority.AboveNormal;
            workerThread.Start();
        }

        public bool IsRunning
        {
            get { return isRunning; }
        }

        public long TotalClicks
        {
            get { return Interlocked.Read(ref totalClicks); }
        }

        public double MeasureActualCps()
        {
            long now = Stopwatch.GetTimestamp();
            long windowTicks = Stopwatch.Frequency; // 1.0 second rolling window
            lock (statsLock)
            {
                while (recentClickTicks.Count > 0 && (now - recentClickTicks.Peek()) > windowTicks)
                {
                    recentClickTicks.Dequeue();
                }
                return recentClickTicks.Count;
            }
        }

        public void ResetStats()
        {
            Interlocked.Exchange(ref totalClicks, 0);
            lock (statsLock)
            {
                recentClickTicks.Clear();
            }
        }

        public void Configure(InputBinding target, double cps, bool jitterOn, int jitterPct)
        {
            lock (stateLock)
            {
                if (target != null)
                {
                    targetKey = new InputBinding(target.Kind, target.Code);
                }
                targetCps = Math.Max(1.0, Math.Min(200.0, cps));
                jitterEnabled = jitterOn;
                jitterPercent = Math.Max(5, Math.Min(35, jitterPct));
            }
        }

        public void SetActive(bool active)
        {
            if (disposed) return;
            bool changed = false;
            lock (stateLock)
            {
                if (isRunning != active)
                {
                    isRunning = active;
                    if (active)
                    {
                        activeEvent.Set();
                    }
                    else
                    {
                        activeEvent.Reset();
                    }
                    changed = true;
                }
            }

            if (changed)
            {
                Action<bool> handler = RunningStateChanged;
                if (handler != null) handler(active);
            }
        }

        public void Toggle()
        {
            SetActive(!isRunning);
        }

        public static void ComputeNextTimings(
            double cps,
            bool jitterOn,
            int jitterPct,
            Random rng,
            out double holdMs,
            out double restMs)
        {
            double clampedCps = Math.Max(1.0, Math.Min(200.0, cps));
            double baseIntervalMs = 1000.0 / clampedCps;
            double totalMs = baseIntervalMs;

            if (jitterOn && rng != null)
            {
                // Triangular distribution centered at 0 for natural human rhythm
                double tri = (rng.NextDouble() + rng.NextDouble()) - 1.0; // [-1, +1]
                double frac = (Math.Max(5, Math.Min(35, jitterPct)) / 100.0) * tri;
                totalMs = baseIntervalMs * (1.0 + frac);
                double minFloor = Math.Max(2.0, baseIntervalMs * 0.55);
                double maxCeil = baseIntervalMs * 1.50;
                if (totalMs < minFloor) totalMs = minFloor;
                if (totalMs > maxCeil) totalMs = maxCeil;
            }

            // Realistic hold duration so DirectInput/game engines register the pulse on a frame
            double maxSafeHold = totalMs * 0.42;
            double desiredHold = jitterOn && rng != null
                ? (14.0 + rng.NextDouble() * 14.0) // 14..28 ms natural hold
                : 18.0;
            holdMs = Math.Min(desiredHold, maxSafeHold);
            if (holdMs < 1.0) holdMs = 1.0;

            restMs = totalMs - holdMs;
            if (restMs < 1.0) restMs = 1.0;
        }

        private void WorkerLoop()
        {
            Random rng = new Random(unchecked(Environment.TickCount * 31 + Thread.CurrentThread.ManagedThreadId));

            while (!disposed)
            {
                activeEvent.WaitOne();
                if (disposed) break;

                bool timerRaised = false;
                InputBinding activeDownBinding = null;

                try
                {
                    timeBeginPeriod(1);
                    timerRaised = true;

                    while (isRunning && !disposed)
                    {
                        InputBinding currentTarget;
                        double currentCps;
                        bool currentJitter;
                        int currentJitterPct;

                        lock (stateLock)
                        {
                            currentTarget = targetKey;
                            currentCps = targetCps;
                            currentJitter = jitterEnabled;
                            currentJitterPct = jitterPercent;
                        }

                        double holdMs;
                        double restMs;
                        ComputeNextTimings(currentCps, currentJitter, currentJitterPct, rng, out holdMs, out restMs);

                        NativeInputSender.SendDown(currentTarget);
                        activeDownBinding = currentTarget;

                        PreciseWaitMs(holdMs);

                        NativeInputSender.SendUp(activeDownBinding);
                        activeDownBinding = null;

                        RecordClick();

                        if (!isRunning || disposed) break;
                        PreciseWaitMs(restMs);
                    }
                }
                catch
                {
                    // Guard against unexpected thread failures
                }
                finally
                {
                    // Guarantee key/button UP if stopped mid-pulse so nothing ever sticks
                    if (activeDownBinding != null)
                    {
                        try { NativeInputSender.SendUp(activeDownBinding); } catch { }
                        activeDownBinding = null;
                    }
                    if (timerRaised)
                    {
                        try { timeEndPeriod(1); } catch { }
                    }
                }
            }
        }

        private void RecordClick()
        {
            Interlocked.Increment(ref totalClicks);
            long now = Stopwatch.GetTimestamp();
            long windowTicks = Stopwatch.Frequency;
            lock (statsLock)
            {
                recentClickTicks.Enqueue(now);
                while (recentClickTicks.Count > 0 && (now - recentClickTicks.Peek()) > windowTicks)
                {
                    recentClickTicks.Dequeue();
                }
            }
        }

        private void PreciseWaitMs(double ms)
        {
            if (ms <= 0.0) return;
            long start = Stopwatch.GetTimestamp();
            long targetTicks = (long)(ms * Stopwatch.Frequency / 1000.0);

            while (isRunning && !disposed)
            {
                long elapsed = Stopwatch.GetTimestamp() - start;
                long remaining = targetTicks - elapsed;
                if (remaining <= 0) break;

                double remainingMs = (remaining * 1000.0) / Stopwatch.Frequency;
                if (remainingMs > 2.5)
                {
                    Thread.Sleep(1);
                }
                else
                {
                    Thread.SpinWait(40);
                }
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            isRunning = false;
            try { activeEvent.Set(); } catch { }
            try { workerThread.Join(1000); } catch { }
            try { activeEvent.Dispose(); } catch { }
        }
    }

    internal sealed class GlobalInputHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;

        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;

        private const uint LLKHF_INJECTED = 0x10;
        private const uint LLKHF_LOWER_IL_INJECTED = 0x02;
        private const uint LLMHF_INJECTED = 0x01;
        private const uint LLMHF_LOWER_IL_INJECTED = 0x02;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private readonly HookProc keyboardProc;
        private readonly HookProc mouseProc;
        private IntPtr keyboardHookId = IntPtr.Zero;
        private IntPtr mouseHookId = IntPtr.Zero;

        private volatile CaptureMode captureMode = CaptureMode.None;
        private long captureStartedTick;

        private InputBinding activeHotkey = InputBinding.Key(0x75);
        private MacroTriggerMode triggerMode = MacroTriggerMode.Toggle;
        private bool hotkeyPhysicallyDown;

        public event Action<InputBinding> CaptureCompleted;
        public event Action CaptureCancelled;
        public event Action HotkeyTogglePressed;
        public event Action<bool> HotkeyHoldChanged;
        public event Action PanicStopTriggered;

        public GlobalInputHook()
        {
            keyboardProc = KeyboardHookCallback;
            mouseProc = MouseHookCallback;
        }

        public void Install()
        {
            IntPtr hMod = IntPtr.Zero;
            try
            {
                using (Process curProcess = Process.GetCurrentProcess())
                using (ProcessModule curModule = curProcess.MainModule)
                {
                    if (curModule != null)
                    {
                        hMod = GetModuleHandleW(curModule.ModuleName);
                    }
                }
            }
            catch
            {
                hMod = IntPtr.Zero;
            }

            keyboardHookId = SetWindowsHookExW(WH_KEYBOARD_LL, keyboardProc, hMod, 0);
            mouseHookId = SetWindowsHookExW(WH_MOUSE_LL, mouseProc, hMod, 0);
        }

        public void ConfigureHotkey(InputBinding hotkey, MacroTriggerMode mode)
        {
            if (hotkey != null)
            {
                activeHotkey = new InputBinding(hotkey.Kind, hotkey.Code);
            }
            triggerMode = mode;
            hotkeyPhysicallyDown = false;
        }

        public void BeginCapture(CaptureMode mode)
        {
            captureMode = mode;
            captureStartedTick = Stopwatch.GetTimestamp();
            hotkeyPhysicallyDown = false;
        }

        public void CancelCapture()
        {
            captureMode = CaptureMode.None;
        }

        public CaptureMode CurrentCaptureMode
        {
            get { return captureMode; }
        }

        private bool IsCaptureDebounced()
        {
            double elapsedMs = ((Stopwatch.GetTimestamp() - captureStartedTick) * 1000.0) / Stopwatch.Frequency;
            return elapsedMs >= 200.0;
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool isDown = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                bool isUp = (msg == WM_KEYUP || msg == WM_SYSKEYUP);

                if (isDown || isUp)
                {
                    KBDLLHOOKSTRUCT info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));

                    // Strictly ignore all synthetic / injected events to prevent infinite feedback loops
                    if ((info.flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0 ||
                        info.dwExtraInfo == NativeInputSender.SCT_EXTRA_INFO)
                    {
                        return CallNextHookEx(keyboardHookId, nCode, wParam, lParam);
                    }

                    int vk = (int)info.vkCode;

                    // Global panic stop: Ctrl + Shift + Esc
                    if (isDown && vk == 0x1B &&
                        (GetAsyncKeyState(0x11) & 0x8000) != 0 &&
                        (GetAsyncKeyState(0x10) & 0x8000) != 0)
                    {
                        hotkeyPhysicallyDown = false;
                        Action panic = PanicStopTriggered;
                        if (panic != null) panic();
                        return CallNextHookEx(keyboardHookId, nCode, wParam, lParam);
                    }

                    // Interactive key capture mode
                    if (captureMode != CaptureMode.None)
                    {
                        if (isDown)
                        {
                            if (vk == 0x1B) // ESC cancels capture cleanly
                            {
                                captureMode = CaptureMode.None;
                                Action cancel = CaptureCancelled;
                                if (cancel != null) cancel();
                                return (IntPtr)1;
                            }

                            captureMode = CaptureMode.None;
                            Action<InputBinding> done = CaptureCompleted;
                            if (done != null) done(InputBinding.Key(vk));
                            return (IntPtr)1;
                        }
                        return CallNextHookEx(keyboardHookId, nCode, wParam, lParam);
                    }

                    // Hotkey matching (Keyboard)
                    if (activeHotkey != null && activeHotkey.Kind == InputKind.Keyboard && activeHotkey.Code == vk)
                    {
                        if (isDown)
                        {
                            if (!hotkeyPhysicallyDown)
                            {
                                hotkeyPhysicallyDown = true;
                                if (triggerMode == MacroTriggerMode.Toggle)
                                {
                                    Action t = HotkeyTogglePressed;
                                    if (t != null) t();
                                }
                                else
                                {
                                    Action<bool> h = HotkeyHoldChanged;
                                    if (h != null) h(true);
                                }
                            }
                        }
                        else if (isUp)
                        {
                            if (hotkeyPhysicallyDown)
                            {
                                hotkeyPhysicallyDown = false;
                                if (triggerMode == MacroTriggerMode.Hold)
                                {
                                    Action<bool> h = HotkeyHoldChanged;
                                    if (h != null) h(false);
                                }
                            }
                        }
                    }
                }
            }

            return CallNextHookEx(keyboardHookId, nCode, wParam, lParam);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool isDown = false;
                bool isUp = false;
                MouseButtonCode btn = MouseButtonCode.Left;
                bool isButtonEvent = false;

                switch (msg)
                {
                    case WM_LBUTTONDOWN: isButtonEvent = true; isDown = true; btn = MouseButtonCode.Left; break;
                    case WM_LBUTTONUP: isButtonEvent = true; isUp = true; btn = MouseButtonCode.Left; break;
                    case WM_RBUTTONDOWN: isButtonEvent = true; isDown = true; btn = MouseButtonCode.Right; break;
                    case WM_RBUTTONUP: isButtonEvent = true; isUp = true; btn = MouseButtonCode.Right; break;
                    case WM_MBUTTONDOWN: isButtonEvent = true; isDown = true; btn = MouseButtonCode.Middle; break;
                    case WM_MBUTTONUP: isButtonEvent = true; isUp = true; btn = MouseButtonCode.Middle; break;
                    case WM_XBUTTONDOWN:
                    case WM_XBUTTONUP:
                        isButtonEvent = true;
                        isDown = (msg == WM_XBUTTONDOWN);
                        isUp = (msg == WM_XBUTTONUP);
                        break;
                }

                if (isButtonEvent)
                {
                    MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));

                    // Strictly ignore all synthetic / injected clicks
                    if ((info.flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0 ||
                        info.dwExtraInfo == NativeInputSender.SCT_EXTRA_INFO)
                    {
                        return CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                    }

                    if (msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP)
                    {
                        int xbtn = (int)((info.mouseData >> 16) & 0xFFFF);
                        if (xbtn == 1) btn = MouseButtonCode.XButton1;
                        else if (xbtn == 2) btn = MouseButtonCode.XButton2;
                        else return CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                    }

                    // Interactive mouse button capture (capture on ButtonUp after debounce so OS never gets stuck down)
                    if (captureMode != CaptureMode.None)
                    {
                        if (isUp && IsCaptureDebounced())
                        {
                            // For Hotkey capture, block Left/Right mouse buttons so user cannot lock themselves out of clicking UI
                            if (captureMode == CaptureMode.Hotkey &&
                                (btn == MouseButtonCode.Left || btn == MouseButtonCode.Right))
                            {
                                return CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                            }

                            captureMode = CaptureMode.None;
                            Action<InputBinding> done = CaptureCompleted;
                            if (done != null) done(InputBinding.Mouse(btn));
                        }
                        return CallNextHookEx(mouseHookId, nCode, wParam, lParam);
                    }

                    // Hotkey matching (Mouse Middle / X1 / X2)
                    if (activeHotkey != null && activeHotkey.Kind == InputKind.Mouse && activeHotkey.Code == (int)btn)
                    {
                        if (isDown)
                        {
                            if (!hotkeyPhysicallyDown)
                            {
                                hotkeyPhysicallyDown = true;
                                if (triggerMode == MacroTriggerMode.Toggle)
                                {
                                    Action t = HotkeyTogglePressed;
                                    if (t != null) t();
                                }
                                else
                                {
                                    Action<bool> h = HotkeyHoldChanged;
                                    if (h != null) h(true);
                                }
                            }
                        }
                        else if (isUp)
                        {
                            if (hotkeyPhysicallyDown)
                            {
                                hotkeyPhysicallyDown = false;
                                if (triggerMode == MacroTriggerMode.Hold)
                                {
                                    Action<bool> h = HotkeyHoldChanged;
                                    if (h != null) h(false);
                                }
                            }
                        }
                    }
                }
            }

            return CallNextHookEx(mouseHookId, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (keyboardHookId != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(keyboardHookId); } catch { }
                keyboardHookId = IntPtr.Zero;
            }
            if (mouseHookId != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(mouseHookId); } catch { }
                mouseHookId = IntPtr.Zero;
            }
        }
    }

    internal sealed class UpdateCheckResult
    {
        public bool Success;
        public bool UpdateAvailable;
        public string RemoteVersion;
        public string RemoteBuildId;
        public string Notes;
        public string ManifestBaseUrl;
        public Dictionary<string, string> Hashes;
        public string ErrorMessage;
    }

    internal static class SelfUpdater
    {
        private static readonly string[] DefaultBaseUrls = new string[]
        {
            "https://raw.githubusercontent.com/" + Program.GITHUB_REPO + "/main/"
        };

        public static List<string> GetCandidateReleaseUrls(string configuredBaseUrl)
        {
            List<string> candidates = new List<string>();
            if (!string.IsNullOrEmpty(configuredBaseUrl))
            {
                candidates.Add(configuredBaseUrl.Trim().TrimEnd('/') + "/");
            }
            else
            {
                for (int i = 0; i < DefaultBaseUrls.Length; i++)
                {
                    candidates.Add(DefaultBaseUrls[i]);
                }
            }
            return candidates;
        }

        public static UpdateCheckResult CheckForUpdate(string configuredBaseUrl)
        {
            List<string> candidates = GetCandidateReleaseUrls(configuredBaseUrl);
            string lastError = "GitHub güncelleme sunucusuna ulaşılamadı.";

            for (int i = 0; i < candidates.Count; i++)
            {
                string baseUrl = candidates[i];
                string manifestUrl = baseUrl + "version.json?t=" + DateTime.UtcNow.Ticks;
                try
                {
                    byte[] rawBytes = DownloadBytes(manifestUrl, 8000);
                    string json = Encoding.UTF8.GetString(rawBytes).TrimStart('\uFEFF');

                    string remoteVer = ExtractJsonStringValue(json, "version");
                    string remoteBuildId = ExtractJsonStringValue(json, "buildId");
                    string notes = ExtractJsonStringValue(json, "notes");

                    if (string.IsNullOrEmpty(remoteVer) || string.IsNullOrEmpty(remoteBuildId))
                    {
                        lastError = "Geçersiz version.json manifesti.";
                        continue;
                    }

                    Dictionary<string, string> hashes = ParseHashesObject(json);
                    UpdateCheckResult res = new UpdateCheckResult();
                    res.Success = true;
                    res.RemoteVersion = remoteVer;
                    res.RemoteBuildId = remoteBuildId;
                    res.Notes = notes ?? string.Empty;
                    res.ManifestBaseUrl = baseUrl;
                    res.Hashes = hashes;
                    res.UpdateAvailable = IsRemoteUpdateApplicable(
                        remoteVer,
                        remoteBuildId,
                        Program.APP_VERSION,
                        Program.APP_BUILD_ID
                    );
                    return res;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }

            UpdateCheckResult fail = new UpdateCheckResult();
            fail.Success = false;
            fail.ErrorMessage = lastError;
            return fail;
        }

        public static bool DownloadAndRebuild(
            UpdateCheckResult info,
            Action<string> onProgress,
            out string stagedExePath,
            out string stagingRootDir,
            out string errorMsg)
        {
            stagedExePath = string.Empty;
            stagingRootDir = Path.Combine(Path.GetTempPath(), "sctmakro_upd_" + Guid.NewGuid().ToString("N"));
            errorMsg = string.Empty;

            try
            {
                Directory.CreateDirectory(stagingRootDir);

                string cscPath = FindCscExecutable();
                if (string.IsNullOrEmpty(cscPath))
                {
                    errorMsg = "Yerel .NET C# derleyicisi (csc.exe) bulunamadı.";
                    return false;
                }

                if (onProgress != null) onProgress("Kaynak kodlar GitHub'dan indiriliyor...");

                string cacheBust = "?t=" + DateTime.UtcNow.Ticks;
                byte[] csBytes = DownloadBytes(info.ManifestBaseUrl + "SCTMakro.cs" + cacheBust, 15000);
                byte[] manBytes = DownloadBytes(info.ManifestBaseUrl + "app.manifest" + cacheBust, 10000);
                byte[] icoBytes = DownloadBytes(info.ManifestBaseUrl + "assets/app.ico" + cacheBust, 12000);
                byte[] pngBytes = DownloadBytes(info.ManifestBaseUrl + "assets/logo.png" + cacheBust, 12000);

                if (onProgress != null) onProgress("SHA-256 bütünlüğü doğrulanıyor...");

                if (!VerifyExpectedHash("SCTMakro.cs", csBytes, info.Hashes, out errorMsg)) return false;
                if (!VerifyExpectedHash("app.manifest", manBytes, info.Hashes, out errorMsg)) return false;
                if (!VerifyExpectedHash("assets/app.ico", icoBytes, info.Hashes, out errorMsg)) return false;
                if (!VerifyExpectedHash("assets/logo.png", pngBytes, info.Hashes, out errorMsg)) return false;

                string csText = Encoding.UTF8.GetString(csBytes).TrimStart('\uFEFF');
                string expectedMarker = string.Format("APP_BUILD_ID = \"{0}\"", info.RemoteBuildId);
                if (csText.IndexOf(expectedMarker, StringComparison.Ordinal) < 0)
                {
                    errorMsg = "İndirilen SCTMakro.cs içindeki APP_BUILD_ID manifest ile eşleşmiyor.";
                    return false;
                }

                string csLocalPath = Path.Combine(stagingRootDir, "SCTMakro.cs");
                string manLocalPath = Path.Combine(stagingRootDir, "app.manifest");
                string icoLocalPath = Path.Combine(stagingRootDir, "app.ico");
                string pngLocalPath = Path.Combine(stagingRootDir, "logo.png");

                // Write source with UTF-8 BOM for csc.exe Turkish character safety
                File.WriteAllText(csLocalPath, csText, new UTF8Encoding(true));
                File.WriteAllText(manLocalPath, Encoding.UTF8.GetString(manBytes).TrimStart('\uFEFF'), new UTF8Encoding(false));
                File.WriteAllBytes(icoLocalPath, icoBytes);
                File.WriteAllBytes(pngLocalPath, pngBytes);

                if (onProgress != null) onProgress("Yerel csc.exe ile derleniyor...");

                string outExe = Path.Combine(stagingRootDir, "SCTMakro_new.exe");
                StringBuilder argSb = new StringBuilder();
                argSb.Append("/nologo /optimize+ /codepage:65001 /utf8output /target:winexe /platform:anycpu ");
                argSb.AppendFormat("/out:\"{0}\" ", outExe);
                argSb.AppendFormat("/win32icon:\"{0}\" ", icoLocalPath);
                argSb.AppendFormat("/win32manifest:\"{0}\" ", manLocalPath);
                argSb.AppendFormat("/resource:\"{0}\",sctmakro.app.ico ", icoLocalPath);
                argSb.AppendFormat("/resource:\"{0}\",sctmakro.logo.png ", pngLocalPath);
                argSb.Append("/r:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll ");
                argSb.AppendFormat("\"{0}\"", csLocalPath);

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = cscPath;
                psi.Arguments = argSb.ToString();
                psi.WorkingDirectory = stagingRootDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;

                string stdout;
                string stderr;
                int exitCode;
                using (Process cscProc = Process.Start(psi))
                {
                    stdout = cscProc.StandardOutput.ReadToEnd();
                    stderr = cscProc.StandardError.ReadToEnd();
                    cscProc.WaitForExit(30000);
                    exitCode = cscProc.ExitCode;
                }

                if (exitCode != 0 || !File.Exists(outExe))
                {
                    string details = string.IsNullOrEmpty(stderr) ? stdout : stderr;
                    if (details.Length > 220) details = details.Substring(0, 220);
                    errorMsg = "Derleme hatası (kod " + exitCode + "): " + details;
                    return false;
                }

                stagedExePath = outExe;
                return true;
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                return false;
            }
        }

        public static bool SwapAndPrepareRelaunch(string stagedExePath, out string errorMsg)
        {
            errorMsg = string.Empty;
            string currentExe = Application.ExecutablePath;
            string backupExe = currentExe + ".old";

            try
            {
                if (File.Exists(backupExe))
                {
                    try { File.Delete(backupExe); }
                    catch { backupExe = currentExe + ".old." + DateTime.UtcNow.Ticks; }
                }

                File.Move(currentExe, backupExe);
                try
                {
                    File.Copy(stagedExePath, currentExe, true);
                }
                catch (Exception copyEx)
                {
                    try
                    {
                        if (!File.Exists(currentExe) && File.Exists(backupExe))
                        {
                            File.Move(backupExe, currentExe);
                        }
                    }
                    catch { }
                    errorMsg = "Yeni .exe kopyalanamadı: " + copyEx.Message;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                errorMsg = "Dosya değişimi başarısız: " + ex.Message;
                return false;
            }
        }

        public static bool IsRemoteUpdateApplicable(string remoteVer, string remoteBuildId, string localVer, string localBuildId)
        {
            if (string.Equals(remoteBuildId, localBuildId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            Version rVer;
            Version lVer;
            if (Version.TryParse(remoteVer, out rVer) && Version.TryParse(localVer, out lVer))
            {
                int cmp = rVer.CompareTo(lVer);
                if (cmp > 0) return true;
                if (cmp < 0) return false;
                return !string.Equals(remoteBuildId, localBuildId, StringComparison.OrdinalIgnoreCase);
            }

            return !string.Equals(remoteVer, localVer, StringComparison.OrdinalIgnoreCase);
        }

        public static bool VerifyExpectedHash(string assetName, byte[] data, Dictionary<string, string> hashes, out string errorMsg)
        {
            errorMsg = string.Empty;
            if (hashes == null || !hashes.ContainsKey(assetName))
            {
                errorMsg = "Fail-closed güvenlik hatası: Manifestte SHA-256 kaydı eksik (" + assetName + ").";
                return false;
            }

            string expected = (hashes[assetName] ?? string.Empty).Trim().ToLowerInvariant();
            if (expected.Length != 64)
            {
                errorMsg = "Fail-closed güvenlik hatası: Geçersiz SHA-256 formatı (" + assetName + ").";
                return false;
            }

            string actual = ComputeSha256Hex(data);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                errorMsg = string.Format("SHA-256 uyuşmazlığı ({0})! Güncelleme iptal edildi.", assetName);
                return false;
            }
            return true;
        }

        public static string ComputeSha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data ?? new byte[0]);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        private static string FindCscExecutable()
        {
            string[] paths = new string[]
            {
                @"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
                @"C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
            };
            for (int i = 0; i < paths.Length; i++)
            {
                if (File.Exists(paths[i])) return paths[i];
            }
            return null;
        }

        private static byte[] DownloadBytes(string url, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.UserAgent = "SCTMakro-Updater/" + Program.APP_VERSION;
            req.Headers.Add("Cache-Control", "no-cache");

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[8192];
                int read;
                while ((read = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, read);
                }
                return ms.ToArray();
            }
        }

        private static string ExtractJsonStringValue(string json, string key)
        {
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"";
            Match m = Regex.Match(json, pattern, RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            return Regex.Unescape(m.Groups[1].Value);
        }

        private static Dictionary<string, string> ParseHashesObject(string json)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Match block = Regex.Match(json, "\"hashes\"\\s*:\\s*\\{([^}]*)\\}", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (!block.Success) return map;

            MatchCollection entries = Regex.Matches(block.Groups[1].Value, "\"([^\"]+)\"\\s*:\\s*\"([0-9a-fA-F]+)\"");
            for (int i = 0; i < entries.Count; i++)
            {
                string k = entries[i].Groups[1].Value;
                string v = entries[i].Groups[2].Value.ToLowerInvariant();
                map[k] = v;
            }
            return map;
        }
    }

    internal static class SelfTestRunner
    {
        public static int Run()
        {
            List<string> failures = new List<string>();

            // 1. Verify exact Win32 INPUT struct size (40 bytes x64, 28 bytes x86)
            int expectedSize = IntPtr.Size == 8 ? 40 : 28;
            int actualSize = Marshal.SizeOf(typeof(NativeInputSender.INPUT));
            if (actualSize != expectedSize)
            {
                failures.Add(string.Format("INPUT struct size mismatch: expected {0}, got {1}", expectedSize, actualSize));
            }

            // 2. Verify InputBinding parse/serialize/display round-trip
            InputBinding[] samples = new InputBinding[]
            {
                InputBinding.Mouse(MouseButtonCode.Left),
                InputBinding.Mouse(MouseButtonCode.Right),
                InputBinding.Mouse(MouseButtonCode.Middle),
                InputBinding.Mouse(MouseButtonCode.XButton1),
                InputBinding.Mouse(MouseButtonCode.XButton2),
                InputBinding.Key(0x75), // F6
                InputBinding.Key(0x20), // Space
                InputBinding.Key(0x45), // E
                InputBinding.Key(0xA0)  // LShift
            };
            for (int i = 0; i < samples.Length; i++)
            {
                string ser = samples[i].Serialize();
                InputBinding parsed = InputBinding.Parse(ser, null);
                if (parsed == null || !samples[i].Matches(parsed))
                {
                    failures.Add("InputBinding round-trip failed for: " + ser);
                }
                if (string.IsNullOrEmpty(samples[i].GetDisplayName()))
                {
                    failures.Add("Empty display name for: " + ser);
                }
            }

            // 3. Verify MacroEngine timing & jitter safety across 1..200 CPS
            double[] testCps = new double[] { 1, 5, 10, 20, 50, 100, 200 };
            Random rng = new Random(1337);
            for (int i = 0; i < testCps.Length; i++)
            {
                double cps = testCps[i];
                double sumTotal = 0;
                for (int trial = 0; trial < 200; trial++)
                {
                    double holdMs;
                    double restMs;
                    MacroEngine.ComputeNextTimings(cps, true, 15, rng, out holdMs, out restMs);
                    if (holdMs < 1.0 || restMs < 1.0 || double.IsNaN(holdMs) || double.IsNaN(restMs))
                    {
                        failures.Add(string.Format("Invalid jitter timing at {0} CPS: hold={1}, rest={2}", cps, holdMs, restMs));
                        break;
                    }
                    sumTotal += (holdMs + restMs);
                }
                double avgMs = sumTotal / 200.0;
                double targetMs = 1000.0 / cps;
                if (Math.Abs(avgMs - targetMs) > Math.Max(4.0, targetMs * 0.12))
                {
                    failures.Add(string.Format("Jitter mean drift too high at {0} CPS: avg={1:0.0}ms vs target={2:0.0}ms", cps, avgMs, targetMs));
                }
            }

            // 4. Verify SelfUpdater version comparison & fail-closed SHA-256
            if (SelfUpdater.IsRemoteUpdateApplicable("1.0.0", "b1", "1.0.0", "b1"))
                failures.Add("Same version+buildId should not trigger update");
            if (!SelfUpdater.IsRemoteUpdateApplicable("1.0.1", "b2", "1.0.0", "b1"))
                failures.Add("Newer version should trigger update");
            if (!SelfUpdater.IsRemoteUpdateApplicable("1.0.0", "b2", "1.0.0", "b1"))
                failures.Add("Same version with newer buildId should trigger update");
            if (SelfUpdater.IsRemoteUpdateApplicable("0.9.9", "b0", "1.0.0", "b1"))
                failures.Add("Older version should NOT trigger update");

            byte[] sampleData = Encoding.UTF8.GetBytes("SCT-Makro-Test-Payload");
            string goodHash = SelfUpdater.ComputeSha256Hex(sampleData);
            Dictionary<string, string> hMap = new Dictionary<string, string>();
            hMap["SCTMakro.cs"] = goodHash;
            string err;
            if (!SelfUpdater.VerifyExpectedHash("SCTMakro.cs", sampleData, hMap, out err))
                failures.Add("Valid SHA-256 rejected: " + err);
            if (SelfUpdater.VerifyExpectedHash("missing.cs", sampleData, hMap, out err))
                failures.Add("Missing SHA-256 should fail closed!");
            hMap["SCTMakro.cs"] = new string('0', 64);
            if (SelfUpdater.VerifyExpectedHash("SCTMakro.cs", sampleData, hMap, out err))
                failures.Add("Mismatched SHA-256 should fail closed!");

            // 5. Verify AppConfig JSON round-trip
            AppConfig c1 = new AppConfig();
            c1.Hotkey = InputBinding.Mouse(MouseButtonCode.XButton1);
            c1.TargetKey = InputBinding.Key(0x20);
            c1.Cps = 27.5;
            c1.TriggerMode = MacroTriggerMode.Hold;
            c1.JitterEnabled = false;
            c1.AlwaysOnTop = true;
            c1.SoundFeedback = false;
            AppConfig c2 = AppConfig.FromJson(c1.ToJson());
            if (!c1.Hotkey.Matches(c2.Hotkey) || !c1.TargetKey.Matches(c2.TargetKey) ||
                Math.Abs(c1.Cps - c2.Cps) > 0.01 || c1.TriggerMode != c2.TriggerMode ||
                c1.JitterEnabled != c2.JitterEnabled || c1.AlwaysOnTop != c2.AlwaysOnTop ||
                c1.SoundFeedback != c2.SoundFeedback)
            {
                failures.Add("AppConfig JSON round-trip mismatch");
            }

            // 6. Verify embedded icon resource exists
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("sctmakro.app.ico"))
            {
                if (s == null || s.Length < 100)
                {
                    failures.Add("Embedded brand icon resource sctmakro.app.ico missing or empty");
                }
            }

            if (failures.Count > 0)
            {
                Console.Error.WriteLine("SELFTEST FAILED (" + failures.Count + "):");
                for (int i = 0; i < failures.Count; i++)
                {
                    Console.Error.WriteLine("  - " + failures[i]);
                }
                return 1;
            }

            Console.WriteLine("SELFTEST PASSED: INPUT=" + actualSize + "B, Bindings, Jitter(1..200 CPS), FailClosedSHA256, AppConfig, EmbeddedIcon OK");
            return 0;
        }
    }

    internal static class UiHelpers
    {
        public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = Math.Max(2, radius * 2);
            if (diameter > bounds.Width) diameter = bounds.Width;
            if (diameter > bounds.Height) diameter = bounds.Height;

            Rectangle arc = new Rectangle(bounds.Location, new Size(diameter, diameter));
            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Icon LoadEmbeddedBrandIcon()
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("sctmakro.app.ico"))
                {
                    if (s != null)
                    {
                        return new Icon(s);
                    }
                }
            }
            catch
            {
                // Fallback below
            }
            return CreateFallbackIcon(Color.FromArgb(16, 185, 129));
        }

        public static Bitmap LoadEmbeddedBrandBitmap(int size)
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("sctmakro.logo.png"))
                {
                    if (s != null)
                    {
                        using (Image src = Image.FromStream(s))
                        {
                            Bitmap scaled = new Bitmap(size, size);
                            using (Graphics g = Graphics.FromImage(scaled))
                            {
                                g.SmoothingMode = SmoothingMode.HighQuality;
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                g.Clear(Color.Transparent);
                                g.DrawImage(src, 0, 0, size, size);
                            }
                            return scaled;
                        }
                    }
                }
            }
            catch { }

            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush br = new SolidBrush(Color.FromArgb(16, 185, 129)))
                {
                    g.FillEllipse(br, 2, 2, size - 4, size - 4);
                }
            }
            return bmp;
        }

        public static Icon CreateTrayIconWithBadge(Icon baseIcon, bool active)
        {
            try
            {
                using (Bitmap logo = LoadEmbeddedBrandBitmap(32))
                using (Bitmap bmp = new Bitmap(32, 32))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.Clear(Color.Transparent);
                        g.DrawImage(logo, 0, 0, 32, 32);
                        if (active)
                        {
                            using (SolidBrush ring = new SolidBrush(Color.FromArgb(15, 18, 28)))
                            {
                                g.FillEllipse(ring, 18, 18, 14, 14);
                            }
                            using (SolidBrush dot = new SolidBrush(Color.FromArgb(16, 185, 129)))
                            {
                                g.FillEllipse(dot, 20, 20, 10, 10);
                            }
                        }
                    }
                    IntPtr hIcon = bmp.GetHicon();
                    Icon cloned = (Icon)Icon.FromHandle(hIcon).Clone();
                    DestroyIcon(hIcon);
                    return cloned;
                }
            }
            catch
            {
                return baseIcon != null ? (Icon)baseIcon.Clone() : CreateFallbackIcon(Color.FromArgb(16, 185, 129));
            }
        }

        private static Icon CreateFallbackIcon(Color accentColor)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(20, 24, 36)))
                    {
                        g.FillEllipse(bg, 1, 1, 30, 30);
                    }
                    using (SolidBrush ac = new SolidBrush(accentColor))
                    {
                        g.FillEllipse(ac, 9, 9, 14, 14);
                    }
                }
                IntPtr hIcon = bmp.GetHicon();
                Icon cloned = (Icon)Icon.FromHandle(hIcon).Clone();
                DestroyIcon(hIcon);
                return cloned;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }

    internal sealed class RoundedCardPanel : Panel
    {
        public Color FillColor = Color.FromArgb(22, 27, 40);
        public Color BorderColor = Color.FromArgb(40, 48, 68);
        public int CornerRadius = 10;

        public RoundedCardPanel()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true
            );
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            if (rect.Width <= 4 || rect.Height <= 4) return;

            using (GraphicsPath path = UiHelpers.CreateRoundedRect(rect, CornerRadius))
            {
                using (SolidBrush br = new SolidBrush(FillColor))
                {
                    g.FillPath(br, path);
                }
                using (Pen pen = new Pen(BorderColor, 1f))
                {
                    g.DrawPath(pen, path);
                }
            }
        }
    }

    internal sealed class PillButton : Control
    {
        public Color NormalBackColor = Color.FromArgb(30, 36, 54);
        public Color HoverBackColor = Color.FromArgb(40, 48, 72);
        public Color PressedBackColor = Color.FromArgb(24, 29, 44);
        public Color DisabledBackColor = Color.FromArgb(24, 28, 40);
        public Color NormalBorderColor = Color.FromArgb(51, 61, 86);
        public Color HoverBorderColor = Color.FromArgb(75, 90, 125);
        public Color NormalTextColor = Color.FromArgb(226, 232, 240);
        public Color DisabledTextColor = Color.FromArgb(100, 116, 139);
        public int CornerRadius = 8;

        private bool isHovered;
        private bool isPressed;

        public PillButton(string text)
        {
            Text = text;
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor,
                true
            );
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            isHovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            isHovered = false;
            isPressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                isPressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            isPressed = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            if (rect.Width <= 4 || rect.Height <= 4) return;

            Color bg = !Enabled ? DisabledBackColor : (isPressed ? PressedBackColor : (isHovered ? HoverBackColor : NormalBackColor));
            Color border = !Enabled ? Color.FromArgb(38, 45, 62) : (isHovered ? HoverBorderColor : NormalBorderColor);
            Color fg = Enabled ? NormalTextColor : DisabledTextColor;

            using (GraphicsPath path = UiHelpers.CreateRoundedRect(rect, CornerRadius))
            {
                using (SolidBrush br = new SolidBrush(bg))
                {
                    g.FillPath(br, path);
                }
                using (Pen pen = new Pen(border, 1f))
                {
                    g.DrawPath(pen, path);
                }
            }

            TextRenderer.DrawText(
                g,
                Text,
                Font,
                ClientRectangle,
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
            );
        }
    }

    internal sealed class ModernToggleSwitch : Control
    {
        private bool isChecked;
        private bool isHovered;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked != value)
                {
                    isChecked = value;
                    Invalidate();
                    EventHandler h = CheckedChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        public ModernToggleSwitch()
        {
            Size = new Size(44, 24);
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true
            );
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); isHovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); isHovered = false; Invalidate(); }
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Checked = !Checked;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Rectangle track = new Rectangle(1, 1, ClientSize.Width - 3, ClientSize.Height - 3);
            int radius = track.Height / 2;

            Color trackColor = isChecked
                ? (isHovered ? Color.FromArgb(20, 200, 142) : Color.FromArgb(16, 185, 129))
                : (isHovered ? Color.FromArgb(56, 68, 96) : Color.FromArgb(44, 53, 76));

            using (GraphicsPath path = UiHelpers.CreateRoundedRect(track, radius))
            using (SolidBrush br = new SolidBrush(trackColor))
            {
                g.FillPath(br, path);
            }

            int knobSize = track.Height - 6;
            int knobX = isChecked ? (track.Right - knobSize - 3) : (track.Left + 3);
            int knobY = track.Top + 3;
            using (SolidBrush kb = new SolidBrush(Color.White))
            {
                g.FillEllipse(kb, knobX, knobY, knobSize, knobSize);
            }
        }
    }

    internal sealed class ModernSlider : Control
    {
        private int minVal = 1;
        private int maxVal = 100;
        private int curVal = 15;
        private bool isDragging;
        private bool isHovered;

        public event EventHandler ValueChanged;

        public int Minimum
        {
            get { return minVal; }
            set { minVal = value; Invalidate(); }
        }

        public int Maximum
        {
            get { return maxVal; }
            set { maxVal = value; Invalidate(); }
        }

        public int Value
        {
            get { return curVal; }
            set
            {
                int clamped = Math.Max(minVal, Math.Min(maxVal, value));
                if (curVal != clamped)
                {
                    curVal = clamped;
                    Invalidate();
                }
            }
        }

        public ModernSlider()
        {
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor,
                true
            );
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); isHovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); isHovered = false; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                isDragging = true;
                UpdateFromX(e.X);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (isDragging)
            {
                UpdateFromX(e.X);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            isDragging = false;
        }

        private void UpdateFromX(int x)
        {
            int pad = 10;
            int w = Math.Max(1, ClientSize.Width - pad * 2);
            double ratio = (double)(x - pad) / w;
            if (ratio < 0.0) ratio = 0.0;
            if (ratio > 1.0) ratio = 1.0;
            int next = minVal + (int)Math.Round(ratio * (maxVal - minVal));
            if (next != curVal)
            {
                curVal = next;
                Invalidate();
                EventHandler h = ValueChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int pad = 10;
            int trackH = 6;
            int trackY = (ClientSize.Height - trackH) / 2;
            int trackW = Math.Max(10, ClientSize.Width - pad * 2);
            Rectangle bgRect = new Rectangle(pad, trackY, trackW, trackH);

            using (GraphicsPath bgPath = UiHelpers.CreateRoundedRect(bgRect, 3))
            using (SolidBrush br = new SolidBrush(Color.FromArgb(35, 43, 64)))
            {
                g.FillPath(br, bgPath);
            }

            double ratio = (maxVal > minVal) ? ((double)(curVal - minVal) / (maxVal - minVal)) : 0.0;
            int fillW = Math.Max(6, (int)Math.Round(trackW * ratio));
            Rectangle fillRect = new Rectangle(pad, trackY, fillW, trackH);
            using (GraphicsPath fPath = UiHelpers.CreateRoundedRect(fillRect, 3))
            using (LinearGradientBrush lbr = new LinearGradientBrush(
                new Rectangle(pad, trackY, trackW, trackH),
                Color.FromArgb(16, 185, 129),
                Color.FromArgb(59, 130, 246),
                LinearGradientMode.Horizontal))
            {
                g.FillPath(lbr, fPath);
            }

            int thumbSize = isDragging || isHovered ? 18 : 16;
            int cx = pad + (int)Math.Round(trackW * ratio);
            int cy = ClientSize.Height / 2;

            if (isDragging || isHovered)
            {
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(55, 16, 185, 129)))
                {
                    g.FillEllipse(halo, cx - 13, cy - 13, 26, 26);
                }
            }

            using (SolidBrush tb = new SolidBrush(Color.White))
            using (Pen tp = new Pen(Color.FromArgb(16, 185, 129), 2.4f))
            {
                g.FillEllipse(tb, cx - thumbSize / 2, cy - thumbSize / 2, thumbSize, thumbSize);
                g.DrawEllipse(tp, cx - thumbSize / 2, cy - thumbSize / 2, thumbSize, thumbSize);
            }
        }
    }

    internal sealed class HeroMacroButton : Control
    {
        public bool IsActive;
        public bool IsHoldArmed;
        public bool IsCapturing;

        private bool isHovered;
        private bool isPressed;

        public HeroMacroButton()
        {
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true
            );
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); isHovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); isHovered = false; isPressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { isPressed = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); isPressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int size = Math.Min(ClientSize.Width, ClientSize.Height);
            int pad = Math.Max(6, size / 9);
            Rectangle outer = new Rectangle((ClientSize.Width - size) / 2, (ClientSize.Height - size) / 2, size, size);
            Rectangle inner = new Rectangle(outer.X + pad, outer.Y + pad, outer.Width - pad * 2, outer.Height - pad * 2);

            Color accent;
            Color innerFill;
            Color haloFill;

            if (IsActive)
            {
                accent = Color.FromArgb(16, 185, 129);
                innerFill = isPressed ? Color.FromArgb(14, 90, 68) : (isHovered ? Color.FromArgb(20, 124, 92) : Color.FromArgb(16, 104, 78));
                haloFill = Color.FromArgb(52, 16, 185, 129);
            }
            else if (IsCapturing)
            {
                accent = Color.FromArgb(245, 158, 11);
                innerFill = Color.FromArgb(88, 56, 16);
                haloFill = Color.FromArgb(48, 245, 158, 11);
            }
            else if (IsHoldArmed)
            {
                accent = Color.FromArgb(59, 130, 246);
                innerFill = isPressed ? Color.FromArgb(26, 44, 82) : (isHovered ? Color.FromArgb(34, 56, 102) : Color.FromArgb(28, 46, 84));
                haloFill = Color.FromArgb(42, 59, 130, 246);
            }
            else
            {
                accent = isHovered ? Color.FromArgb(16, 185, 129) : Color.FromArgb(100, 116, 139);
                innerFill = isPressed ? Color.FromArgb(28, 34, 50) : (isHovered ? Color.FromArgb(40, 48, 70) : Color.FromArgb(32, 39, 58));
                haloFill = isHovered ? Color.FromArgb(38, 16, 185, 129) : Color.FromArgb(24, 148, 163, 184);
            }

            using (SolidBrush halo = new SolidBrush(haloFill))
            {
                g.FillEllipse(halo, outer);
            }
            using (SolidBrush fill = new SolidBrush(innerFill))
            {
                g.FillEllipse(fill, inner);
            }
            using (Pen ring = new Pen(accent, 2.4f))
            {
                g.DrawEllipse(ring, inner);
            }

            // Crisp lightning bolt glyph in center
            float cx = inner.X + inner.Width / 2f;
            float cy = inner.Y + inner.Height / 2f;
            float r = inner.Width * 0.28f;
            PointF[] bolt = new PointF[]
            {
                new PointF(cx + r * 0.18f, cy - r * 1.05f),
                new PointF(cx - r * 0.72f, cy + r * 0.12f),
                new PointF(cx - r * 0.05f, cy + r * 0.12f),
                new PointF(cx - r * 0.24f, cy + r * 1.05f),
                new PointF(cx + r * 0.74f, cy - r * 0.16f),
                new PointF(cx + r * 0.06f, cy - r * 0.16f)
            };

            Color glyphColor = IsActive ? Color.White : Color.FromArgb(226, 232, 240);
            using (SolidBrush gb = new SolidBrush(glyphColor))
            {
                g.FillPolygon(gb, bolt);
            }
        }
    }

    internal sealed class MainForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        private readonly SctMakroApplicationContext appContext;
        private readonly float dpiScale;

        private readonly Panel headerPanel;
        private readonly PictureBox headerLogoBox;
        private readonly Label headerTitleLabel;
        private readonly Label headerSubLabel;
        private readonly PillButton hideToTrayButton;
        private readonly PillButton exitAppButton;

        private readonly RoundedCardPanel updateBannerPanel;
        private readonly Label updateBannerTitleLabel;
        private readonly Label updateBannerDescLabel;
        private readonly PillButton updateApplyButton;
        private readonly PillButton updateDismissButton;

        private readonly RoundedCardPanel heroCardPanel;
        private readonly HeroMacroButton heroPowerButton;
        private readonly Label heroStatusLabel;
        private readonly Label heroSummaryLabel;
        private readonly Label heroTelemetryLabel;

        private readonly RoundedCardPanel bindingCardPanel;
        private readonly Label hotkeyTitleLabel;
        private readonly Label hotkeySubLabel;
        private readonly PillButton hotkeyBindButton;

        private readonly Label targetTitleLabel;
        private readonly Label targetSubLabel;
        private readonly PillButton targetBindButton;
        private readonly List<PillButton> targetPresetButtons = new List<PillButton>();
        private readonly List<InputBinding> targetPresets = new List<InputBinding>();

        private readonly Label modeTitleLabel;
        private readonly PillButton toggleModeButton;
        private readonly PillButton holdModeButton;

        private readonly RoundedCardPanel speedCardPanel;
        private readonly Label cpsTitleLabel;
        private readonly Label cpsIntervalLabel;
        private readonly PillButton cpsMinusButton;
        private readonly TextBox cpsTextBox;
        private readonly PillButton cpsPlusButton;
        private readonly ModernSlider cpsSlider;
        private readonly List<PillButton> cpsPresetButtons = new List<PillButton>();
        private readonly int[] cpsPresetValues = new int[] { 5, 10, 15, 20, 30, 50, 100 };

        private readonly Label jitterTitleLabel;
        private readonly Label jitterSubLabel;
        private readonly ModernToggleSwitch jitterToggle;

        private readonly RoundedCardPanel optionsCardPanel;
        private readonly Label aotTitleLabel;
        private readonly ModernToggleSwitch aotToggle;
        private readonly Label soundTitleLabel;
        private readonly ModernToggleSwitch soundToggle;

        private readonly PillButton checkUpdateButton;
        private readonly PillButton adminModeButton;
        private readonly PillButton resetStatsButton;
        private readonly Label footerHintLabel;

        private bool suppressUiEvents;
        private bool dwmRoundedApplied;
        private bool hasUpdateBanner;

        public MainForm(SctMakroApplicationContext context, Icon brandIcon)
        {
            appContext = context;

            using (Graphics g = CreateGraphics())
            {
                dpiScale = Math.Max(1f, g.DpiX / 96f);
            }

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true
            );

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            Text = Program.APP_NAME;
            BackColor = Color.FromArgb(15, 18, 28);
            ForeColor = Color.FromArgb(230, 232, 240);
            Font = new Font("Segoe UI", 9.0f);
            ClientSize = new Size(S(448), S(620));

            if (brandIcon != null) Icon = brandIcon;

            // 1. Custom Top Header (Draggable)
            headerPanel = new Panel();
            headerPanel.BackColor = Color.FromArgb(20, 24, 38);
            headerPanel.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(35, 42, 62), 1f))
                {
                    e.Graphics.DrawLine(pen, 0, headerPanel.Height - 1, headerPanel.Width, headerPanel.Height - 1);
                }
            };
            headerPanel.MouseDown += OnHeaderMouseDown;

            headerLogoBox = new PictureBox();
            headerLogoBox.SizeMode = PictureBoxSizeMode.Zoom;
            headerLogoBox.BackColor = Color.Transparent;
            headerLogoBox.Image = UiHelpers.LoadEmbeddedBrandBitmap(S(32));
            headerLogoBox.MouseDown += OnHeaderMouseDown;

            headerTitleLabel = new Label();
            headerTitleLabel.Text = Program.APP_NAME;
            headerTitleLabel.Font = new Font("Segoe UI", 11.2f, FontStyle.Bold);
            headerTitleLabel.ForeColor = Color.White;
            headerTitleLabel.AutoSize = true;
            headerTitleLabel.MouseDown += OnHeaderMouseDown;

            headerSubLabel = new Label();
            headerSubLabel.Text = string.Format("Tuş & Tıklama Makrosu • v{0}", Program.APP_VERSION);
            headerSubLabel.UseMnemonic = false;
            headerSubLabel.Font = new Font("Segoe UI", 7.6f);
            headerSubLabel.ForeColor = Color.FromArgb(148, 163, 184);
            headerSubLabel.AutoSize = true;
            headerSubLabel.MouseDown += OnHeaderMouseDown;

            hideToTrayButton = new PillButton("Tepsiye Gizle");
            hideToTrayButton.Font = new Font("Segoe UI", 8.0f);
            hideToTrayButton.Click += delegate { appContext.HideWindowToTray(); };

            exitAppButton = new PillButton("Kapatıp Çık");
            exitAppButton.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            exitAppButton.NormalBackColor = Color.FromArgb(58, 22, 28);
            exitAppButton.HoverBackColor = Color.FromArgb(92, 30, 38);
            exitAppButton.PressedBackColor = Color.FromArgb(75, 22, 28);
            exitAppButton.NormalBorderColor = Color.FromArgb(115, 38, 48);
            exitAppButton.HoverBorderColor = Color.FromArgb(165, 52, 64);
            exitAppButton.NormalTextColor = Color.FromArgb(254, 202, 202);
            exitAppButton.Click += delegate { appContext.ExitApplication(); };

            headerPanel.Controls.Add(headerLogoBox);
            headerPanel.Controls.Add(headerTitleLabel);
            headerPanel.Controls.Add(headerSubLabel);
            headerPanel.Controls.Add(hideToTrayButton);
            headerPanel.Controls.Add(exitAppButton);
            Controls.Add(headerPanel);

            // 2. Conditional GitHub Update Banner (exact DPI indigo palette)
            updateBannerPanel = new RoundedCardPanel();
            updateBannerPanel.BackColor = BackColor;
            updateBannerPanel.FillColor = Color.FromArgb(30, 27, 75);
            updateBannerPanel.BorderColor = Color.FromArgb(99, 102, 241);
            updateBannerPanel.CornerRadius = S(10);
            updateBannerPanel.Visible = false;

            updateBannerTitleLabel = new Label();
            updateBannerTitleLabel.Font = new Font("Segoe UI", 8.8f, FontStyle.Bold);
            updateBannerTitleLabel.ForeColor = Color.FromArgb(224, 231, 255);
            updateBannerTitleLabel.BackColor = Color.Transparent;
            updateBannerTitleLabel.AutoEllipsis = true;

            updateBannerDescLabel = new Label();
            updateBannerDescLabel.Font = new Font("Segoe UI", 7.6f);
            updateBannerDescLabel.ForeColor = Color.FromArgb(199, 210, 254);
            updateBannerDescLabel.BackColor = Color.Transparent;
            updateBannerDescLabel.AutoEllipsis = true;

            updateApplyButton = new PillButton("Şimdi Güncelle");
            updateApplyButton.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            updateApplyButton.NormalBackColor = Color.FromArgb(79, 70, 229);
            updateApplyButton.HoverBackColor = Color.FromArgb(99, 102, 241);
            updateApplyButton.PressedBackColor = Color.FromArgb(67, 56, 202);
            updateApplyButton.NormalBorderColor = Color.FromArgb(129, 140, 248);
            updateApplyButton.HoverBorderColor = Color.FromArgb(165, 180, 252);
            updateApplyButton.NormalTextColor = Color.White;
            updateApplyButton.Click += delegate { appContext.ApplyPendingUpdateAsync(); };

            updateDismissButton = new PillButton("×");
            updateDismissButton.Font = new Font("Segoe UI", 9.0f, FontStyle.Bold);
            updateDismissButton.NormalBackColor = Color.FromArgb(40, 36, 94);
            updateDismissButton.HoverBackColor = Color.FromArgb(55, 48, 122);
            updateDismissButton.NormalBorderColor = Color.FromArgb(79, 70, 229);
            updateDismissButton.NormalTextColor = Color.FromArgb(199, 210, 254);
            updateDismissButton.Click += delegate { HideUpdateBanner(); };

            updateBannerPanel.Controls.Add(updateBannerTitleLabel);
            updateBannerPanel.Controls.Add(updateBannerDescLabel);
            updateBannerPanel.Controls.Add(updateApplyButton);
            updateBannerPanel.Controls.Add(updateDismissButton);
            Controls.Add(updateBannerPanel);

            // 3. Hero Status Card
            heroCardPanel = new RoundedCardPanel();
            heroCardPanel.BackColor = BackColor;
            heroCardPanel.FillColor = Color.FromArgb(20, 25, 38);
            heroCardPanel.BorderColor = Color.FromArgb(40, 48, 68);
            heroCardPanel.CornerRadius = S(12);

            heroPowerButton = new HeroMacroButton();
            heroPowerButton.Click += delegate { appContext.OnHeroButtonClicked(); };

            heroStatusLabel = new Label();
            heroStatusLabel.Font = new Font("Segoe UI", 12.0f, FontStyle.Bold);
            heroStatusLabel.ForeColor = Color.White;
            heroStatusLabel.BackColor = Color.Transparent;

            heroSummaryLabel = new Label();
            heroSummaryLabel.Font = new Font("Segoe UI", 8.6f);
            heroSummaryLabel.ForeColor = Color.FromArgb(167, 243, 208);
            heroSummaryLabel.BackColor = Color.Transparent;
            heroSummaryLabel.AutoEllipsis = true;

            heroTelemetryLabel = new Label();
            heroTelemetryLabel.Font = new Font("Segoe UI", 7.9f);
            heroTelemetryLabel.ForeColor = Color.FromArgb(148, 163, 184);
            heroTelemetryLabel.BackColor = Color.Transparent;

            heroCardPanel.Controls.Add(heroPowerButton);
            heroCardPanel.Controls.Add(heroStatusLabel);
            heroCardPanel.Controls.Add(heroSummaryLabel);
            heroCardPanel.Controls.Add(heroTelemetryLabel);
            Controls.Add(heroCardPanel);

            // 4. Keybinding & Mode Card
            bindingCardPanel = new RoundedCardPanel();
            bindingCardPanel.BackColor = BackColor;
            bindingCardPanel.CornerRadius = S(10);

            hotkeyTitleLabel = CreateSectionLabel("Aç / Kapa Kısayolu", 9.0f, FontStyle.Bold, Color.FromArgb(241, 245, 249));
            hotkeySubLabel = CreateSectionLabel("Oyun içi & masaüstü global tetikleyici", 7.6f, FontStyle.Regular, Color.FromArgb(148, 163, 184));
            hotkeyBindButton = new PillButton("F6");
            hotkeyBindButton.Font = new Font("Segoe UI", 8.8f, FontStyle.Bold);
            hotkeyBindButton.Click += delegate { appContext.StartCapture(CaptureMode.Hotkey); };

            targetTitleLabel = CreateSectionLabel("Hedef Tuş (Basılacak)", 9.0f, FontStyle.Bold, Color.FromArgb(241, 245, 249));
            targetSubLabel = CreateSectionLabel("Makronun basacağı fare veya klavye tuşu", 7.6f, FontStyle.Regular, Color.FromArgb(148, 163, 184));
            targetBindButton = new PillButton("Sol Tık");
            targetBindButton.Font = new Font("Segoe UI", 8.8f, FontStyle.Bold);
            targetBindButton.Click += delegate { appContext.StartCapture(CaptureMode.TargetKey); };

            bindingCardPanel.Controls.Add(hotkeyTitleLabel);
            bindingCardPanel.Controls.Add(hotkeySubLabel);
            bindingCardPanel.Controls.Add(hotkeyBindButton);
            bindingCardPanel.Controls.Add(targetTitleLabel);
            bindingCardPanel.Controls.Add(targetSubLabel);
            bindingCardPanel.Controls.Add(targetBindButton);

            // Quick Target Presets
            targetPresets.Add(InputBinding.Mouse(MouseButtonCode.Left));
            targetPresets.Add(InputBinding.Mouse(MouseButtonCode.Right));
            targetPresets.Add(InputBinding.Mouse(MouseButtonCode.Middle));
            targetPresets.Add(InputBinding.Key(0x20)); // Space
            targetPresets.Add(InputBinding.Key(0x45)); // E
            string[] presetLabels = new string[] { "Sol Tık", "Sağ Tık", "Orta Tık", "Space", "E" };
            for (int i = 0; i < targetPresets.Count; i++)
            {
                InputBinding capturedPreset = targetPresets[i];
                PillButton pb = new PillButton(presetLabels[i]);
                pb.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
                pb.CornerRadius = 6;
                pb.Click += delegate { appContext.SetTargetKey(capturedPreset); };
                targetPresetButtons.Add(pb);
                bindingCardPanel.Controls.Add(pb);
            }

            modeTitleLabel = CreateSectionLabel("Çalışma Modu", 8.6f, FontStyle.Bold, Color.FromArgb(203, 213, 225));
            toggleModeButton = new PillButton("Aç / Kapa (Toggle)");
            toggleModeButton.Font = new Font("Segoe UI", 8.3f, FontStyle.Bold);
            toggleModeButton.Click += delegate { appContext.SetTriggerMode(MacroTriggerMode.Toggle); };

            holdModeButton = new PillButton("Basılı Tut (Hold)");
            holdModeButton.Font = new Font("Segoe UI", 8.3f, FontStyle.Bold);
            holdModeButton.Click += delegate { appContext.SetTriggerMode(MacroTriggerMode.Hold); };

            bindingCardPanel.Controls.Add(modeTitleLabel);
            bindingCardPanel.Controls.Add(toggleModeButton);
            bindingCardPanel.Controls.Add(holdModeButton);
            Controls.Add(bindingCardPanel);

            // 5. CPS & Jitter Card
            speedCardPanel = new RoundedCardPanel();
            speedCardPanel.BackColor = BackColor;
            speedCardPanel.CornerRadius = S(10);

            cpsTitleLabel = CreateSectionLabel("Tıklama Hızı (CPS)", 9.0f, FontStyle.Bold, Color.FromArgb(241, 245, 249));
            cpsIntervalLabel = CreateSectionLabel("66.7 ms aralık", 7.8f, FontStyle.Regular, Color.FromArgb(148, 163, 184));

            cpsMinusButton = new PillButton("−");
            cpsMinusButton.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            cpsMinusButton.CornerRadius = 6;
            cpsMinusButton.Click += delegate { appContext.StepCps(-1); };

            cpsTextBox = new TextBox();
            cpsTextBox.BackColor = Color.FromArgb(15, 18, 28);
            cpsTextBox.ForeColor = Color.FromArgb(52, 211, 153);
            cpsTextBox.BorderStyle = BorderStyle.FixedSingle;
            cpsTextBox.Font = new Font("Segoe UI", 9.6f, FontStyle.Bold);
            cpsTextBox.TextAlign = HorizontalAlignment.Center;
            cpsTextBox.Leave += delegate { ApplyCpsFromTextBox(); };
            cpsTextBox.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    ApplyCpsFromTextBox();
                    e.SuppressKeyPress = true;
                }
            };

            cpsPlusButton = new PillButton("+");
            cpsPlusButton.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            cpsPlusButton.CornerRadius = 6;
            cpsPlusButton.Click += delegate { appContext.StepCps(1); };

            cpsSlider = new ModernSlider();
            cpsSlider.Minimum = 1;
            cpsSlider.Maximum = 100;
            cpsSlider.ValueChanged += delegate
            {
                if (suppressUiEvents) return;
                appContext.SetCps(cpsSlider.Value);
            };

            speedCardPanel.Controls.Add(cpsTitleLabel);
            speedCardPanel.Controls.Add(cpsIntervalLabel);
            speedCardPanel.Controls.Add(cpsMinusButton);
            speedCardPanel.Controls.Add(cpsTextBox);
            speedCardPanel.Controls.Add(cpsPlusButton);
            speedCardPanel.Controls.Add(cpsSlider);

            for (int i = 0; i < cpsPresetValues.Length; i++)
            {
                int val = cpsPresetValues[i];
                PillButton cb = new PillButton(val.ToString(CultureInfo.InvariantCulture));
                cb.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
                cb.CornerRadius = 6;
                cb.Click += delegate { appContext.SetCps(val); };
                cpsPresetButtons.Add(cb);
                speedCardPanel.Controls.Add(cb);
            }

            jitterTitleLabel = CreateSectionLabel("İnsanlaştırılmış Ritim (Jitter ±%15)", 8.8f, FontStyle.Bold, Color.FromArgb(241, 245, 249));
            jitterSubLabel = CreateSectionLabel("Doğal hız dalgalanması ve gerçekçi basılı tutma süresi", 7.5f, FontStyle.Regular, Color.FromArgb(148, 163, 184));
            jitterToggle = new ModernToggleSwitch();
            jitterToggle.CheckedChanged += delegate
            {
                if (suppressUiEvents) return;
                appContext.SetJitterEnabled(jitterToggle.Checked);
            };

            speedCardPanel.Controls.Add(jitterTitleLabel);
            speedCardPanel.Controls.Add(jitterSubLabel);
            speedCardPanel.Controls.Add(jitterToggle);
            Controls.Add(speedCardPanel);

            // 6. Options & Tools Card
            optionsCardPanel = new RoundedCardPanel();
            optionsCardPanel.BackColor = BackColor;
            optionsCardPanel.CornerRadius = S(10);

            aotTitleLabel = CreateSectionLabel("Her Zaman Üstte", 8.4f, FontStyle.Regular, Color.FromArgb(226, 232, 240));
            aotToggle = new ModernToggleSwitch();
            aotToggle.CheckedChanged += delegate
            {
                if (suppressUiEvents) return;
                appContext.SetAlwaysOnTop(aotToggle.Checked);
            };

            soundTitleLabel = CreateSectionLabel("Aç / Kapa Sesi", 8.4f, FontStyle.Regular, Color.FromArgb(226, 232, 240));
            soundToggle = new ModernToggleSwitch();
            soundToggle.CheckedChanged += delegate
            {
                if (suppressUiEvents) return;
                appContext.SetSoundFeedback(soundToggle.Checked);
            };

            checkUpdateButton = new PillButton("Güncelleme Denetle");
            checkUpdateButton.Font = new Font("Segoe UI", 7.9f, FontStyle.Bold);
            checkUpdateButton.Click += delegate { appContext.CheckForUpdatesManualAsync(); };

            bool isAdmin = Program.IsRunningAsAdministrator();
            adminModeButton = new PillButton(isAdmin ? "Yönetici ✓" : "Yönetici Modu");
            adminModeButton.Font = new Font("Segoe UI", 7.9f, FontStyle.Bold);
            if (isAdmin)
            {
                adminModeButton.NormalBackColor = Color.FromArgb(15, 39, 34);
                adminModeButton.HoverBackColor = Color.FromArgb(19, 48, 42);
                adminModeButton.NormalBorderColor = Color.FromArgb(16, 185, 129);
                adminModeButton.NormalTextColor = Color.FromArgb(167, 243, 208);
            }
            adminModeButton.Click += delegate
            {
                if (!Program.IsRunningAsAdministrator())
                {
                    appContext.RestartAsAdministrator();
                }
            };

            resetStatsButton = new PillButton("Sayacı Sıfırla");
            resetStatsButton.Font = new Font("Segoe UI", 7.9f);
            resetStatsButton.Click += delegate { appContext.ResetStats(); };

            optionsCardPanel.Controls.Add(aotTitleLabel);
            optionsCardPanel.Controls.Add(aotToggle);
            optionsCardPanel.Controls.Add(soundTitleLabel);
            optionsCardPanel.Controls.Add(soundToggle);
            optionsCardPanel.Controls.Add(checkUpdateButton);
            optionsCardPanel.Controls.Add(adminModeButton);
            optionsCardPanel.Controls.Add(resetStatsButton);
            Controls.Add(optionsCardPanel);

            footerHintLabel = new Label();
            footerHintLabel.Text = "Acil Durdurma: Ctrl + Shift + Esc  •  GitHub: " + Program.GITHUB_REPO;
            footerHintLabel.Font = new Font("Segoe UI", 7.4f);
            footerHintLabel.ForeColor = Color.FromArgb(100, 116, 139);
            footerHintLabel.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(footerHintLabel);

            LayoutAllControls();
        }

        private int S(int px)
        {
            return (int)Math.Round(px * dpiScale);
        }

        private static Label CreateSectionLabel(string text, float sizePt, FontStyle style, Color color)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.UseMnemonic = false;
            lbl.Font = new Font("Segoe UI", sizePt, style);
            lbl.ForeColor = color;
            lbl.BackColor = Color.Transparent;
            lbl.AutoSize = true;
            return lbl;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int darkMode = 1;
                DwmSetWindowAttribute(Handle, 20, ref darkMode, sizeof(int));
                int roundPref = 2; // DWMWCP_ROUND
                int res = DwmSetWindowAttribute(Handle, 33, ref roundPref, sizeof(int));
                dwmRoundedApplied = (res == 0);
                int borderColorRef = 0x00443028; // BGR for #283044
                DwmSetWindowAttribute(Handle, 34, ref borderColorRef, sizeof(int));
            }
            catch
            {
                dwmRoundedApplied = false;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!dwmRoundedApplied)
            {
                using (Pen borderPen = new Pen(Color.FromArgb(40, 48, 68), 1f))
                {
                    e.Graphics.DrawRectangle(borderPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                appContext.HideWindowToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        private void OnHeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, 0x2, 0);
            }
        }

        private void ApplyCpsFromTextBox()
        {
            if (suppressUiEvents) return;
            string raw = (cpsTextBox.Text ?? string.Empty).Trim().Replace(',', '.');
            double parsed;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
            {
                appContext.SetCps(parsed);
            }
            else
            {
                appContext.RefreshUi();
            }
        }

        public void ShowUpdateBanner(string version, string notes)
        {
            hasUpdateBanner = true;
            updateBannerTitleLabel.Text = string.Format("Yeni Sürüm Hazır: v{0}", version);
            updateBannerDescLabel.Text = string.IsNullOrEmpty(notes) ? "GitHub'dan yerel csc.exe ile güncellenir" : notes;
            updateApplyButton.Text = "Şimdi Güncelle";
            updateApplyButton.Enabled = true;
            updateBannerPanel.Visible = true;
            LayoutAllControls();
        }

        public void SetUpdateProgress(string statusText, bool busy)
        {
            updateBannerDescLabel.Text = statusText;
            updateApplyButton.Enabled = !busy;
            updateApplyButton.Text = busy ? "Güncelleniyor..." : "Şimdi Güncelle";
        }

        public void HideUpdateBanner()
        {
            hasUpdateBanner = false;
            updateBannerPanel.Visible = false;
            LayoutAllControls();
        }

        public void SetCheckUpdateButtonState(string text, bool enabled)
        {
            checkUpdateButton.Text = text;
            checkUpdateButton.Enabled = enabled;
        }

        public void SyncState(
            AppConfig cfg,
            bool isRunning,
            CaptureMode captureMode,
            double actualCps,
            long totalClicks)
        {
            suppressUiEvents = true;
            try
            {
                TopMost = cfg.AlwaysOnTop;

                // Hero Card
                heroPowerButton.IsActive = isRunning;
                heroPowerButton.IsCapturing = (captureMode != CaptureMode.None);
                heroPowerButton.IsHoldArmed = (!isRunning && cfg.TriggerMode == MacroTriggerMode.Hold);
                heroPowerButton.Invalidate();

                if (isRunning)
                {
                    heroCardPanel.FillColor = Color.FromArgb(14, 34, 30);
                    heroCardPanel.BorderColor = Color.FromArgb(16, 185, 129);
                    heroStatusLabel.Text = "MAKRO AKTİF";
                    heroStatusLabel.ForeColor = Color.FromArgb(52, 211, 153);
                }
                else if (captureMode != CaptureMode.None)
                {
                    heroCardPanel.FillColor = Color.FromArgb(36, 28, 16);
                    heroCardPanel.BorderColor = Color.FromArgb(245, 158, 11);
                    heroStatusLabel.Text = captureMode == CaptureMode.Hotkey ? "KISAYOL TUŞU BEKLENİYOR..." : "HEDEF TUŞ BEKLENİYOR...";
                    heroStatusLabel.ForeColor = Color.FromArgb(251, 191, 36);
                }
                else
                {
                    heroCardPanel.FillColor = Color.FromArgb(20, 25, 38);
                    heroCardPanel.BorderColor = Color.FromArgb(40, 48, 68);
                    heroStatusLabel.Text = cfg.TriggerMode == MacroTriggerMode.Hold ? "BASILI TUT HAZIR" : "HAZIR — BEKLİYOR";
                    heroStatusLabel.ForeColor = Color.White;
                }
                heroCardPanel.Invalidate();

                string modeStr = cfg.TriggerMode == MacroTriggerMode.Hold ? "Basılı Tut" : "Aç/Kapa";
                string jitStr = cfg.JitterEnabled ? string.Format(" • Jitter ±%{0}", cfg.JitterPercent) : "";
                heroSummaryLabel.Text = string.Format(
                    "{0} ({1})  →  {2}  •  {3:0.#} CPS{4}",
                    cfg.Hotkey.GetDisplayName(),
                    modeStr,
                    cfg.TargetKey.GetDisplayName(),
                    cfg.Cps,
                    jitStr
                );

                heroTelemetryLabel.Text = string.Format(
                    "Canlı Hız: {0:0.0} CPS   •   Oturum Toplamı: {1:N0} basım",
                    actualCps,
                    totalClicks
                );

                // Hotkey & Target Key buttons
                if (captureMode == CaptureMode.Hotkey)
                {
                    hotkeyBindButton.Text = "Tuşa basın (ESC iptal)";
                    StyleCaptureButton(hotkeyBindButton, true);
                }
                else
                {
                    hotkeyBindButton.Text = cfg.Hotkey.GetDisplayName();
                    StyleCaptureButton(hotkeyBindButton, false);
                }

                if (captureMode == CaptureMode.TargetKey)
                {
                    targetBindButton.Text = "Tuşa/Fareye basın...";
                    StyleCaptureButton(targetBindButton, true);
                }
                else
                {
                    targetBindButton.Text = cfg.TargetKey.GetDisplayName();
                    StyleCaptureButton(targetBindButton, false);
                }

                // Target preset highlight
                for (int i = 0; i < targetPresetButtons.Count; i++)
                {
                    bool selected = cfg.TargetKey.Matches(targetPresets[i]);
                    StyleSelectablePill(targetPresetButtons[i], selected);
                }

                // Trigger mode pills
                StyleSelectablePill(toggleModeButton, cfg.TriggerMode == MacroTriggerMode.Toggle);
                StyleSelectablePill(holdModeButton, cfg.TriggerMode == MacroTriggerMode.Hold);

                // CPS controls
                double intervalMs = 1000.0 / Math.Max(1.0, cfg.Cps);
                cpsIntervalLabel.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} ms aralık", intervalMs);
                if (!cpsTextBox.Focused)
                {
                    cpsTextBox.Text = cfg.Cps.ToString("0.#", CultureInfo.InvariantCulture);
                }
                cpsSlider.Value = Math.Max(1, Math.Min(100, (int)Math.Round(cfg.Cps)));

                for (int i = 0; i < cpsPresetButtons.Count; i++)
                {
                    bool selected = Math.Abs(cfg.Cps - cpsPresetValues[i]) < 0.05;
                    StyleSelectablePill(cpsPresetButtons[i], selected);
                }

                jitterToggle.Checked = cfg.JitterEnabled;
                aotToggle.Checked = cfg.AlwaysOnTop;
                soundToggle.Checked = cfg.SoundFeedback;
            }
            finally
            {
                suppressUiEvents = false;
            }
        }

        private static void StyleCaptureButton(PillButton btn, bool capturing)
        {
            if (capturing)
            {
                btn.NormalBackColor = Color.FromArgb(88, 56, 16);
                btn.HoverBackColor = Color.FromArgb(108, 68, 20);
                btn.NormalBorderColor = Color.FromArgb(245, 158, 11);
                btn.HoverBorderColor = Color.FromArgb(251, 191, 36);
                btn.NormalTextColor = Color.FromArgb(254, 243, 199);
            }
            else
            {
                btn.NormalBackColor = Color.FromArgb(30, 38, 58);
                btn.HoverBackColor = Color.FromArgb(40, 50, 76);
                btn.NormalBorderColor = Color.FromArgb(59, 130, 246);
                btn.HoverBorderColor = Color.FromArgb(96, 165, 250);
                btn.NormalTextColor = Color.White;
            }
            btn.Invalidate();
        }

        private static void StyleSelectablePill(PillButton btn, bool selected)
        {
            if (selected)
            {
                btn.NormalBackColor = Color.FromArgb(15, 42, 36);
                btn.HoverBackColor = Color.FromArgb(19, 54, 46);
                btn.NormalBorderColor = Color.FromArgb(16, 185, 129);
                btn.HoverBorderColor = Color.FromArgb(52, 211, 153);
                btn.NormalTextColor = Color.FromArgb(167, 243, 208);
            }
            else
            {
                btn.NormalBackColor = Color.FromArgb(26, 32, 48);
                btn.HoverBackColor = Color.FromArgb(36, 44, 66);
                btn.NormalBorderColor = Color.FromArgb(46, 56, 80);
                btn.HoverBorderColor = Color.FromArgb(71, 85, 114);
                btn.NormalTextColor = Color.FromArgb(186, 198, 216);
            }
            btn.Invalidate();
        }

        private void LayoutAllControls()
        {
            int w = S(448);
            int pad = S(16);
            int cardW = w - pad * 2;

            // Header
            int hdrH = S(58);
            headerPanel.SetBounds(0, 0, w, hdrH);
            headerLogoBox.SetBounds(pad, S(13), S(32), S(32));
            headerTitleLabel.Location = new Point(pad + S(40), S(10));
            headerSubLabel.Location = new Point(pad + S(41), S(32));

            int exitW = S(84);
            int trayW = S(90);
            int btnH = S(28);
            exitAppButton.SetBounds(w - pad - exitW, S(15), exitW, btnH);
            hideToTrayButton.SetBounds(exitAppButton.Left - S(8) - trayW, S(15), trayW, btnH);

            int y = hdrH + S(12);

            // Optional Update Banner
            if (hasUpdateBanner)
            {
                int banH = S(62);
                updateBannerPanel.SetBounds(pad, y, cardW, banH);
                int dismissW = S(26);
                int applyW = S(104);
                updateDismissButton.SetBounds(cardW - S(10) - dismissW, S(17), dismissW, S(28));
                updateApplyButton.SetBounds(updateDismissButton.Left - S(6) - applyW, S(17), applyW, S(28));
                int textW = updateApplyButton.Left - S(20);
                updateBannerTitleLabel.SetBounds(S(12), S(11), textW, S(20));
                updateBannerDescLabel.SetBounds(S(12), S(32), textW, S(18));
                y += banH + S(10);
            }

            // Hero Card
            int heroH = S(96);
            heroCardPanel.SetBounds(pad, y, cardW, heroH);
            int heroBtnSize = S(66);
            heroPowerButton.SetBounds(S(14), (heroH - heroBtnSize) / 2, heroBtnSize, heroBtnSize);
            int hx = heroPowerButton.Right + S(14);
            int hw = cardW - hx - S(12);
            heroStatusLabel.SetBounds(hx, S(14), hw, S(24));
            heroSummaryLabel.SetBounds(hx, S(42), hw, S(20));
            heroTelemetryLabel.SetBounds(hx, S(64), hw, S(18));
            y += heroH + S(10);

            // Keybinding & Mode Card
            int bindH = S(208);
            bindingCardPanel.SetBounds(pad, y, cardW, bindH);

            int bindBtnW = S(136);
            int bindBtnH = S(34);
            hotkeyTitleLabel.Location = new Point(S(14), S(14));
            hotkeySubLabel.Location = new Point(S(14), S(34));
            hotkeyBindButton.SetBounds(cardW - S(14) - bindBtnW, S(14), bindBtnW, bindBtnH);

            targetTitleLabel.Location = new Point(S(14), S(64));
            targetSubLabel.Location = new Point(S(14), S(84));
            targetBindButton.SetBounds(cardW - S(14) - bindBtnW, S(64), bindBtnW, bindBtnH);

            // Target preset strip
            int pGap = S(6);
            int pCount = targetPresetButtons.Count;
            int pW = (cardW - S(28) - pGap * (pCount - 1)) / pCount;
            for (int i = 0; i < pCount; i++)
            {
                targetPresetButtons[i].SetBounds(S(14) + i * (pW + pGap), S(108), pW, S(26));
            }

            // Mode selector
            modeTitleLabel.Location = new Point(S(14), S(145));
            int modeW = (cardW - S(28) - S(8)) / 2;
            toggleModeButton.SetBounds(S(14), S(167), modeW, S(30));
            holdModeButton.SetBounds(toggleModeButton.Right + S(8), S(167), modeW, S(30));
            y += bindH + S(10);

            // Speed & Jitter Card
            int speedH = S(172);
            speedCardPanel.SetBounds(pad, y, cardW, speedH);
            cpsTitleLabel.Location = new Point(S(14), S(14));
            cpsIntervalLabel.Location = new Point(S(14), S(34));

            int pmW = S(28);
            int tbW = S(58);
            cpsPlusButton.SetBounds(cardW - S(14) - pmW, S(15), pmW, S(28));
            cpsTextBox.SetBounds(cpsPlusButton.Left - S(5) - tbW, S(16), tbW, S(26));
            cpsMinusButton.SetBounds(cpsTextBox.Left - S(5) - pmW, S(15), pmW, S(28));

            cpsSlider.SetBounds(S(10), S(54), cardW - S(20), S(26));

            int cGap = S(6);
            int cCount = cpsPresetButtons.Count;
            int cW = (cardW - S(28) - cGap * (cCount - 1)) / cCount;
            for (int i = 0; i < cCount; i++)
            {
                cpsPresetButtons[i].SetBounds(S(14) + i * (cW + cGap), S(86), cW, S(24));
            }

            jitterTitleLabel.Location = new Point(S(14), S(124));
            jitterSubLabel.Location = new Point(S(14), S(144));
            jitterToggle.SetBounds(cardW - S(14) - S(44), S(130), S(44), S(24));
            y += speedH + S(10);

            // Options & Tools Card
            int optH = S(92);
            optionsCardPanel.SetBounds(pad, y, cardW, optH);

            int halfW = cardW / 2;
            aotTitleLabel.Location = new Point(S(14), S(16));
            aotToggle.SetBounds(halfW - S(56), S(13), S(44), S(24));

            soundTitleLabel.Location = new Point(halfW + S(10), S(16));
            soundToggle.SetBounds(cardW - S(14) - S(44), S(13), S(44), S(24));

            int uGap = S(8);
            int uW = (cardW - S(28) - uGap * 2) / 3;
            checkUpdateButton.SetBounds(S(14), S(50), uW, S(30));
            adminModeButton.SetBounds(checkUpdateButton.Right + uGap, S(50), uW, S(30));
            resetStatsButton.SetBounds(adminModeButton.Right + uGap, S(50), uW, S(30));
            y += optH + S(8);

            footerHintLabel.SetBounds(pad, y, cardW, S(18));
            y += S(26);

            ClientSize = new Size(w, y);
        }
    }

    internal sealed class SctMakroApplicationContext : ApplicationContext
    {
        private readonly AppConfig config;
        private readonly MacroEngine engine;
        private readonly GlobalInputHook hook;
        private readonly Icon baseBrandIcon;
        private readonly NotifyIcon trayIcon;
        private readonly ToolStripMenuItem trayToggleItem;
        private readonly MainForm mainForm;
        private readonly System.Windows.Forms.Timer uiRefreshTimer;
        private readonly System.Windows.Forms.Timer autoUpdateTimer;
        private readonly EventWaitHandle wakeEvent;
        private readonly Thread wakeThread;

        private volatile bool exiting;
        private UpdateCheckResult pendingUpdate;
        private bool isCheckingUpdate;
        private bool isApplyingUpdate;

        public SctMakroApplicationContext(bool startMinimized, bool updatedRelaunch, EventWaitHandle showEvent)
        {
            wakeEvent = showEvent;
            config = AppConfig.Load();
            baseBrandIcon = UiHelpers.LoadEmbeddedBrandIcon();

            engine = new MacroEngine();
            engine.Configure(config.TargetKey, config.Cps, config.JitterEnabled, config.JitterPercent);
            engine.RunningStateChanged += OnEngineStateChanged;

            hook = new GlobalInputHook();
            hook.ConfigureHotkey(config.Hotkey, config.TriggerMode);
            hook.HotkeyTogglePressed += OnHotkeyTogglePressed;
            hook.HotkeyHoldChanged += OnHotkeyHoldChanged;
            hook.PanicStopTriggered += OnPanicStopTriggered;
            hook.CaptureCompleted += OnCaptureCompleted;
            hook.CaptureCancelled += OnCaptureCancelled;
            hook.Install();

            mainForm = new MainForm(this, baseBrandIcon);

            // System Tray setup
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem showItem = new ToolStripMenuItem("Pencereyi Göster / Gizle");
            showItem.Click += delegate { ToggleMainWindowVisibility(); };

            trayToggleItem = new ToolStripMenuItem("Makroyu Başlat");
            trayToggleItem.Click += delegate { OnHeroButtonClicked(); };

            ToolStripMenuItem updItem = new ToolStripMenuItem("Güncelleme Denetle");
            updItem.Click += delegate { ShowWindow(); CheckForUpdatesManualAsync(); };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("Kapatıp Çık");
            exitItem.Click += delegate { ExitApplication(); };

            menu.Items.Add(showItem);
            menu.Items.Add(trayToggleItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(updItem);
            menu.Items.Add(exitItem);

            trayIcon = new NotifyIcon();
            trayIcon.Icon = UiHelpers.CreateTrayIconWithBadge(baseBrandIcon, false);
            trayIcon.Text = Program.APP_NAME + " v" + Program.APP_VERSION;
            trayIcon.ContextMenuStrip = menu;
            trayIcon.Visible = true;
            trayIcon.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    ToggleMainWindowVisibility();
                }
            };

            uiRefreshTimer = new System.Windows.Forms.Timer();
            uiRefreshTimer.Interval = 200;
            uiRefreshTimer.Tick += delegate { RefreshUi(); };
            uiRefreshTimer.Start();

            // Periodic GitHub update check (every 6 hours, first run 4s after start)
            autoUpdateTimer = new System.Windows.Forms.Timer();
            autoUpdateTimer.Interval = 4000;
            autoUpdateTimer.Tick += delegate
            {
                autoUpdateTimer.Interval = 6 * 60 * 60 * 1000;
                CheckForUpdatesBackgroundAsync(false);
            };
            autoUpdateTimer.Start();

            if (wakeEvent != null)
            {
                wakeThread = new Thread(WakeListenerLoop);
                wakeThread.IsBackground = true;
                wakeThread.Start();
            }

            RefreshUi();
            if (!startMinimized)
            {
                mainForm.Show();
            }

            if (updatedRelaunch)
            {
                try
                {
                    trayIcon.ShowBalloonTip(
                        2500,
                        Program.APP_NAME,
                        "v" + Program.APP_VERSION + " sürümüne başarıyla güncellendi!",
                        ToolTipIcon.Info
                    );
                }
                catch { }
            }
        }

        private void WakeListenerLoop()
        {
            while (!exiting && wakeEvent != null)
            {
                try
                {
                    if (wakeEvent.WaitOne(500))
                    {
                        if (exiting) break;
                        InvokeOnUi(delegate { ShowWindow(); });
                    }
                }
                catch
                {
                    break;
                }
            }
        }

        private void InvokeOnUi(Action action)
        {
            if (exiting || mainForm == null || mainForm.IsDisposed) return;
            try
            {
                if (mainForm.IsHandleCreated)
                {
                    mainForm.BeginInvoke(action);
                }
                else
                {
                    action();
                }
            }
            catch { }
        }

        private void PlayFeedbackBeep(bool active)
        {
            if (!config.SoundFeedback) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Console.Beep(active ? 920 : 540, active ? 55 : 65);
                }
                catch { }
            });
        }

        private void OnEngineStateChanged(bool active)
        {
            PlayFeedbackBeep(active);
            InvokeOnUi(delegate
            {
                UpdateTrayVisual(active);
                RefreshUi();
            });
        }

        private void UpdateTrayVisual(bool active)
        {
            try
            {
                Icon old = trayIcon.Icon;
                trayIcon.Icon = UiHelpers.CreateTrayIconWithBadge(baseBrandIcon, active);
                if (old != null && old != baseBrandIcon) old.Dispose();
                trayToggleItem.Text = active ? "Makroyu Durdur" : "Makroyu Başlat";
                string stateLabel = active ? "AKTİF" : "Hazır";
                trayIcon.Text = string.Format("{0} ({1}) • {2:0.#} CPS", Program.APP_NAME, stateLabel, config.Cps);
            }
            catch { }
        }

        private void OnHotkeyTogglePressed()
        {
            engine.Toggle();
        }

        private void OnHotkeyHoldChanged(bool down)
        {
            engine.SetActive(down);
        }

        private void OnPanicStopTriggered()
        {
            hook.CancelCapture();
            engine.SetActive(false);
            InvokeOnUi(delegate { RefreshUi(); });
        }

        public void OnHeroButtonClicked()
        {
            if (hook.CurrentCaptureMode != CaptureMode.None)
            {
                hook.CancelCapture();
                RefreshUi();
                return;
            }
            engine.Toggle();
        }

        private CaptureMode pendingCaptureKind = CaptureMode.None;

        public void StartCapture(CaptureMode mode)
        {
            if (engine.IsRunning)
            {
                engine.SetActive(false);
            }
            pendingCaptureKind = mode;
            hook.BeginCapture(mode);
            RefreshUi();
        }

        private void OnCaptureCompleted(InputBinding captured)
        {
            CaptureMode targetCapture = pendingCaptureKind;
            pendingCaptureKind = CaptureMode.None;
            InvokeOnUi(delegate
            {
                if (targetCapture == CaptureMode.Hotkey)
                {
                    config.Hotkey = captured;
                    hook.ConfigureHotkey(config.Hotkey, config.TriggerMode);
                }
                else if (targetCapture == CaptureMode.TargetKey)
                {
                    config.TargetKey = captured;
                    engine.Configure(config.TargetKey, config.Cps, config.JitterEnabled, config.JitterPercent);
                }
                config.Save();
                RefreshUi();
            });
        }

        private void OnCaptureCancelled()
        {
            InvokeOnUi(delegate
            {
                pendingCaptureKind = CaptureMode.None;
                RefreshUi();
            });
        }

        public void SetTargetKey(InputBinding binding)
        {
            if (binding == null) return;
            hook.CancelCapture();
            pendingCaptureKind = CaptureMode.None;
            config.TargetKey = new InputBinding(binding.Kind, binding.Code);
            engine.Configure(config.TargetKey, config.Cps, config.JitterEnabled, config.JitterPercent);
            config.Save();
            RefreshUi();
        }

        public void SetTriggerMode(MacroTriggerMode mode)
        {
            if (engine.IsRunning) engine.SetActive(false);
            config.TriggerMode = mode;
            hook.ConfigureHotkey(config.Hotkey, config.TriggerMode);
            config.Save();
            RefreshUi();
        }

        public void SetCps(double cps)
        {
            config.Cps = Math.Max(1.0, Math.Min(200.0, Math.Round(cps, 1)));
            engine.Configure(config.TargetKey, config.Cps, config.JitterEnabled, config.JitterPercent);
            config.Save();
            UpdateTrayVisual(engine.IsRunning);
            RefreshUi();
        }

        public void StepCps(int delta)
        {
            SetCps(config.Cps + delta);
        }

        public void SetJitterEnabled(bool enabled)
        {
            config.JitterEnabled = enabled;
            engine.Configure(config.TargetKey, config.Cps, config.JitterEnabled, config.JitterPercent);
            config.Save();
            RefreshUi();
        }

        public void SetAlwaysOnTop(bool enabled)
        {
            config.AlwaysOnTop = enabled;
            config.Save();
            RefreshUi();
        }

        public void SetSoundFeedback(bool enabled)
        {
            config.SoundFeedback = enabled;
            config.Save();
            RefreshUi();
        }

        public void ResetStats()
        {
            engine.ResetStats();
            RefreshUi();
        }

        public void RefreshUi()
        {
            if (exiting || mainForm == null || mainForm.IsDisposed) return;
            CaptureMode activeCap = hook.CurrentCaptureMode;
            if (activeCap != CaptureMode.None)
            {
                pendingCaptureKind = activeCap;
            }
            mainForm.SyncState(
                config,
                engine.IsRunning,
                activeCap,
                engine.MeasureActualCps(),
                engine.TotalClicks
            );
        }

        public void ShowWindow()
        {
            if (mainForm == null || mainForm.IsDisposed) return;
            if (!mainForm.Visible) mainForm.Show();
            if (mainForm.WindowState == FormWindowState.Minimized)
            {
                mainForm.WindowState = FormWindowState.Normal;
            }
            mainForm.Activate();
            RefreshUi();
        }

        public void HideWindowToTray()
        {
            if (mainForm != null && !mainForm.IsDisposed)
            {
                mainForm.Hide();
            }
        }

        private void ToggleMainWindowVisibility()
        {
            if (mainForm.Visible) HideWindowToTray();
            else ShowWindow();
        }

        public void RestartAsAdministrator()
        {
            try
            {
                engine.SetActive(false);
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Application.ExecutablePath;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Program.ReleaseMutexForSelfRestart();
                Process.Start(psi);
                ExitApplication();
            }
            catch
            {
                // User cancelled UAC prompt
            }
        }

        public void CheckForUpdatesManualAsync()
        {
            CheckForUpdatesBackgroundAsync(true);
        }

        private void CheckForUpdatesBackgroundAsync(bool manual)
        {
            if (isCheckingUpdate || isApplyingUpdate) return;
            isCheckingUpdate = true;

            if (manual)
            {
                mainForm.SetCheckUpdateButtonState("Kontrol ediliyor...", false);
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult res = SelfUpdater.CheckForUpdate(config.UpdateBaseUrl);
                InvokeOnUi(delegate
                {
                    isCheckingUpdate = false;
                    mainForm.SetCheckUpdateButtonState("Güncelleme Denetle", true);

                    if (!res.Success)
                    {
                        if (manual)
                        {
                            MessageBox.Show(
                                mainForm,
                                "GitHub güncelleme kontrolü başarısız:\n" + res.ErrorMessage,
                                Program.APP_NAME,
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning
                            );
                        }
                        return;
                    }

                    if (res.UpdateAvailable)
                    {
                        pendingUpdate = res;
                        mainForm.ShowUpdateBanner(res.RemoteVersion, res.Notes);
                    }
                    else if (manual)
                    {
                        MessageBox.Show(
                            mainForm,
                            string.Format("Zaten en güncel sürümdesiniz (v{0}).", Program.APP_VERSION),
                            Program.APP_NAME,
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information
                        );
                    }
                });
            });
        }

        public void ApplyPendingUpdateAsync()
        {
            if (isApplyingUpdate || pendingUpdate == null) return;
            isApplyingUpdate = true;
            engine.SetActive(false);

            UpdateCheckResult info = pendingUpdate;
            mainForm.SetUpdateProgress("Hazırlanıyor...", true);

            ThreadPool.QueueUserWorkItem(delegate
            {
                string stagedExe;
                string stagingDir;
                string err;

                bool built = SelfUpdater.DownloadAndRebuild(
                    info,
                    delegate(string progress)
                    {
                        InvokeOnUi(delegate { mainForm.SetUpdateProgress(progress, true); });
                    },
                    out stagedExe,
                    out stagingDir,
                    out err
                );

                if (!built)
                {
                    InvokeOnUi(delegate
                    {
                        isApplyingUpdate = false;
                        mainForm.SetUpdateProgress("Hata: " + err, false);
                        MessageBox.Show(mainForm, "Güncelleme başarısız:\n" + err, Program.APP_NAME, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    });
                    return;
                }

                string swapErr;
                if (!SelfUpdater.SwapAndPrepareRelaunch(stagedExe, out swapErr))
                {
                    InvokeOnUi(delegate
                    {
                        isApplyingUpdate = false;
                        mainForm.SetUpdateProgress("Hata: " + swapErr, false);
                        MessageBox.Show(mainForm, "Dosya değiştirme başarısız:\n" + swapErr, Program.APP_NAME, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    });
                    return;
                }

                InvokeOnUi(delegate
                {
                    try
                    {
                        Program.ReleaseMutexForSelfRestart();
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = Application.ExecutablePath;
                        psi.Arguments = "--updated";
                        psi.UseShellExecute = true;
                        Process.Start(psi);
                    }
                    catch { }
                    ExitApplication();
                });
            });
        }

        public void ExitApplication()
        {
            if (exiting) return;
            exiting = true;
            try { engine.SetActive(false); } catch { }
            try { uiRefreshTimer.Stop(); } catch { }
            try { autoUpdateTimer.Stop(); } catch { }
            try { hook.Dispose(); } catch { }
            try { engine.Dispose(); } catch { }
            try { trayIcon.Visible = false; trayIcon.Dispose(); } catch { }
            try { mainForm.Dispose(); } catch { }
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { uiRefreshTimer.Dispose(); } catch { }
                try { autoUpdateTimer.Dispose(); } catch { }
                try { hook.Dispose(); } catch { }
                try { engine.Dispose(); } catch { }
                try { if (baseBrandIcon != null) baseBrandIcon.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
