using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace StockFloat
{
    static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "Global\\StockFloatWidgetSingleInstance", out created))
            {
                if (!created) return;
                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new FloatBallForm());
            }
        }
    }
}
