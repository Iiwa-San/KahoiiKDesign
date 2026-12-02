using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Kahoii K Design")]
[assembly: AssemblyProduct("Kahoii K Design")]
[assembly: AssemblyDescription("Kahoii K Design — Mechanical Keyboard RGB Studio")]
[assembly: AssemblyCompany("Kahoii")]
[assembly: AssemblyVersion("1.0.3.0")]
[assembly: AssemblyFileVersion("1.0.3.0")]

namespace AulaRgbApp
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        private static void EnsureNativeDllLoaded()
        {
            string localDll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aula_rgb.dll");
            if (File.Exists(localDll)) return;

            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("aula_rgb.dll"))
                {
                    if (stream == null) return;
                    string cacheDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "KahoiiKDesign",
                        "bin");
                    Directory.CreateDirectory(cacheDir);
                    string cachedDll = Path.Combine(cacheDir, "aula_rgb.dll");

                    bool needWrite = !File.Exists(cachedDll);
                    if (!needWrite)
                    {
                        using (var sha = System.Security.Cryptography.SHA256.Create())
                        {
                            byte[] embeddedHash = sha.ComputeHash(stream);
                            stream.Position = 0;
                            using (var existing = File.OpenRead(cachedDll))
                            {
                                byte[] diskHash = sha.ComputeHash(existing);
                                needWrite = !AreBytesEqual(embeddedHash, diskHash);
                            }
                        }
                    }
                    if (needWrite)
                    {
                        stream.Position = 0;
                        using (var fs = new FileStream(cachedDll, FileMode.Create, FileAccess.Write, FileShare.Read))
                        {
                            stream.CopyTo(fs);
                        }
                    }
                    LoadLibrary(cachedDll);
                }
            }
            catch { }
        }

        private static bool AreBytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        [STAThread]
        private static void Main(string[] args)
        {
            bool startMinimized = Array.Exists(args, a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
            using (var mutex = new Mutex(true, "Local\\KahoiiKDesign_SingleInstance", out bool createdNew))
            using (var wakeupEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\KahoiiKDesign_Wakeup"))
            {
                if (!createdNew)
                {
                    wakeupEvent.Set();
                    return;
                }

                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                EnsureNativeDllLoaded();
                RustBridge.aula_init();
                try
                {
                    var form = new MainForm(startMinimized);
                    using (var stopEvent = new ManualResetEvent(false))
                    {
                        var listener = new Thread(() =>
                        {
                            var handles = new WaitHandle[] { stopEvent, wakeupEvent };
                            while (WaitHandle.WaitAny(handles) == 1)
                            {
                                if (form.IsHandleCreated && !form.IsDisposed)
                                {
                                    try { form.BeginInvoke((Action)(() => form.WakeupFromTray())); }
                                    catch { }
                                }
                            }
                        })
                        { IsBackground = true };
                        listener.Start();

                        Application.Run(form);
                        stopEvent.Set();
                    }
                }
                finally
                {
                    RustBridge.aula_shutdown();
                }
            }
        }
    }
}
