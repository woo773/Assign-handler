using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace GongmunHelper.Automation.Tests
{
    /// <summary>보안 규칙 (2026-12-14): 외부 통신은 업데이트(Updater.cs)만, 패널 화면은 밖으로 통신하지 않는다</summary>
    public class SecurityTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "gh-test-" + Guid.NewGuid().ToString("N"));

        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static string RepoRoot()
        {
            var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "GongmunHelper.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d.FullName;
        }

        [Fact]
        public void 네트워크_코드는_업데이트_파일에만_있다()
        {
            string src = Path.Combine(RepoRoot(), "src");
            var net = new Regex(@"\b(HttpWebRequest|WebRequest\.Create|WebClient|HttpClient|TcpClient|UdpClient|System\.Net\.Sockets|Dns\.GetHost|FtpWebRequest)\b");
            var bad = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
                .Where(f => !f.EndsWith(@"\App\Updater.cs", StringComparison.OrdinalIgnoreCase))
                .Where(f => net.IsMatch(File.ReadAllText(f)))
                .Select(f => f.Substring(src.Length))
                .ToList();
            Assert.Empty(bad);
        }

        [Fact]
        public void 패널_화면은_밖으로_통신하지_않는다()
        {
            string html = File.ReadAllText(Path.Combine(RepoRoot(), "ui", "index.html"));
            Assert.Contains("connect-src 'none'", html);
            Assert.Contains("default-src 'self'", html);
        }
    }
}
