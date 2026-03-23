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
    internal class ProcessGroup
    {
        public string Name { get; set; }
        public int InstanceCount { get; set; }
        public int MainPid { get; set; }
        public double TotalRamMB { get; set; }
        public double TotalCpuPercent { get; set; }
    }
    // Événement GPP parsé depuis un fichier trace
    internal class GppEvent
    {
        public DateTime Time { get; set; }
        public string Pid { get; set; }
        public string Tid { get; set; }
        public string Message { get; set; }
    }
}