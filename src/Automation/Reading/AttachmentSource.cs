using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Reading
{
    /// <summary>
    /// 공문 창의 첨부 파일을 '읽기 전용 임시 파일'로 꺼내는 방법.
    /// 규칙: 사용자가 패널에서 승인한 첨부만 꺼낸다. 에듀파인 서버에 직접 접속하지 않고(외부 통신 금지),
    /// 저장 대화상자를 키보드로 흉내 내지 않는다. 꺼낸 파일은 읽은 뒤 바로 지운다.
    /// </summary>
    public interface IAttachmentSource
    {
        /// <summary>자동으로 꺼낼 수 있는지. false면 사용자가 저장해 둔 파일을 직접 고르게 한다.</summary>
        bool Available { get; }

        /// <summary>첨부 하나를 tempDir 안 파일로 꺼낸다. 성공하면 경로, 실패하면 null과 사유 코드(로그용 영문).</summary>
        string TryFetch(WxsScreen card, string attachmentName, string tempDir, out string failCode);
    }

    /// <summary>
    /// 첨부 칸(HSFileBox) 점검 전 상태: 자동으로 꺼내지 않는다.
    /// 점검 결과(대화상자 없이 지정 경로로 저장하는 방법이 있는지)에 따라 실제 구현으로 바꾼다. (설계서 부록 B)
    /// </summary>
    public sealed class PendingAttachmentSource : IAttachmentSource
    {
        public bool Available => false;

        public string TryFetch(WxsScreen card, string attachmentName, string tempDir, out string failCode)
        {
            failCode = "attach.auto_unavailable";
            return null;
        }
    }
}
