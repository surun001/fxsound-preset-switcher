using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace FxSoundDevicePresetSwitcher
{
    static class Program
    {
        private const string MutexName = @"Local\FxSoundDevicePresetSwitcher_SingleInstance";
        private const string ShowMessageName = "FxSoundDevicePresetSwitcher_ShowWindow";
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            bool startMinimized = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--minimized", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[i], "/minimized", StringComparison.OrdinalIgnoreCase))
                    {
                        startMinimized = true;
                    }
                }
            }

            uint showMsg = RegisterWindowMessage(ShowMessageName);
            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (!startMinimized && showMsg != 0)
                    {
                        PostMessage(HWND_BROADCAST, showMsg, IntPtr.Zero, IntPtr.Zero);
                    }
                    return;
                }

                try { SetProcessDPIAware(); } catch { }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                string exePath = Application.ExecutablePath;
                string exeDir = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory;

                using (PresetMonitorService monitor = new PresetMonitorService(exeDir))
                {
                    using (MainForm form = new MainForm(monitor, exePath, showMsg, startMinimized))
                    {
                        // Force handle creation so WM_SHOW works even when started minimized
                        IntPtr handle = form.Handle;
                        monitor.Start();
                        Application.Run(form);
                    }
                }
            }
        }
    }
}
