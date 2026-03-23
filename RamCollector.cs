using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;

namespace WorkstationMonitor
{
    public class RamCollector : CollectorBase
    {
        // ─────────────────────────────────────────────────────────────────────
        // RAM
        // ─────────────────────────────────────────────────────────────────────
        public RamInfo GetRamInfo()
        {
            var info = new RamInfo { SerialNumber = GetSerialNumber(), Timestamp = DateTime.Now };
            ulong totalRam = 0, freeRam = 0;
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        totalRam = (ulong)obj["TotalVisibleMemorySize"] * 1024;
                        freeRam = (ulong)obj["FreePhysicalMemory"] * 1024;
                    }
                }
            }
            catch { }

            info.TotalRamGB = totalRam / (1024.0 * 1024 * 1024);
            info.UsedRamGB = (totalRam - freeRam) / (1024.0 * 1024 * 1024);
            info.UsedRamPercent = totalRam > 0 ? (double)(totalRam - freeRam) / totalRam * 100.0 : 0;

            var groups = new Dictionary<string, ProcessGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                long ws = GetWorkingSet(p);
                string name = p.ProcessName;
                if (!groups.ContainsKey(name))
                    groups[name] = new ProcessGroup { Name = name };
                groups[name].InstanceCount++;
                groups[name].TotalRamMB += ws / (1024.0 * 1024);
                if (groups[name].InstanceCount == 1) groups[name].MainPid = p.Id;
            }

            double totalRamMB = totalRam / (1024.0 * 1024);
            info.Top10Processes = groups.Values
                .OrderByDescending(g => g.TotalRamMB)
                .Take(10)
                .Select(g => new ProcessInfo
                {
                    Name = g.Name,
                    Pid = g.MainPid,
                    InstanceCount = g.InstanceCount,
                    ValueMB = Math.Round(g.TotalRamMB, 1),
                    RamPercentOfTotal = totalRamMB > 0 ? Math.Round(g.TotalRamMB / totalRamMB * 100.0, 2) : 0
                })
                .ToList();

            return info;
        }

        private static long GetWorkingSet(Process p) { try { return p.WorkingSet64; } catch { return 0; } }

    }
}
