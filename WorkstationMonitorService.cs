using System.Linq;
using System;
using System.ServiceProcess;
using System.Timers;

namespace WorkstationMonitor
{
    public class WorkstationMonitorService : ServiceBase
    {
        private Timer _timerFast;
        private Timer _timerSlow;

        private readonly RamCollector _ramCollector;
        private readonly CpuCollector _cpuCollector;
        private readonly BatteryCollector _batteryCollector;
        private readonly DiskGpuCollector _diskGpuCollector;
        private readonly GpoCollector _gpoCollector;
        private readonly EventCollector _eventCollector;
        private readonly UserCollector _userCollector;
        private readonly AdminCollector _adminCollector;
        private readonly UserDetailCollector _userDetailCollector;
        private readonly GpoSettingsCollector _gpoSettingsCollector;
        private readonly GpoPreferencesCollector _gpoPreferencesCollector;
        private readonly CsvExporter _exporter;
        private readonly HeartbeatCollector _heartbeatCollector;
        private System.Timers.Timer _timerHeartbeat;

        public WorkstationMonitorService()
        {
            ServiceName = "WorkstationMonitor";
            _ramCollector = new RamCollector();
            _cpuCollector = new CpuCollector();
            _batteryCollector = new BatteryCollector();
            _diskGpuCollector = new DiskGpuCollector();
            _gpoCollector = new GpoCollector();
            _eventCollector = new EventCollector();
            _userCollector = new UserCollector();
            _adminCollector = new AdminCollector();
            _userDetailCollector = new UserDetailCollector();
            _gpoSettingsCollector = new GpoSettingsCollector();
            _gpoPreferencesCollector = new GpoPreferencesCollector();
            _exporter = new CsvExporter();
            _heartbeatCollector = new HeartbeatCollector();
        }

        protected override void OnStart(string[] args)
        {
            Logger.Log("Service démarré.");

            _gpoCollector.EnsureGpSvcLoggingEnabled();

            CollectFast();
            CollectSlow();

            _timerFast = new Timer(5 * 60 * 1000);
            _timerFast.Elapsed += (s, e) => CollectFast();
            _timerFast.AutoReset = true;
            _timerFast.Start();

            // Heartbeat toutes les minutes
            _heartbeatCollector.WriteHeartbeat();
            _timerHeartbeat = new Timer(60 * 1000);
            _timerHeartbeat.Elapsed += (s, e) => _heartbeatCollector.WriteHeartbeat();
            _timerHeartbeat.AutoReset = true;
            _timerHeartbeat.Start();

            _timerSlow = new Timer(60 * 60 * 1000);
            _timerSlow.Elapsed += (s, e) => CollectSlow();
            _timerSlow.AutoReset = true;
            _timerSlow.Start();
        }

        protected override void OnStop()
        {
            if (_timerFast != null) _timerFast.Stop();
            if (_timerSlow != null) _timerSlow.Stop();
            if (_timerHeartbeat != null) _timerHeartbeat.Stop();
            Logger.Log("Service arrêté.");
        }

        private void CollectFast()
        {
            try
            {
                Logger.Log("Collecte rapide: RAM...");
                _exporter.ExportRam(_ramCollector.GetRamInfo());

                Logger.Log("Collecte rapide: CPU...");
                _exporter.ExportCpu(_cpuCollector.GetCpuInfo());

                Logger.Log("Collecte rapide: Batterie...");
                _exporter.ExportBattery(_batteryCollector.GetBatteryInfo());

                Logger.Log("Collecte rapide: Disque & GPU...");
                _exporter.ExportDiskGpu(_diskGpuCollector.GetDiskGpuInfo());

                Logger.Log("Collecte rapide terminée.");
            }
            catch (Exception ex) { Logger.Log("Erreur collecte rapide: " + ex.Message); }
        }

        private void CollectSlow()
        {
            try
            {
                Logger.Log("Collecte lente (GPO, Logiciels, Utilisateurs, Admins)...");

                Logger.Log("gpupdate /force : démarrage...");
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "gpupdate.exe",
                        Arguments = "/force",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    using (var p = System.Diagnostics.Process.Start(psi))
                    {
                        bool finished = p.WaitForExit(180000);
                        Logger.Log("gpupdate /force : " + (finished ? "terminé (exit=" + p.ExitCode + ")" : "timeout"));
                    }
                }
                catch (Exception exGpu) { Logger.Log("gpupdate /force erreur: " + exGpu.Message); }

                var gpoData = _gpoCollector.GetGpoInfo();
                _exporter.ExportGpoHtml(gpoData);

                var settingsUser = _gpoSettingsCollector.GetSettings("User");
                Logger.Log("GetSettings [User]: " + settingsUser.Count + " paramètres");
                _exporter.ExportGpoSettings(settingsUser);

                var settingsComp = _gpoSettingsCollector.GetSettings("Computer");
                Logger.Log("GetSettings [Computer]: " + settingsComp.Count + " paramètres");
                _exporter.ExportGpoSettings(settingsComp);

                // Marquer les GPOs qui ont au moins un paramètre gagnant
                var allSettings = new System.Collections.Generic.List<GpoSettingInfo>();
                allSettings.AddRange(settingsUser);
                allSettings.AddRange(settingsComp);
                var winningGpos = new System.Collections.Generic.HashSet<string>(
                    allSettings.Where(s => !s.IsSubParam && !string.IsNullOrEmpty(s.WinningGPO))
                               .Select(s => s.WinningGPO),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var g in gpoData)
                    g.HasWinningParams = winningGpos.Contains(g.GpoName);
                Logger.Log("HasWinningParams: " + gpoData.FindAll(g => g.HasWinningParams).Count
                           + "/" + gpoData.Count + " GPOs avec paramètres gagnants");

                _exporter.ExportGpo(gpoData);
                _exporter.ExportGpoPreferences(_gpoPreferencesCollector.GetPreferences("User"));
                _exporter.ExportGpoPreferences(_gpoPreferencesCollector.GetPreferences("Computer"));
                _exporter.ExportEvents(_eventCollector.GetRecentEvents());
                _exporter.ExportUser(_userCollector.GetLoggedOnUser());
                _exporter.ExportUserDetail(_userDetailCollector.GetUserDetail());
                _exporter.ExportAdmins(_adminCollector.GetLocalAdmins());
                _exporter.ExportGpoExtensions(_gpoCollector.GetGpoExtensions());

                Logger.Log("Collecte lente terminée.");
            }
            catch (Exception ex) { Logger.Log("Erreur collecte lente: " + ex.Message); }
        }

        public void RunConsole()
        {
            OnStart(null);
            Console.WriteLine("Service en cours d'exécution. Appuyez sur Entrée pour arrêter.");
            Console.ReadLine();
            OnStop();
        }
    }
}