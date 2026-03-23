using System;
using System.Diagnostics;
using System.Management;
using System.Threading;

namespace WorkstationMonitor
{
    public class DiskGpuCollector : CollectorBase
    {
        // Compteurs réutilisés entre appels pour éviter le Sleep d'initialisation
        private static PerformanceCounter _diskCounter;
        private static readonly object _diskLock = new object();

        public DiskGpuInfo GetDiskGpuInfo()
        {
            var info = new DiskGpuInfo
            {
                SerialNumber = GetSerialNumber(),
                Timestamp = DateTime.Now
            };

            // ── Disque : réutiliser le compteur déjà initialisé ────────────
            // Premier appel : initialise + lit une valeur (peut être 0)
            // Appels suivants : lecture directe sans Sleep
            try
            {
                lock (_diskLock)
                {
                    if (_diskCounter == null)
                    {
                        _diskCounter = new PerformanceCounter(
                            "PhysicalDisk", "% Disk Time", "_Total", readOnly: true);
                        _diskCounter.NextValue(); // premier appel toujours 0 — on ignore
                    }
                    info.DiskActivityPercent = Math.Round(
                        Math.Min(100.0, (double)_diskCounter.NextValue()), 2);
                }
            }
            catch (Exception ex)
            {
                Logger.Log("GetDiskGpuInfo Disk: " + ex.Message);
                lock (_diskLock) { _diskCounter = null; } // reset pour retry
            }

            // ── GPU : WMI asynchrone avec timeout court ────────────────────
            // Win32_PerfRawData est plus rapide que FormattedData
            double gpuMax = 0;
            bool hasGpu = false;
            try
            {
                // Timeout 2s max — si WMI GPU lent on skip
                using (var cts = new System.Threading.CancellationTokenSource(2000))
                {
                    var t = System.Threading.Tasks.Task.Run(() =>
                    {
                        using (var s = new ManagementObjectSearcher(
                            @"root\cimv2",
                            "SELECT Name, UtilizationPercentage FROM " +
                            "Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine"))
                        using (var results = s.Get())
                        {
                            foreach (ManagementObject obj in results)
                            {
                                string name = obj["Name"]?.ToString() ?? "";
                                if (!name.Contains("engtype_3D") &&
                                    !name.Contains("engtype_Compute") &&
                                    !name.Contains("engtype_Graphics"))
                                    continue;
                                double val = Convert.ToDouble(obj["UtilizationPercentage"] ?? 0);
                                if (val > gpuMax) gpuMax = val;
                                hasGpu = true;
                            }
                        }
                    }, cts.Token);

                    if (!t.Wait(2000))
                        Logger.Log("GetDiskGpuInfo GPU: timeout 2s, skip");
                }
            }
            catch { /* GPU WMI non disponible — pas de log pour ne pas spammer */ }

            info.GpuPercent = Math.Round(gpuMax, 2);
            info.HasGpu = hasGpu;

            Logger.Log("GetDiskGpuInfo: DiskActivity=" + info.DiskActivityPercent +
                       "% GPU=" + (hasGpu ? info.GpuPercent + "%" : "n/a"));
            return info;
        }
    }
}