using System;
using System.IO;
using System.Text;

namespace WorkstationMonitor
{
    public class HeartbeatCollector : CollectorBase
    {
        private static readonly string OutputDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WorkstationMonitor", "exports");

        public void WriteHeartbeat()
        {
            try
            {
                Directory.CreateDirectory(OutputDir);
                string serial = GetSerialNumber();
                string file   = Path.Combine(OutputDir, "Heartbeat_" + serial + ".txt");
                // Écrase le fichier à chaque fois — on ne garde que le dernier timestamp
                File.WriteAllText(file,
                    serial + ";" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Encoding.UTF8);
            }
            catch (Exception ex) { Logger.Log("WriteHeartbeat: " + ex.Message); }
        }
    }
}
