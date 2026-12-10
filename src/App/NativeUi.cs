using System;
using System.Runtime.InteropServices;

namespace GongmunHelper.App
{
    /// <summary>패널 위치·겹침 순서용 Win32. 다른 창을 활성화(포커스 이동)하지 않는다.</summary>
    internal static class NativeUi
    {
        public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
        public static readonly IntPtr HWND_TOP = IntPtr.Zero;
        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
        public const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
        public const uint MONITOR_DEFAULTTONEAREST = 2;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

        public delegate void WinEventDelegate(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        /// <summary>최대화를 풀되 활성화하지 않음</summary>
        public const int SW_SHOWNOACTIVATE = 4;
        /// <summary>최대화 (활성화됨 — 활성화 없이 최대화하는 방법이 없다)</summary>
        public const int SW_SHOWMAXIMIZED = 3;
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventDelegate proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        public const uint GA_ROOTOWNER = 3;
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        public const uint GW_OWNER = 4, GW_HWNDPREV = 3;
        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] public static extern int GetWindowLong32(IntPtr h, int index);
        public const int GWL_EXSTYLE = -20, WS_EX_TOPMOST = 0x8;
        public static bool IsTopmost(IntPtr h) => h != IntPtr.Zero && (GetWindowLong32(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;

        /// <summary>h가 card 자신이거나 card가 (몇 단계를 거쳐서라도) 주인인 창인가 — 과제카드·문서처리·PC저장 창 등</summary>
        public static bool IsOwnedBy(IntPtr h, IntPtr card)
        {
            if (h == IntPtr.Zero || card == IntPtr.Zero) return false;
            for (int i = 0; i < 8 && h != IntPtr.Zero; i++)
            {
                if (h == card) return true;
                h = GetWindow(h, GW_OWNER);
            }
            return false;
        }
        // 전역 단축키 (패널 보기/닫기)
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        public const int WM_HOTKEY = 0x0312;
        public const uint MOD_NOREPEAT = 0x4000, VK_F8 = 0x77, VK_F7 = 0x76, VK_RETURN = 0x0D;

        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        public static RECT WorkAreaOf(IntPtr h)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            GetMonitorInfo(MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST), ref mi);
            return mi.rcWork;
        }

        public static void RoundCorners(IntPtr h)
        {
            try { int v = DWMWCP_ROUND; DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref v, sizeof(int)); }
            catch { /* Windows 10은 지원 안 함 */ }
        }
    }
}
