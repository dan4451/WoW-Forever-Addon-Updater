using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ForeverUpdater
{
    static class GameProcess
    {
        const uint QueryLimitedInformation = 0x1000;
        const uint StillActive = 259;

        internal static void RequireClosed(string addonsPath)
        {
            var pid = FindRunning(addonsPath);
            if (pid.HasValue)
                throw new IOException("WoW: Forever is still running for this installation (PID " + pid.Value +
                    "). Close it and try again.");
        }

        internal static int? FindRunning(string addonsPath)
        {
            var executable = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(addonsPath)), "Wow.exe");
            var candidates = Process.GetProcessesByName("Wow");
            try
            {
                foreach (var candidate in candidates)
                {
                    using (var handle = OpenProcess(QueryLimitedInformation, false, candidate.Id))
                    {
                        if (handle.IsInvalid) continue;
                        var image = new StringBuilder(32768);
                        var length = image.Capacity;
                        uint exitCode;
                        if (QueryFullProcessImageName(handle, 0, image, ref length) &&
                            executable.Equals(image.ToString(), StringComparison.OrdinalIgnoreCase) &&
                            GetExitCodeProcess(handle, out exitCode) && exitCode == StillActive)
                            return candidate.Id;
                    }
                }
                return null;
            }
            finally
            {
                foreach (var candidate in candidates) candidate.Dispose();
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeWaitHandle OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(SafeWaitHandle process, uint flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(SafeWaitHandle process, out uint exitCode);
    }
}
