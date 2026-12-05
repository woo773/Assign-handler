using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace GongmunHelper.App
{
    /// <summary>알림 영역(트레이) 아이콘과 메뉴.</summary>
    internal sealed class Tray : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly Icon _ico;

        public event Action ShowPanel, ShowStaff, ShowSettings, OpenLogs, Exit;

        public Tray(bool demo)
        {
            _ico = MakeIcon(demo);
            var menu = new ContextMenuStrip();
            menu.Items.Add("패널 보기 (F8)", null, (s, e) => ShowPanel?.Invoke());
            menu.Items.Add("담당자 관리", null, (s, e) => ShowStaff?.Invoke());
            menu.Items.Add("설정", null, (s, e) => ShowSettings?.Invoke());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("로그 폴더 열기", null, (s, e) => OpenLogs?.Invoke());
            menu.Items.Add("끝내기", null, (s, e) => Exit?.Invoke());

            _icon = new NotifyIcon
            {
                Icon = _ico,
                Text = demo ? "공문 배부 도우미 (시연)" : "공문 배부 도우미 — 공문을 열면 추천해요",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowPanel?.Invoke(); };
        }

        public void Balloon(string text)
        {
            _icon.BalloonTipTitle = "공문 배부 도우미";
            _icon.BalloonTipText = text;
            _icon.ShowBalloonTip(4000);
        }

        /// <summary>파일 없이 그리는 아이콘 (파란 둥근 사각형에 '공')</summary>
        private static Icon MakeIcon(bool demo)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var path = new GraphicsPath())
                {
                    const int r = 8;
                    path.AddArc(1, 1, r * 2, r * 2, 180, 90);
                    path.AddArc(31 - r * 2, 1, r * 2, r * 2, 270, 90);
                    path.AddArc(31 - r * 2, 31 - r * 2, r * 2, r * 2, 0, 90);
                    path.AddArc(1, 31 - r * 2, r * 2, r * 2, 90, 90);
                    path.CloseFigure();
                    using (var b = new SolidBrush(demo ? Color.FromArgb(0xC2, 0x7C, 0x0E) : Color.FromArgb(0x2F, 0x6F, 0xED)))
                        g.FillPath(b, path);
                }
                using (var f = new Font("Malgun Gothic", 15, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("공", f, Brushes.White, new RectangleF(0, 1, 32, 32), sf);
                IntPtr h = bmp.GetHicon();
                return (Icon)Icon.FromHandle(h).Clone();
            }
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _ico.Dispose();
        }
    }
}
