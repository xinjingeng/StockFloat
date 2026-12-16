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
            using (var mutex = new Mutex(false, "Global\\StockFloatWidgetSingleInstance", out created))
            {
                bool acquired = false;
                try
                {
                    // Allow up to 3s for a previous instance to finish exiting during self-restart
                    acquired = mutex.WaitOne(3000, false);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }
                if (!acquired) return;

                try
                {
                    try { SetProcessDPIAware(); } catch { }
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new FloatBallForm());
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }
    }
}
