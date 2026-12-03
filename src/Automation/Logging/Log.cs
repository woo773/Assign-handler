using System;
using System.IO;
using System.Text;

namespace GongmunHelper.Automation.Logging
{
    /// <summary>
    /// 단계·오류 코드만 남기는 로그.
    /// 규칙: 이름·사용자ID·공문 제목·본문·알림창 문구는 절대 넘기지 않는다.
    /// 그래서 자유 문자열을 받지 않고 코드(영문 식별자)와 숫자만 받는다.
    /// </summary>
    public static class Log
    {
        private static readonly object Gate = new object();
        private static string _dir;

        public static string Directory
        {
            get
            {
                if (_dir == null)
                {
                    _dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "GongmunHelper", "logs");
                }
                return _dir;
            }
            set { _dir = value; }
        }

        /// <summary>콘솔 등 추가 출력(개발용). 마찬가지로 코드만 전달된다.</summary>
        public static Action<string> Echo { get; set; }

        public static void Info(string code, params object[] numbers) => Write("INFO", code, numbers);
        public static void Warn(string code, params object[] numbers) => Write("WARN", code, numbers);
        public static void Error(string code, params object[] numbers) => Write("ERROR", code, numbers);

        private static void Write(string level, string code, object[] numbers)
        {
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ').Append(level).Append(' ')
              .Append(Sanitize(code));
            foreach (var n in numbers)
            {
                // 숫자·불리언·열거형만 허용 (문자열이 섞여 개인정보가 새는 것을 막음)
                if (n is int || n is long || n is double || n is bool || n is Enum || n is TimeSpan)
                    sb.Append(' ').Append(n);
                else
                    sb.Append(" ?");
            }
            string line = sb.ToString();
            lock (Gate)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(Directory);
                    File.AppendAllText(Path.Combine(Directory, DateTime.Now.ToString("yyyyMMdd") + ".log"),
                        line + Environment.NewLine, Encoding.UTF8);
                }
                catch { /* 로그 실패로 작업을 멈추지 않음 */ }
            }
            Echo?.Invoke(line);
        }

        /// <summary>코드는 영문·숫자·._- 만 허용.</summary>
        private static string Sanitize(string code)
        {
            if (string.IsNullOrEmpty(code)) return "-";
            var sb = new StringBuilder(code.Length);
            foreach (char c in code)
                sb.Append((c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-')) ? c : '_');
            return sb.ToString();
        }
    }
}
