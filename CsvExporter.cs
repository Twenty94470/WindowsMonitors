using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WorkstationMonitor
{
    public class CsvExporter
    {
        private static readonly string OutputDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WorkstationMonitor", "exports");

        private const string Sep = ";";

        public CsvExporter() { Directory.CreateDirectory(OutputDir); }

        // ─────────────────────────────────────────────────────────────────────
        // RAM — avec % par rapport à la RAM totale machine
        // ─────────────────────────────────────────────────────────────────────
        public void ExportRam(RamInfo info)
        {
            string file = GetFilePath("RAM");
            bool isNew = !File.Exists(file);

            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "Timestamp",
                        "TotalRAM_GB", "UsedRAM_GB", "UsedRAM_Percent",
                        "Rank", "ProcessName", "InstanceCount", "RAM_MB", "RAM_Percent_Of_Total"
                    }));

                // Une ligne par processus avec les totaux répétés sur chaque ligne
                for (int i = 0; i < info.Top10Processes.Count; i++)
                {
                    var p = info.Top10Processes[i];
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(info.SerialNumber), Fmt(info.Timestamp),
                        Fmt(info.TotalRamGB, "F2"), Fmt(info.UsedRamGB, "F2"),
                        Fmt(info.UsedRamPercent, "F2"),
                        (i + 1).ToString(),
                        Esc(p.Name),
                        p.InstanceCount.ToString(),
                        Fmt(p.ValueMB, "F1"),
                        Fmt(p.RamPercentOfTotal, "F2")
                    }));
                }
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // CPU
        // ─────────────────────────────────────────────────────────────────────
        public void ExportCpu(CpuInfo info)
        {
            string file = GetFilePath("CPU");
            bool isNew = !File.Exists(file);

            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "Timestamp",
                        "CPU_Total_Percent", "DiskActivity_Percent", "GPU_Percent",
                        "Rank", "ProcessName", "InstanceCount", "CPU_Percent"
                    }));

                // Ligne globale (sans ProcessName) pour les graphiques
                sw.WriteLine(string.Join(Sep, new[]
                {
                    Esc(info.SerialNumber), Fmt(info.Timestamp),
                    Fmt(info.CpuTotalPercent, "F2"),
                    Fmt(info.DiskWritePercent, "F2"),
                    info.HasGpu ? Fmt(info.GpuPercent, "F2") : "",
                    "", "", "", ""   // Rank, ProcessName, InstanceCount, CPU_Percent vides
                }));

                // Une ligne par processus avec CPU total répété
                for (int i = 0; i < info.Top10Processes.Count; i++)
                {
                    var p = info.Top10Processes[i];
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(info.SerialNumber), Fmt(info.Timestamp),
                        Fmt(info.CpuTotalPercent, "F2"),
                        Fmt(info.DiskWritePercent, "F2"),
                        info.HasGpu ? Fmt(info.GpuPercent, "F2") : "",
                        (i + 1).ToString(), Esc(p.Name),
                        p.InstanceCount.ToString(), Fmt(p.CpuPercent, "F2")
                    }));
                }
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Batterie
        // ─────────────────────────────────────────────────────────────────────
        public void ExportBattery(BatteryInfo info)
        {
            string file = GetFilePath("Battery");
            bool isNew = !File.Exists(file);

            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "Timestamp",
                        "HasBattery", "ChargePercent", "Status", "PowerPlanName",
                        "DesignCapacity_mWh", "FullChargeCapacity_mWh", "WearLevel_Percent"
                    }));

                sw.WriteLine(string.Join(Sep, new[]
                {
                    Esc(info.SerialNumber), Fmt(info.Timestamp),
                    info.HasBattery ? "Oui" : "Non",
                    Fmt(info.ChargePercent, "F1"), Esc(info.Status), Esc(info.PowerPlanName),
                    info.DesignCapacity.ToString(), info.FullChargeCapacity.ToString(),
                    Fmt(info.WearLevelPercent, "F2")
                }));
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // GPO — avec Status (Appliqué / Rejeté / Erreur) et UserAccount
        // ─────────────────────────────────────────────────────────────────────
        public void ExportGpo(List<GpoInfo> gpos)
        {
            if (gpos == null || gpos.Count == 0) return;

            // ── Table GPO : une ligne par GPO ─────────────────────────────────
            string file = GetFilePath("GPO");
            bool isNew = !File.Exists(file);

            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "CollectedAt",
                        "GPO_Name", "GPO_GUID", "Type", "UserAccount",
                        "Status", "AppliedAt", "GppDuration_ms", "HasWinningParams"
                    }));

                foreach (var g in gpos)
                {
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(g.SerialNumber), Fmt(g.Timestamp),
                        Esc(g.GpoName), Esc(g.GpoGuid), Esc(g.Type),
                        Esc(g.UserSid ?? ""),
                        Esc(g.Status ?? "Inconnu"),
                        g.AppliedAt.HasValue ? Fmt(g.AppliedAt.Value) : "",
                        g.GppDurationMs.HasValue
                            ? g.GppDurationMs.Value.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) : "",
                        g.HasWinningParams ? "1" : "0"
                    }));
                }
            }

            // ── Table GPO_ExtensionLink : une ligne par extension par GPO ──────
            string fileE = GetFilePath("GPO_ExtensionLink");
            bool isNewE = !File.Exists(fileE);

            using (var sw = new StreamWriter(fileE, append: true, Encoding.UTF8))
            {
                if (isNewE)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "CollectedAt",
                        "GPO_Name", "Type", "ExtensionName"
                    }));

                foreach (var g in gpos)
                {
                    if (string.IsNullOrEmpty(g.Extension)) continue;
                    foreach (string ext in g.Extension.Split('|'))
                    {
                        string e = ext.Trim();
                        if (string.IsNullOrEmpty(e)) continue;
                        sw.WriteLine(string.Join(Sep, new[]
                        {
                            Esc(g.SerialNumber), Fmt(g.Timestamp),
                            Esc(g.GpoName), Esc(g.Type), Esc(e)
                        }));
                    }
                }
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Logiciels
        // ─────────────────────────────────────────────────────────────────────
        public void ExportEvents(List<EventInfo> items)
        {
            if (items == null || items.Count == 0) return;
            string file = GetFilePath("Event");
            bool isNew = !File.Exists(file);

            // Charger les clés déjà présentes pour éviter les doublons
            var existingKeys = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!isNew)
            {
                foreach (string line in System.IO.File.ReadLines(file, Encoding.UTF8).Skip(1))
                {
                    var parts = line.Split(new char[] { ';' }, 8);
                    if (parts.Length >= 8)
                    {
                        // Clé = EventType|Name|EventTime(seconde)
                        string key = (parts[2] + "|" + parts[5] + "|" + parts[6]).Substring(0,
                            Math.Min(80, (parts[2] + "|" + parts[5] + "|" + parts[6]).Length));
                        existingKeys.Add(key);
                    }
                }
            }

            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    { "SerialNumber","CollectedAt","EventType","EventCategory","Name","Details","EventTime","EventID","Source" }));
                foreach (var e in items)
                {
                    // Vérifier doublon avant écriture
                    string eKey = (e.EventType + "|" + e.Name + "|" + e.EventTime.ToString("yyyyMMddHHmmss"));
                    eKey = eKey.Length > 80 ? eKey.Substring(0, 80) : eKey;
                    if (existingKeys.Contains(eKey)) continue;
                    existingKeys.Add(eKey);
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(e.SerialNumber), Fmt(e.Timestamp), Esc(e.EventType),
                        Esc(e.EventCategory), Esc(e.Name), Esc(e.Details), Fmt(e.EventTime),
                        e.EventId.ToString(), Esc(e.Source)
                    }));
                }
            }
        }
        // ─────────────────────────────────────────────────────────────────────
        // Utilisateurs connectés
        // ─────────────────────────────────────────────────────────────────────
        public void ExportUser(List<UserInfo> users)
        {
            if (users == null || users.Count == 0) return;
            string file = GetFilePath("LoggedOnUsers");
            bool isNew = !File.Exists(file);
            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    { "SerialNumber","Timestamp","Username","Domain","SessionType","IsServiceAccount","SessionID" }));
                foreach (var u in users)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(u.SerialNumber), Fmt(u.Timestamp), Esc(u.Username), Esc(u.Domain),
                        Esc(u.SessionType), u.IsServiceAccount ? "Oui" : "Non", Esc(u.SessionId)
                    }));
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Administrateurs locaux
        // ─────────────────────────────────────────────────────────────────────
        public void ExportAdmins(List<AdminInfo> admins)
        {
            if (admins == null || admins.Count == 0) return;
            string file = GetFilePath("LocalAdmins");
            bool isNew = !File.Exists(file);
            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    { "SerialNumber","Timestamp","MemberName","MemberDomain","MemberType" }));
                foreach (var a in admins)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(a.SerialNumber), Fmt(a.Timestamp),
                        Esc(a.MemberName), Esc(a.MemberDomain), Esc(a.MemberType)
                    }));
            }
        }


        // ─────────────────────────────────────────────────────────────────────
        // Extensions CSE — un fichier séparé GPO_Extensions_AAAA-MM-JJ.csv
        // Structure :
        //   une ligne par extension (Scripts, Security…)
        //   + une ligne par GPO listée dans cette extension
        // ─────────────────────────────────────────────────────────────────────
        public void ExportGpoExtensions(List<GpoExtensionInfo> extensions)
        {
            if (extensions == null || extensions.Count == 0) return;

            string file = GetFilePath("GPO_Extensions");
            bool isNew = !File.Exists(file);

            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "Timestamp",
                        "Type",            // Computer / User
                        "ExtensionName",   // Scripts, Security, etc.
                        "Status",          // Appliqué / Erreur
                        "HasChanges",      // Oui = des modifications ont été détectées
                        "StartedAt",       // Heure de début
                        "Duration_ms",     // Durée en millisecondes
                        "GPO_Rank",        // Numéro de la GPO dans cette extension (vide pour ligne résumé)
                        "GPO_Name"         // Nom de la GPO (vide pour ligne résumé)
                    }));

                foreach (var ext in extensions)
                {
                    // Ligne résumé de l'extension
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(ext.SerialNumber), Fmt(ext.Timestamp),
                        Esc(ext.Type),
                        Esc(ext.ExtensionName),
                        Esc(ext.Status),
                        ext.HasChanges ? "Oui" : "Non",
                        ext.StartedAt.HasValue ? Fmt(ext.StartedAt.Value) : "",
                        ext.DurationMs.HasValue ? ext.DurationMs.Value.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) : "",
                        "", ""
                    }));

                    // Une ligne par GPO listée dans cette extension
                    for (int i = 0; i < ext.GpoNames.Count; i++)
                    {
                        sw.WriteLine(string.Join(Sep, new[]
                        {
                            Esc(ext.SerialNumber), Fmt(ext.Timestamp),
                            Esc(ext.Type),
                            Esc(ext.ExtensionName),
                            "", "", "", "",
                            (i + 1).ToString(),
                            Esc(ext.GpoNames[i])
                        }));
                    }
                }
            }
        }


        // ─────────────────────────────────────────────────────────────────────
        // Paramètres de stratégie GPO (extrait du HTML gpresult)
        // ─────────────────────────────────────────────────────────────────────
        public void ExportGpoSettings(List<GpoSettingInfo> settings)
        {
            if (settings == null || settings.Count == 0) return;

            string file = GetFilePath("GPO_Settings");
            bool isNew = !File.Exists(file);

            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "CollectedAt", "Scope",
                        "Category", "SubCategory",
                        "PolicyName", "Value", "WinningGPO",
                        "IsRegistry", "IsSubParam"
                    }));

                foreach (var s in settings)
                {
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(s.SerialNumber),
                        Fmt(s.CollectedAt),
                        Esc(s.Scope        ?? ""),
                        Esc(s.Category     ?? ""),
                        Esc(s.SubCategory  ?? ""),
                        Esc(s.PolicyName   ?? ""),
                        Esc(s.Value        ?? ""),
                        Esc(s.WinningGPO   ?? ""),
                        s.IsRegistry ? "1" : "0",
                        s.IsSubParam ? "1" : "0"
                    }));
                }
            }
        }


        // ─────────────────────────────────────────────────────────────────────
        // Préférences GPO (raccourcis, registre, tâches planifiées, etc.)
        // ─────────────────────────────────────────────────────────────────────
        public void ExportGpoPreferences(List<GpoPrefInfo> items)
        {
            if (items == null || items.Count == 0) return;

            string file = GetFilePath("GPO_Preferences");
            bool isNew = !File.Exists(file);

            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "CollectedAt", "Scope",
                        "Category", "ItemName", "WinningGPO",
                        "Result", "Action", "Properties"
                    }));

                foreach (var item in items)
                {
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        Esc(item.SerialNumber),
                        Fmt(item.CollectedAt),
                        Esc(item.Scope      ?? ""),
                        Esc(item.Category   ?? ""),
                        Esc(item.ItemName   ?? ""),
                        Esc(item.WinningGPO ?? ""),
                        Esc(item.Result     ?? ""),
                        Esc(item.Action     ?? ""),
                        Esc(item.Properties ?? "{}")
                    }));
                }
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────
        private string GetFilePath(string dataType)
        {
            return Path.Combine(OutputDir, dataType + "_" + DateTime.Now.ToString("yyyy-MM-dd") + ".csv");
        }

        private static string Esc(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.Contains(Sep) || value.Contains("\"") || value.Contains("\n"))
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        private static string Fmt(DateTime dt) { return dt.ToString("yyyy-MM-dd HH:mm:ss"); }
        private static string Fmt(double val, string format = "F2")
        {
            return val.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        }
        // ─────────────────────────────────────────────────────────────────────
        // Détails utilisateur (gpresult /r) — un enregistrement par collecte
        // ─────────────────────────────────────────────────────────────────────
        public void ExportUserDetail(UserDetailInfo info)
        {
            if (info == null) return;

            // ── Table UserDetail : une ligne par collecte ─────────────────────
            string file = GetFilePath("UserDetail");
            bool isNew = !File.Exists(file);

            using (var sw = new StreamWriter(file, append: true, System.Text.Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "CollectedAt",
                        "Username", "Domain", "OU",
                        "ComputerName", "ComputerDomain", "ComputerSite", "ComputerOU"
                    }));

                sw.WriteLine(string.Join(Sep, new[]
                {
                    Esc(info.SerialNumber),
                    Fmt(info.Timestamp),
                    Esc(info.Username       ?? ""),
                    Esc(info.Domain         ?? ""),
                    Esc(info.OU             ?? ""),
                    Esc(info.ComputerName   ?? ""),
                    Esc(info.ComputerDomain ?? ""),
                    Esc(info.ComputerSite   ?? ""),
                    Esc(info.ComputerOU     ?? "")
                }));
            }

            // ── Table UserGroups : User + Computer ────────────────────────────
            string fileG = GetFilePath("UserGroups");
            bool isNewG = !File.Exists(fileG);

            using (var sw = new StreamWriter(fileG, append: true, System.Text.Encoding.UTF8))
            {
                if (isNewG)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "CollectedAt", "Username", "GroupName", "Scope"
                    }));

                if (!string.IsNullOrEmpty(info.SecurityGroups))
                {
                    foreach (string g in info.SecurityGroups.Split('|'))
                    {
                        string group = g.Trim();
                        if (string.IsNullOrEmpty(group)) continue;
                        sw.WriteLine(string.Join(Sep, new[]
                        {
                            Esc(info.SerialNumber), Fmt(info.Timestamp),
                            Esc(info.Username ?? ""), Esc(group), "User"
                        }));
                    }
                }

                if (!string.IsNullOrEmpty(info.ComputerGroups))
                {
                    foreach (string g in info.ComputerGroups.Split('|'))
                    {
                        string group = g.Trim();
                        if (string.IsNullOrEmpty(group)) continue;
                        sw.WriteLine(string.Join(Sep, new[]
                        {
                            Esc(info.SerialNumber), Fmt(info.Timestamp),
                            Esc(info.ComputerName ?? ""), Esc(group), "Computer"
                        }));
                    }
                }
            }
        }


        // ─────────────────────────────────────────────────────────────────────
        // Rapport HTML GPO via gpresult — généré une fois par jour
        // C:\Windows\Fayat\Collector\GPO\<Serial>_GPO_Computer_AAAA-MM-JJ.html
        // C:\Windows\Fayat\Collector\GPO\<Serial>_GPO_User_AAAA-MM-JJ.html
        // ─────────────────────────────────────────────────────────────────────
        private static readonly string HtmlGpoDir = @"C:\Windows\Fayat\Collector\GPO";

        public void ExportGpoHtml(List<GpoInfo> gpos)
        {
            if (gpos == null || gpos.Count == 0) return;

            string date = DateTime.Now.ToString("yyyy-MM-dd");
            string serial = gpos[0].SerialNumber ?? Environment.MachineName;

            try { Directory.CreateDirectory(HtmlGpoDir); }
            catch (Exception ex) { Logger.Log("ExportGpoHtml: mkdir failed: " + ex.Message); return; }

            RunGpResult(serial, date, "Computer", "/scope computer");

            // En contexte SYSTEM, /scope user nécessite /user DOMAIN\login
            string interactiveUser = GetInteractiveUser();
            if (!string.IsNullOrEmpty(interactiveUser))
                RunGpResult(serial, date, "User", "/scope user /user \"" + interactiveUser + "\"");
            else
                Logger.Log("ExportGpoHtml [User]: aucun utilisateur interactif connecté.");
        }

        // Retourne "DOMAIN\user" de l'utilisateur interactif connecté sur la session Console.
        // Méthode 1 : Win32_ComputerSystem.UserName (le plus fiable)
        // Méthode 2 : owner du processus explorer.exe (fallback)
        private static string GetInteractiveUser()
        {
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher(
                    "SELECT UserName FROM Win32_ComputerSystem"))
                {
                    foreach (System.Management.ManagementObject o in s.Get())
                    {
                        string u = o["UserName"]?.ToString();
                        if (!string.IsNullOrEmpty(u))
                        {
                            Logger.Log("GetInteractiveUser: " + u);
                            return u;
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetInteractiveUser WMI: " + ex.Message); }

            try
            {
                using (var s = new System.Management.ManagementObjectSearcher(
                    "SELECT * FROM Win32_Process WHERE Name='explorer.exe'"))
                {
                    foreach (System.Management.ManagementObject o in s.Get())
                    {
                        var outArgs = new object[] { "", "" };
                        o.InvokeMethod("GetOwner", outArgs);
                        string user = outArgs[0]?.ToString();
                        string domain = outArgs[1]?.ToString();
                        if (!string.IsNullOrEmpty(user))
                        {
                            string result = string.IsNullOrEmpty(domain)
                                ? user : domain + "\\" + user;
                            Logger.Log("GetInteractiveUser explorer: " + result);
                            return result;
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetInteractiveUser explorer: " + ex.Message); }

            return null;
        }

        private static void RunGpResult(string serial, string date, string scope, string scopeArg)
        {
            string outPath = Path.Combine(HtmlGpoDir,
                serial + "_GPO_" + scope + "_" + date + ".html");

            if (File.Exists(outPath)) return; // Déjà généré aujourd'hui

            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "gpresult.exe",
                    Arguments = "/h \"" + outPath + "\" " + scopeArg + " /f",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };

                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    p.WaitForExit(30000); // timeout 30s
                    Logger.Log("ExportGpoHtml [" + scope + "]: exit=" + p.ExitCode + " → " + outPath);
                }
            }
            catch (Exception ex) { Logger.Log("ExportGpoHtml [" + scope + "]: " + ex.Message); }
        }


        // ─────────────────────────────────────────────────────────────────────
        // Disque + GPU
        // ─────────────────────────────────────────────────────────────────────
        public void ExportDiskGpu(DiskGpuInfo info)
        {
            if (info == null) return;
            string file = GetFilePath("DiskGpu");
            bool isNew = !File.Exists(file);
            using (var sw = new StreamWriter(file, append: true, Encoding.UTF8))
            {
                if (isNew)
                    sw.WriteLine(string.Join(Sep, new[]
                    {
                        "SerialNumber", "Timestamp",
                        "DiskActivity_Percent", "GPU_Percent", "HasGpu"
                    }));
                sw.WriteLine(string.Join(Sep, new[]
                {
                    Esc(info.SerialNumber), Fmt(info.Timestamp),
                    Fmt(info.DiskWritePercent, "F2"),
                    info.HasGpu ? Fmt(info.GpuPercent, "F2") : "",
                    info.HasGpu ? "1" : "0"
                }));
            }
        }

    }
}