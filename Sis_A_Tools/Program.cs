using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

[assembly: AssemblyTitle("SisyaTools")]
[assembly: AssemblyProduct("SisyaTools")]
[assembly: AssemblyVersion("1.4.2.0")]
[assembly: AssemblyFileVersion("1.4.2.0")]

namespace SisyaTools
{
    internal static class Program
    {
        internal const int SwitchAdmin = 72;
        internal static readonly string DisplayVersion = FormatVersion(typeof(Program).Assembly.GetName().Version);

        internal static string FormatVersion(Version version)
        {
            return version.Revision == 0 ? version.ToString(3) : version.ToString();
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll")]
        private static extern uint GetConsoleProcessList([Out] uint[] ids, uint count);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr parent, string message, string caption, uint style);

        private static bool Elevated()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        // The original, non-elevated process can request a fresh Windows UAC dialog.
        // Never receive passwords or transfer a selection between operators.
        private static int Launch()
        {
            int launcher;
            using (var self = Process.GetCurrentProcess()) launcher = self.Id;
            var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--elevated " + launcher)
                { UseShellExecute = true, Verb = "runas" };
            for (;;)
            {
                try
                {
                    using (var child = Process.Start(start))
                    {
                        if (child == null) throw new InvalidOperationException("Windows не запустила программу.");
                        ProxyBridge.WaitForWorker(child);
                        if (child.ExitCode != SwitchAdmin) return child.ExitCode;
                    }
                }
                catch (Win32Exception ex)
                {
                    if (ex.NativeErrorCode == 1223) return 0;
                    throw;
                }
            }
        }

        public static int Main(string[] args)
        {
            bool interactive = false;
            try
            {
                if (Environment.OSVersion.Platform != PlatformID.Win32NT) return 1;
                if (args.Length == 1 && args[0] == ProbeWorker.Argument) return ProbeWorker.Child();
                if (args.Length > 2 || args.Length > 0 && args[0] != "--elevated") return 1;
                if (args.Length == 2 && (!Int32.TryParse(args[1], out ProxyBridge.Launcher) || ProxyBridge.Launcher <= 0)) return 1;
                if (!Elevated())
                {
                    if (args.Length != 0) throw new InvalidOperationException("Нужны права администратора.");
                    return Launch();
                }
                // Only the elevated worker needs a console. Do not initialize Console before allocation.
                if (GetConsoleProcessList(new uint[1], 1) == 0 && !AllocConsole())
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (Console.IsInputRedirected || Console.IsOutputRedirected)
                    throw new InvalidOperationException("Нужна интерактивная консоль. Откройте SisyaTools.exe двойным щелчком.");
                interactive = true;
                Console.InputEncoding = new UnicodeEncoding(false, false);
                Console.OutputEncoding = new UnicodeEncoding(false, false);
                Console.Title = "SisyaTools";
                bool created;
                using (var single = new Mutex(true, @"Global\SisyaTools-Win10-Cleanup-v1", out created))
                {
                    if (!created)
                    {
                        UiReport.Show("Запуск", "[!] SisyaTools уже запущена на этом ПК.",
                            "Перейдите в открытое окно через Alt+Tab или проверьте другие сеансы Windows.");
                        return 1;
                    }
                    try { return new Menu(args.Length != 0).Run(); }
                    finally { single.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                string message = ErrorLog.Describe(ex) + Environment.NewLine + ErrorLog.Write("Запуск", null, ex);
                if (!interactive) MessageBoxW(IntPtr.Zero, message, "SisyaTools", 0x10);
                else
                {
                    try { UiReport.Show("Запуск", "[Ошибка] " + message); }
                    catch (Exception displayError)
                    {
                        MessageBoxW(IntPtr.Zero, message + Environment.NewLine + displayError.Message, "SisyaTools", 0x10);
                    }
                }
                return 1;
            }
        }
    }
}
