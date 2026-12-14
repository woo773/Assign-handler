namespace GongmunHelper.App
{
    /// <summary>
    /// 업데이트 서명 확인용 공개 열쇠 (RSA 3072비트). tools/release-sign.ps1 -New 가 이 파일을 새로 쓴다.
    /// 비밀 열쇠는 저장소에 없고 개발자가 암호로 잠가 따로 보관한다. 비어 있으면(개발 중) 서명 없이 해시만 확인한다. 열쇠를 넣으면 그 버전부터 서명이 꼭 있어야 한다.
    /// </summary>
    internal static class UpdateKey
    {
        public const string PublicKeyXml = "";

        public static bool IsSet => PublicKeyXml.Length > 0;
    }
}
