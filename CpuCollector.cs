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
    public class CpuCollector : CollectorBase
    {
        // ─────────────────────────────────────────────────────────────────────
        // CPU
        // ─────────────────────────────────────────────────────────────────────
        public CpuInfo GetCpuInfo()
        {
            var info = new CpuInfo { SerialNumber = GetSerialNumber(), Timestamp = DateTime.Now };
            try
            {
                using (var counter = new PerformanceCounter("Processor", "% Processor Time", "_Total"))
                {
                    counter.NextValue();
                    Logger.Log("GetCpuInfo: mesure en cours (500ms)...");
                    Thread.Sleep(500);
                    info.CpuTotalPercent = Math.Round(counter.NextValue(), 2);
                    Logger.Log("GetCpuInfo: CPU=" + info.CpuTotalPercent + "%");
                }
            }
            catch { }

            // CPU par processus : deux snapshots TotalProcessorTime à 800ms d'intervalle
            // Aucun WMI, aucun PerformanceCounter — natif .NET, toujours rapide
            var groups = new Dictionary<string, ProcessGroup>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var procs = Process.GetProcesses();
                // Snapshot 1
                var snap1 = new Dictionary<int, long>();
                var nameMap = new Dictionary<int, string>();
                foreach (var p in procs)
                {
                    try
                    {
                        snap1[p.Id] = p.TotalProcessorTime.Ticks;
                        nameMap[p.Id] = Regex.Replace(p.ProcessName, @"#\d+$", "");
                    }
                    catch { }
                }
                var t1 = DateTime.UtcNow;
                Thread.Sleep(800);
                // Snapshot 2
                var elapsed = (DateTime.UtcNow - t1).TotalSeconds;
                int cpuCount = Math.Max(1, Environment.ProcessorCount);
                double ticksPerSec = TimeSpan.TicksPerSecond;

                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (!snap1.ContainsKey(p.Id)) continue;
                        long ticks2 = p.TotalProcessorTime.Ticks;
                        long delta = ticks2 - snap1[p.Id];
                        double pct = delta / (ticksPerSec * elapsed * cpuCount) * 100.0;
                        string bName = nameMap[p.Id];
                        if (!groups.ContainsKey(bName))
                            groups[bName] = new ProcessGroup { Name = bName };
                        groups[bName].InstanceCount++;
                        groups[bName].TotalCpuPercent += pct;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
                foreach (var p in procs) { try { p.Dispose(); } catch { } }
            }
            catch (Exception ex) { Logger.Log("GetCpuInfo snapshot: " + ex.Message); }

            info.Top10Processes = groups.Values
                .OrderByDescending(g => g.TotalCpuPercent)
                .Take(10)
                .Select(g => new ProcessInfo
                {
                    Name = g.Name,
                    InstanceCount = g.InstanceCount,
                    CpuPercent = Math.Round(g.TotalCpuPercent, 2)
                })
                .ToList();

            return info;
        }

    }
}