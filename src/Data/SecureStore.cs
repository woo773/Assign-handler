using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace GongmunHelper.Data
{
    /// <summary>
    /// 로컬 데이터 저장소. 모든 파일은 DPAPI(현재 사용자 범위)로 암호화한다.
    /// 같은 PC의 다른 Windows 계정이나 다른 PC에서는 풀 수 없다.
    /// 쓰기는 임시 파일 → 교체 방식이라 저장 중 꺼져도 이전 내용이 남는다.
    /// </summary>
    public sealed class SecureStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GongmunHelper.SecureStore.v1");
        private static readonly byte[] Magic = { 0x47, 0x48, 0x53, 0x01 }; // "GHS" v1

        public string Root { get; }

        public SecureStore(string root)
        {
            Root = root;
            Directory.CreateDirectory(root);
        }

        /// <summary>기본 위치: %LOCALAPPDATA%\GongmunHelper\data</summary>
        public static string DefaultRoot =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GongmunHelper", "data");

        private string PathOf(string name)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("bad_store_name");
            foreach (char c in name)
                if (!(c < 128 && (char.IsLetterOrDigit(c) || c == '-' || c == '_')))
                    throw new ArgumentException("bad_store_name");
            return Path.Combine(Root, name + ".dat");
        }

        public bool Exists(string name) => File.Exists(PathOf(name));

        /// <summary>읽기. 파일이 없으면 fallback. 손상됐으면 .bak을 시도하고, 그것도 안 되면 StoreException.</summary>
        public T Load<T>(string name, Func<T> fallback)
        {
            string p = PathOf(name);
            if (!File.Exists(p)) return fallback();
            try { return Decode<T>(File.ReadAllBytes(p)); }
            catch (Exception ex)
            {
                string bak = p + ".bak";
                if (File.Exists(bak))
                {
                    try { return Decode<T>(File.ReadAllBytes(bak)); } catch { /* 아래에서 알림 */ }
                }
                throw new StoreException("store.read_failed", ex);
            }
        }

        public void Save<T>(string name, T value)
        {
            string p = PathOf(name);
            byte[] data = Encode(value);
            string tmp = p + ".tmp";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(p)) File.Replace(tmp, p, p + ".bak", true);
            else File.Move(tmp, p);
        }

        public void Delete(string name)
        {
            string p = PathOf(name);
            foreach (var f in new[] { p, p + ".bak", p + ".tmp" })
                if (File.Exists(f)) File.Delete(f);
        }

        public static byte[] Encode<T>(T value)
        {
            byte[] plain = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value));
            byte[] enc = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            Array.Clear(plain, 0, plain.Length);
            var outp = new byte[Magic.Length + enc.Length];
            Buffer.BlockCopy(Magic, 0, outp, 0, Magic.Length);
            Buffer.BlockCopy(enc, 0, outp, Magic.Length, enc.Length);
            return outp;
        }

        public static T Decode<T>(byte[] data)
        {
            if (data == null || data.Length < Magic.Length) throw new StoreException("store.bad_format");
            for (int i = 0; i < Magic.Length; i++)
                if (data[i] != Magic[i]) throw new StoreException("store.bad_format");
            var enc = new byte[data.Length - Magic.Length];
            Buffer.BlockCopy(data, Magic.Length, enc, 0, enc.Length);
            byte[] plain = ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.CurrentUser);
            try { return JsonConvert.DeserializeObject<T>(Encoding.UTF8.GetString(plain)); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
    }

    public sealed class StoreException : Exception
    {
        public string Code { get; }
        public StoreException(string code, Exception inner = null) : base(code, inner) { Code = code; }
    }
}
