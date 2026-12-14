using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace StockFloat
{
    public struct MemoryStatusInfo
    {
        public int LoadPercent;
        public long TotalMb;
        public long UsedMb;
        public long AvailMb;
    }

    public struct BoostResult
    {
        public int BeforePercent;
        public int AfterPercent;
        public long FreedMb;
        public int TrimmedProcesses;
    }

    public static class MemoryBooster
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX() { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        [DllImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_SET_QUOTA = 0x0100;

        public static MemoryStatusInfo GetMemoryStatus()
        {
            var ms = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(ms))
            {
                long total = (long)(ms.ullTotalPhys / (1024UL * 1024UL));
                long avail = (long)(ms.ullAvailPhys / (1024UL * 1024UL));
                return new MemoryStatusInfo
                {
                    LoadPercent = (int)ms.dwMemoryLoad,
                    TotalMb = total,
                    AvailMb = avail,
                    UsedMb = Math.Max(0, total - avail)
                };
            }
            return new MemoryStatusInfo { LoadPercent = 0 };
        }

        public static Task<BoostResult> BoostAsync()
        {
            return Task.Run(() =>
            {
                var before = GetMemoryStatus();
                int trimmed = 0;

                try
                {
                    var procs = Process.GetProcesses();
                    foreach (var p in procs)
                    {
                        try
                        {
                            IntPtr h = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_SET_QUOTA, false, p.Id);
                            if (h != IntPtr.Zero)
                            {
                                try
                                {
                                    if (EmptyWorkingSet(h)) trimmed++;
                                }
                                finally
                                {
                                    CloseHandle(h);
                                }
                            }
                        }
                        catch { }
                        finally
                        {
                            try { p.Dispose(); } catch { }
                        }
                    }
                }
                catch { }

                try
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    EmptyWorkingSet(Process.GetCurrentProcess().Handle);
                }
                catch { }

                System.Threading.Thread.Sleep(220);
                var after = GetMemoryStatus();
                long freed = Math.Max(0, after.AvailMb - before.AvailMb);

                return new BoostResult
                {
                    BeforePercent = before.LoadPercent,
                    AfterPercent = after.LoadPercent,
                    FreedMb = freed,
                    TrimmedProcesses = trimmed
                };
            });
        }
    }
}
