using System;
using System.Linq;
using System.Threading;
using System.Windows;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Data;
using Microsoft.Web.WebView2.Core;

namespace GongmunHelper.App
{
    /// <summary>
    /// 공문 배부 도우미 본체.
    ///   GongmunHelper.exe            보통 실행 (트레이에 머물며 공문 창 감시)
    ///   GongmunHelper.exe --demo     시연 모드 (가짜 공문·명단, 실제 창은 건드리지 않음)
    ///   --devtools                   개발자 도구 허용 (개발용)
    /// </summary>
    internal static class Program
    {
        private const string Caption = "공문 배부 도우미";

        [STAThread]
        private static int Main(string[] args)
        {
            string install = null;
            int code = Run(args, ref install);
            // 업데이트: 단일 실행 잠금이 풀린 다음에 설치 파일을 실행한다 (설치 파일이 잠금을 보고 멈추지 않게).
            // /RELAUNCH = 설치가 끝나면 프로그램을 다시 켠다 (installer\GongmunHelper.iss)
            if (install != null)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(install,
                        "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH") { UseShellExecute = true });
                }
                catch (Exception)
                {
                    Log.Error("update.launch_failed");
                    MessageBox.Show("업데이트 설치 파일을 실행하지 못했어요. 프로그램을 다시 켜 주세요.", Caption, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            return code;
        }

        private static int Run(string[] args, ref string install)
        {
            bool demo = args.Contains("--demo");
            bool devTools = args.Contains("--devtools");

            using (var mutex = new Mutex(true, demo ? @"Local\GongmunHelper.Demo" : @"Local\GongmunHelper.App", out bool first))
            {
                if (!first)
                {
                    MessageBox.Show("공문 배부 도우미가 이미 실행 중이에요.\n화면 오른쪽 아래 알림 영역의 아이콘을 확인해 주세요.",
                        Caption, MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) =>
                {
                    Log.Error("app.unhandled", e.Exception.GetType().Name.Length);
                    e.Handled = true;
                };
                var host = new HostController(demo, devTools);
                app.Startup += async (s, e) =>
                {
                    try { await host.StartAsync(); }
                    catch (Exception ex)
                    {
                        Log.Error("app.start_failed");
                        MessageBox.Show(StartFailMessage(ex), Caption, MessageBoxButton.OK, MessageBoxImage.Error);
                        app.Shutdown(1);
                    }
                };
                app.Exit += (s, e) => host.Dispose();
                int code = app.Run();
                install = host.PendingInstall;
                // 프로그램이 닫히는 사이에 설치 파일이 바뀌었으면 실행하지 않는다
                var pi = host.PendingInstallInfo;
                if (install != null && (pi == null || !Updater.StillValid(install, pi.Sha256, pi.Size)))
                {
                    Log.Warn("update.file_changed_at_launch");
                    try { System.IO.File.Delete(install); } catch { }
                    install = null;
                }
                return code;
            }
        }

        private static string StartFailMessage(Exception ex)
        {
            if (ex is WebView2RuntimeNotFoundException)
                return "화면을 그리는 데 필요한 Microsoft Edge WebView2 런타임이 없어요.\n설치한 뒤 다시 실행해 주세요.";
            if (ex is ConfigException)
                return "설정 파일(data 폴더)을 읽지 못했어요. 프로그램을 다시 설치해 주세요.";
            if (ex is StoreException)
                return "저장된 자료를 읽지 못했어요. 다른 Windows 계정에서 만든 자료이거나 파일이 손상되었을 수 있어요.";
            return "프로그램을 시작하지 못했어요. 로그 폴더의 기록을 담당자에게 알려 주세요.";
        }
    }
}
