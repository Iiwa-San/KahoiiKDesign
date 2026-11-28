using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: AssemblyTitle("Kahoii K Design")]
[assembly: AssemblyProduct("Kahoii K Design")]
[assembly: AssemblyDescription("Kahoii K Design — Mechanical Keyboard RGB Studio")]
[assembly: AssemblyCompany("Kahoii")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace AulaRgbApp
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main()
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            RustBridge.aula_init();
            try
            {
                Application.Run(new MainForm());
            }
            finally
            {
                RustBridge.aula_shutdown();
            }
        }
    }
}
