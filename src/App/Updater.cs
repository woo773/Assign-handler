using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GongmunHelper.Automation.Logging;
using Newtonsoft.Json.Linq;

namespace GongmunHelper.App
{
    /// <summary>GitHub Releases에서 찾은 새 버전</summary>
    internal sealed class UpdateInfo
    {
        public Version Version;
        public string AssetName;
        public string AssetUrl;
        public long Size;
        /// <summary>소문자 16진수 SHA-256</summary>
        public string Sha256;
    }

    /// <summary>
    /// 업데이트 확인·내려받기 (설계서 10장). 이 프로그램의 유일한 외부 통신.
    ///  - 최신 릴리스: https://api.github.com/repos/{Repo}/releases/latest (초안·사전 공개는 GitHub가 빼고 줌)
    ///  - 설치 파일: 이름이 GongmunHelper-Setup-…exe 인 자산
    ///  - 무결성: 자산의 digest(sha256:…) 또는 같은 이름 + ".sha256" 자산의 해시와 맞아야 설치. 해시가 없으면 받지 않는다.
    ///  - 보내는 정보: 일반 User-Agent뿐 (사용자·학교 정보 없음)
    /// </summary>
    internal static class Updater
    {
        public const string Repo = "woo773/Assign-handler";
        private const string ApiLatest = "https://api.github.com/repos/" + Repo + "/releases/latest";
        private const string UserAgent = "GongmunHelper-Updater";
        private const long MaxSize = 200L * 1024 * 1024;
        private static readonly Regex AssetPattern = new Regex(@"^GongmunHelper-Setup-[0-9.]+\.exe$", RegexOptions.IgnoreCase);

        public static string Dir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GongmunHelper", "update");

        static Updater()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        /// <summary>최신 릴리스가 지금보다 새것이면 그 정보, 아니면 null. 통신 실패는 예외.</summary>
        public static UpdateInfo Check(Version current)
        {
            string json;
            try { json = GetText(ApiLatest, "application/vnd.github+json"); }
            catch (WebException ex) when ((ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound)
            {
                return null;   // 아직 올린 릴리스가 없음
            }
            var rel = JObject.Parse(json);
            string tag = ((string)rel["tag_name"] ?? "").Trim().TrimStart('v', 'V');
            if (!Version.TryParse(tag, out var latest)) throw new UpdateException("bad_tag", "최신 버전 번호를 읽지 못했어요.");
            latest = Normalize(latest);
            if (latest <= Normalize(current)) return null;

            var assets = (rel["assets"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            var exe = assets.FirstOrDefault(a => AssetPattern.IsMatch((string)a["name"] ?? ""));
            if (exe == null) throw new UpdateException("no_asset", "새 버전에 설치 파일이 없어요.");

            var info = new UpdateInfo
            {
                Version = latest,
                AssetName = (string)exe["name"],
                AssetUrl = (string)exe["browser_download_url"],
                Size = (long?)exe["size"] ?? 0,
            };
            // 1) GitHub가 붙여 주는 digest  2) 따로 올린 .sha256 파일
            string digest = (string)exe["digest"] ?? "";
            if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) info.Sha256 = digest.Substring(7).Trim().ToLowerInvariant();
            if (!IsHex64(info.Sha256))
            {
                var side = assets.FirstOrDefault(a => string.Equals((string)a["name"], info.AssetName + ".sha256", StringComparison.OrdinalIgnoreCase));
                if (side != null)
                {
                    var m = Regex.Match(GetText((string)side["browser_download_url"], "application/octet-stream"), "[0-9a-fA-F]{64}");
                    if (m.Success) info.Sha256 = m.Value.ToLowerInvariant();
                }
            }
            if (!IsHex64(info.Sha256)) throw new UpdateException("no_hash", "새 버전의 확인용 해시가 없어서 받지 않았어요.");
            if (info.Size <= 0 || info.Size > MaxSize) throw new UpdateException("bad_size", "설치 파일 크기가 이상해서 받지 않았어요.");
            return info;
        }

        /// <summary>설치 파일을 받아 해시를 확인한다. 맞으면 파일 경로, 틀리면 지우고 예외.</summary>
        public static string Download(UpdateInfo info)
        {
            Directory.CreateDirectory(Dir);
            foreach (var old in Directory.GetFiles(Dir)) { try { File.Delete(old); } catch { } }   // 지난번 받은 것
            string final = Path.Combine(Dir, info.AssetName);
            string part = final + ".part";

            var req = Request(info.AssetUrl, "application/octet-stream");
            req.Timeout = 60000;
            req.ReadWriteTimeout = 60000;
            using (var res = (HttpWebResponse)req.GetResponse())
            {
                CheckHost(res.ResponseUri);
                using (var src = res.GetResponseStream())
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buf = new byte[81920];
                    long total = 0;
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        total += n;
                        if (total > MaxSize) throw new UpdateException("too_big", "설치 파일이 너무 커서 받지 않았어요.");
                        dst.Write(buf, 0, n);
                    }
                }
            }

            string got;
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(part))
                got = string.Concat(sha.ComputeHash(f).Select(b => b.ToString("x2")));
            if (got != info.Sha256 || new FileInfo(part).Length != info.Size)
            {
                try { File.Delete(part); } catch { }
                Log.Warn("update.hash_mismatch");
                throw new UpdateException("hash_mismatch", "받은 설치 파일이 원본과 달라서 버렸어요.");
            }
            if (File.Exists(final)) File.Delete(final);
            File.Move(part, final);
            return final;
        }

        private static string GetText(string url, string accept)
        {
            var req = Request(url, accept);
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            using (var res = (HttpWebResponse)req.GetResponse())
            {
                CheckHost(res.ResponseUri);
                using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                {
                    var buf = new char[512 * 1024];
                    int n = r.ReadBlock(buf, 0, buf.Length);   // 응답이 지나치게 크면 잘라 읽는다
                    return new string(buf, 0, n);
                }
            }
        }

        private static HttpWebRequest Request(string url, string accept)
        {
            var uri = new Uri(url);
            CheckHost(uri);
            var req = (HttpWebRequest)WebRequest.Create(uri);
            req.UserAgent = UserAgent;
            req.Accept = accept;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 5;
            // 학교망 프록시: Windows 설정을 따른다
            var proxy = WebRequest.DefaultWebProxy;
            if (proxy != null) proxy.Credentials = CredentialCache.DefaultNetworkCredentials;
            req.Proxy = proxy;
            return req;
        }

        /// <summary>GitHub 주소만 허용 (https)</summary>
        private static void CheckHost(Uri u)
        {
            string h = u.Host.ToLowerInvariant();
            bool ok = u.Scheme == Uri.UriSchemeHttps &&
                      (h == "api.github.com" || h == "github.com" || h.EndsWith(".githubusercontent.com"));
            if (!ok) throw new UpdateException("bad_host", "GitHub가 아닌 주소라서 받지 않았어요.");
        }

        private static bool IsHex64(string s) => s != null && Regex.IsMatch(s, "^[0-9a-f]{64}$");

        private static Version Normalize(Version v) =>
            new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    internal sealed class UpdateException : Exception
    {
        public string Code { get; }
        public string UserMessage { get; }
        public UpdateException(string code, string userMessage) : base(code) { Code = code; UserMessage = userMessage; }
    }
}
