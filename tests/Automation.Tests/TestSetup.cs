using System.IO;
using System.Runtime.CompilerServices;
using GongmunHelper.Automation.Logging;

namespace System.Runtime.CompilerServices
{
    /// <summary>.NET Framework 4.8에는 없어서 직접 정의 (C# 9 모듈 초기화)</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    internal sealed class ModuleInitializerAttribute : Attribute { }
}

namespace GongmunHelper.Automation.Tests
{
    internal static class TestSetup
    {
        /// <summary>시험 로그가 실제 로그 폴더(%LOCALAPPDATA%)에 섞이지 않게 임시 폴더로 보낸다.</summary>
        [ModuleInitializer]
        internal static void Init() => Log.Directory = Path.Combine(Path.GetTempPath(), "gh-test-logs");
    }
}
