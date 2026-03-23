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
    public class BatteryCollector : CollectorBase
    {
        // ─────────────────────────────────────────────────────────────────────
        // Batterie
        // ─────────────────────────────────────────────────────────────────────
        public BatteryInfo GetBatteryInfo()
        {
            var info = new BatteryInfo { SerialNumber = GetSerialNumber(), Timestamp = DateTime.Now };
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_Battery"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        info.HasBattery = true;
                        info.ChargePercent = Convert.ToDouble(obj["EstimatedChargeRemaining"]);
                        info.Status = BatteryStatusLabel(Convert.ToUInt16(obj["BatteryStatus"]));
                        break;
                    }
                }
            }
            catch { }

            if (!info.HasBattery) { info.Status = "Pas de batterie"; return info; }

            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    @"\\.\root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    { info.DesignCapacity = Convert.ToUInt64(obj["DesignedCapacity"]); break; }
                }
            }
            catch { }

            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    @"\\.\root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    { info.FullChargeCapacity = Convert.ToUInt64(obj["FullChargedCapacity"]); break; }
                }
            }
            catch { }

            if (info.DesignCapacity > 0 && info.FullChargeCapacity > 0)
                info.WearLevelPercent = Math.Round(
                    (1.0 - (double)info.FullChargeCapacity / info.DesignCapacity) * 100.0, 2);

            info.PowerPlanName = GetPowerPlanName();
            return info;
        }

        private static string BatteryStatusLabel(ushort s)
        {
            switch (s)
            {
                case 1: return "Décharge";
                case 2: return "Secteur (AC)";
                case 3: return "Charge complète";
                case 6: return "Charge";
                default: return "Status " + s;
            }
        }

        private string GetPowerPlanName()
        {
            try
            {
                var psi = new ProcessStartInfo("powercfg", "/getactivescheme")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using (var proc = Process.Start(psi))
                {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit();
                    var m = Regex.Match(output, @"\((.+)\)");
                    return m.Success ? m.Groups[1].Value.Trim() : output.Trim();
                }
            }
            catch { return "Inconnu"; }
        }

    }
}
