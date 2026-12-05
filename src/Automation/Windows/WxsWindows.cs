using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Native;

namespace GongmunHelper.Automation.Windows
{
    /// <summary>WXSClient 프로세스의 창 찾기. 창을 앞으로 가져오지 않는다(읽기만).</summary>
    public sealed class WxsWindows
    {
        private readonly Selectors _sel;

        public WxsWindows(Selectors sel) { _sel = sel; }

        public string IeServerClass => _sel.IeServerClass;

        public HashSet<uint> ProcessIds()
        {
            var set = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName(_sel.Process))
            {
                set.Add((uint)p.Id);
                p.Dispose();
            }
            return set;
        }

        public bool IsWxsWindow(IntPtr hwnd, HashSet<uint> pids = null) =>
            (pids ?? ProcessIds()).Contains(Win32.ProcessIdOf(hwnd));

        /// <summary>WXSClient의 보이는 최상위 창들.</summary>
        public List<IntPtr> TopWindows()
        {
            var pids = ProcessIds();
            if (pids.Count == 0) return new List<IntPtr>();
            return Win32.TopLevelWindows()
                .Where(h => Win32.IsWindowVisible(h) && pids.Contains(Win32.ProcessIdOf(h)))
                .ToList();
        }

        /// <summary>창 안의 IE 화면(Internet Explorer_Server)들.</summary>
        public List<IntPtr> IeServers(IntPtr top) =>
            Win32.ChildWindows(top).Where(c => Win32.ClassOf(c) == _sel.IeServerClass).ToList();

        /// <summary>창 안에서 화면 정의(urlContains·receiptUrlContains)에 맞는 문서를 찾는다.</summary>
        public IePage FindPage(IntPtr top, Screen screen)
        {
            foreach (var srv in IeServers(top))
            {
                var page = IePage.FromServer(srv, _sel);
                if (page != null && screen.MatchesUrl(page.Url)) return page;
            }
            return null;
        }

        /// <summary>과제카드용: 이 창이 문서관리카드(결재대기·접수대기) 또는 기안 문서관리카드면 그 화면, 아니면 null.</summary>
        public WxsScreen FindTaskCardOwner(IntPtr top)
        {
            if (top == IntPtr.Zero || !Win32.IsWindow(top)) return null;
            foreach (var srv in IeServers(top))
            {
                var page = IePage.FromServer(srv, _sel);
                if (page != null && _sel.DocCard.MatchesTaskCardUrl(page.Url)) return new WxsScreen(top, page);
            }
            return null;
        }

        /// <summary>열려 있는 문서관리카드 창(최상위 창, 문서) 목록.</summary>
        public List<WxsScreen> FindDocCards()
        {
            var list = new List<WxsScreen>();
            foreach (var top in TopWindows())
            {
                var page = FindPage(top, _sel.DocCard);
                if (page != null) list.Add(new WxsScreen(top, page));
            }
            return list;
        }

        /// <summary>결재경로설정 같은 모달 창 찾기 (제목·클래스·주소 모두 일치).</summary>
        public WxsScreen FindDialog(Screen screen)
        {
            foreach (var top in TopWindows())
            {
                if (!string.IsNullOrEmpty(screen.WindowClass) && Win32.ClassOf(top) != screen.WindowClass) continue;
                if (!string.IsNullOrEmpty(screen.WindowTitle) &&
                    Win32.TextOf(top).IndexOf(screen.WindowTitle, StringComparison.Ordinal) < 0) continue;
                var page = FindPage(top, screen);
                if (page != null) return new WxsScreen(top, page);
            }
            return null;
        }
    }

    public sealed class WxsScreen
    {
        public IntPtr TopHwnd { get; }
        public IePage Page { get; }
        public WxsScreen(IntPtr top, IePage page) { TopHwnd = top; Page = page; }
        public bool IsAlive => Win32.IsWindow(TopHwnd) && Win32.IsWindowVisible(TopHwnd);
    }
}
