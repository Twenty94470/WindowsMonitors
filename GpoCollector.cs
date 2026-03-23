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
    public class GpoCollector : CollectorBase
    {
        public List<GpoInfo> GetGpoInfo()
        {
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;
            DateTime since = now.AddHours(-25);

            var results = new List<GpoInfo>();

            // Map GPO nom → Extension depuis les 4016 (7 derniers jours)
            // Map GPO nom → Extension depuis gpsvc.log (GUIDs → noms)
            // Plus fiable que les 4016 : couvre toutes les GPO y compris celles sans CSE dédié
            var guidMap = BuildGuidToExtensionNameMap();
            var gpoToExt = BuildGpoToExtFromGpSvcLog(guidMap);

            // Durées globales depuis 4004 (Computer) et 4006 (User)
            double? durC = null; DateTime? atC = null;
            double? durU = null; DateTime? atU = null;
            LoadGpoDurations(since, out durC, out atC, "Computer");
            LoadGpoDurations(since, out durU, out atU, "User");

            // ── Registre Machine ──────────────────────────────────────────────
            // HKLM\...\Group Policy\State\Machine\GPO-List
            // Contient TOUTES les GPO Computer : appliquées ET rejetées
            // avec AccessDenied, GPO-Disabled, WQLFilterPass pour le statut exact
            results.AddRange(ReadGpoFromRegistry(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State\Machine\GPO-List",
                "Computer", "", serial, now, durC, atC, gpoToExt));

            // ── Registre User (tous les SID sauf Machine) ─────────────────────
            try
            {
                using (RegistryKey stateKey = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State"))
                {
                    if (stateKey != null)
                    {
                        foreach (string sid in stateKey.GetSubKeyNames())
                        {
                            if (sid.Equals("Machine", StringComparison.OrdinalIgnoreCase)) continue;
                            string username = ResolveUsername(sid);
                            results.AddRange(ReadGpoFromRegistry(
                                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State\" + sid + @"\GPO-List",
                                "User", username, serial, now, durU, atU, gpoToExt));
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetGpoInfo User registry: " + ex.Message); }

            // ── Enrichir avec les durées individuelles depuis gpsvc.log ─────────
            // Parser MACHINE et USER séparément
            var gppDurationsMachine = GetGppDurations();  // Format avec ===
            var gppDurationsUser = GetGppDurationsUser(); // Format ParseRegistryFile

            // Combiner les deux listes
            var allGppDurations = new List<GppDurationInfo>();
            allGppDurations.AddRange(gppDurationsMachine);
            allGppDurations.AddRange(gppDurationsUser);

            // Construire DEUX index pour le matching :
            // 1. Par Type+Nom (pour Machine qui a les noms)
            // 2. Par Type+GUID (pour User qui a les GUID non résolus)
            var durMapByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var durMapByGuid = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var appliedAtMapByGuid = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var extFromDurMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var d in allGppDurations)
            {
                // Convertir "Machine" → "Computer" pour le matching
                string normalizedType = d.Type.Equals("Machine", StringComparison.OrdinalIgnoreCase)
                    ? "Computer"
                    : d.Type;

                // Index par nom (pour Machine)
                string keyByName = normalizedType + "|" + d.GpoName;
                if (!durMapByName.ContainsKey(keyByName))
                {
                    durMapByName[keyByName] = d.DurationMs;
                    if (!string.IsNullOrEmpty(d.ExtensionName))
                        extFromDurMap[keyByName] = d.ExtensionName;
                }

                // Index par GUID (pour User dont le nom est GPO_{GUID})
                // Extraire le GUID si le nom commence par "GPO_"
                if (d.GpoName.StartsWith("GPO_{") && d.GpoName.EndsWith("}"))
                {
                    string guidFromName = d.GpoName.Substring(4).Trim('{', '}').ToUpperInvariant();
                    string keyByGuid = normalizedType + "|" + guidFromName;
                    if (!durMapByGuid.ContainsKey(keyByGuid))
                    {
                        durMapByGuid[keyByGuid] = d.DurationMs;
                        appliedAtMapByGuid[keyByGuid] = d.ProcessedAt;  // Timestamp de traitement
                    }
                }
            }

            Logger.Log("GetGpoInfo: " + allGppDurations.Count + " durées disponibles (Machine: "
                + gppDurationsMachine.Count + ", User: " + gppDurationsUser.Count + ")");
            Logger.Log("GetGpoInfo: durMapByName=" + durMapByName.Count + ", durMapByGuid=" + durMapByGuid.Count);

            int enrichedCount = 0;
            int extensionCount = 0;

            foreach (var g in results)
            {
                // Essayer le matching par nom d'abord (pour Machine)
                string keyByName = g.Type + "|" + g.GpoName;

                // Enrichir la durée
                if (durMapByName.ContainsKey(keyByName))
                {
                    g.GppDurationMs = durMapByName[keyByName];
                    enrichedCount++;
                }
                // Si pas trouvé par nom, essayer par GUID (pour User)
                else if (!string.IsNullOrEmpty(g.GpoGuid))
                {
                    string keyByGuid = g.Type + "|" + g.GpoGuid.ToUpperInvariant();
                    if (durMapByGuid.ContainsKey(keyByGuid))
                    {
                        g.GppDurationMs = durMapByGuid[keyByGuid];
                        // Enrichir aussi AppliedAt avec le timestamp du log
                        if (appliedAtMapByGuid.ContainsKey(keyByGuid))
                            g.AppliedAt = appliedAtMapByGuid[keyByGuid];
                        enrichedCount++;
                    }
                }

                // Enrichir l'extension si elle est vide
                if (string.IsNullOrEmpty(g.Extension) && extFromDurMap.ContainsKey(keyByName))
                {
                    g.Extension = extFromDurMap[keyByName];
                    extensionCount++;
                }
            }

            Logger.Log("GetGpoInfo: " + enrichedCount + " GPO enrichies avec durées depuis gpsvc.log");
            Logger.Log("GetGpoInfo: " + extensionCount + " GPO enrichies avec extensions depuis gpsvc.log");

            // Trier : Computer avant User, Appliqué avant Rejeté, par Extension puis nom
            results.Sort((a, b) =>
            {
                int t = string.Compare(a.Type, b.Type, StringComparison.OrdinalIgnoreCase);
                if (t != 0) return t;
                bool aOk = (a.Status ?? "").StartsWith("Appliqué");
                bool bOk = (b.Status ?? "").StartsWith("Appliqué");
                if (aOk != bOk) return aOk ? -1 : 1;
                int e = string.Compare(a.Extension ?? "", b.Extension ?? "", StringComparison.OrdinalIgnoreCase);
                if (e != 0) return e;
                return string.Compare(a.GpoName, b.GpoName, StringComparison.OrdinalIgnoreCase);
            });

            return results;
        }

        // Lit toutes les GPO depuis une clé de registre GPO-List
        // Détermine le statut depuis AccessDenied, GPO-Disabled, WQLFilterPass
        private List<GpoInfo> ReadGpoFromRegistry(
            string regPath, string type, string userSid,
            string serial, DateTime now,
            double? duration, DateTime? appliedAt,
            Dictionary<string, string> gpoToExt)
        {
            var list = new List<GpoInfo>();
            try
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(regPath))
                {
                    if (root == null) return list;

                    foreach (string subName in root.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey key = root.OpenSubKey(subName))
                            {
                                if (key == null) continue;

                                string name = key.GetValue("DisplayName")?.ToString()
                                           ?? key.GetValue("GPOName")?.ToString() ?? "";
                                if (string.IsNullOrEmpty(name)) continue;

                                string guidRaw = key.GetValue("GPOID")?.ToString() ?? "";
                                string guid = guidRaw.Trim('{', '}');

                                // Statut depuis les flags registre
                                int accessDenied = GetRegDword(key, "AccessDenied");
                                int gpoDisabled = GetRegDword(key, "GPO-Disabled");
                                int wqlFilterPass = GetRegDword(key, "WQLFilterPass");
                                // WQL-Id non vide = filtre WMI configuré
                                string wqlId = key.GetValue("WQL-Id")?.ToString() ?? "";

                                string status;
                                if (gpoDisabled == 1)
                                    status = "Désactivé";
                                else if (accessDenied == 1)
                                    status = "Rejeté (sécurité)";
                                else if (!string.IsNullOrEmpty(wqlId) && wqlFilterPass == 0)
                                    status = "Rejeté (filtre WMI)";
                                else
                                    status = "Appliqué";

                                string ext = gpoToExt.ContainsKey(name) ? gpoToExt[name] : "";

                                list.Add(new GpoInfo
                                {
                                    SerialNumber = serial,
                                    Timestamp = now,
                                    GpoName = name,
                                    GpoGuid = guid,
                                    Type = type,
                                    UserSid = userSid,
                                    Extension = ext,
                                    Status = status,
                                    AppliedAt = appliedAt
                                });
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("ReadGpoFromRegistry(" + regPath + "): " + ex.Message); }
            return list;
        }

        private int GetRegDword(RegistryKey key, string valueName)
        {
            try
            {
                object val = key.GetValue(valueName);
                if (val == null) return -1;
                return Convert.ToInt32(val);
            }
            catch { return -1; }
        }

        private Dictionary<string, string> BuildGpoToExtensionMap(DateTime since)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var knownExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Scripts", "Wireless Group Policy", "Enterprise QoS",
                "Group Policy Registry", "Registre", "Security", "AdmPwd",
                "Software Installation", "Group Policy Services",
                "Group Policy Scheduled Tasks", "Microsoft Offline Files", "Group Policy Shortcuts"
            };
            try
            {
                string xmlFilter =
                    "<QueryList><Query Id='0' Path='Microsoft-Windows-GroupPolicy/Operational'>" +
                    "<Select Path='Microsoft-Windows-GroupPolicy/Operational'>" +
                    "*[System[EventID=4016 and TimeCreated[@SystemTime&gt;='" +
                    since.ToUniversalTime().ToString("o") + "']]]</Select></Query></QueryList>";

                using (var reader = new EventLogReader(new EventLogQuery(
                    "Microsoft-Windows-GroupPolicy/Operational", PathType.LogName, xmlFilter)))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            string desc = "";
                            try { desc = rec.FormatDescription() ?? ""; } catch { }
                            string extName = ExtractExtensionName(desc);
                            if (string.IsNullOrEmpty(extName)) { Logger.Log("GPO_EXT_MAP: extName vide pour desc=" + desc.Substring(0, Math.Min(80, desc.Length))); continue; }
                            if (!knownExt.Contains(extName)) { Logger.Log("GPO_EXT_MAP: extension inconnue='" + extName + "'"); continue; }
                            var gpoList = ExtractGpoNamesFromExtensionEvent(desc);
                            foreach (string gpoName in gpoList)
                                if (!map.ContainsKey(gpoName))
                                    map[gpoName] = extName;
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("BuildGpoToExtensionMap: " + ex.Message); }
            return map;
        }

        private void LoadGpoDurations(DateTime since, out double? duration,
            out DateTime? appliedAt, string type)
        {
            duration = null; appliedAt = null;
            int eventId = type == "User" ? 4006 : 4004;
            try
            {
                string xmlFilter =
                    "<QueryList><Query Id='0' Path='Microsoft-Windows-GroupPolicy/Operational'>" +
                    "<Select Path='Microsoft-Windows-GroupPolicy/Operational'>" +
                    "*[System[EventID=" + eventId + " and TimeCreated[@SystemTime&gt;='" +
                    since.ToUniversalTime().ToString("o") + "']]]</Select></Query></QueryList>";

                EventRecord latest = null;
                using (var reader = new EventLogReader(new EventLogQuery(
                    "Microsoft-Windows-GroupPolicy/Operational", PathType.LogName, xmlFilter)))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null) { if (latest != null) latest.Dispose(); latest = rec; }
                }
                if (latest != null) using (latest)
                    {
                        string desc = ""; try { desc = latest.FormatDescription() ?? ""; } catch { }
                        duration = ExtractDurationSeconds(desc); appliedAt = latest.TimeCreated;
                    }
            }
            catch { }
        }


        private bool IsRejectedSectionHeader(string line)
        {
            string lower = line.ToLowerInvariant();
            return lower.IndexOf("n'étaient pas applicables") >= 0
                || lower.IndexOf("n\u2019\u00e9taient pas applicables") >= 0
                || lower.IndexOf("were not applicable") >= 0
                || lower.IndexOf("filtr") >= 0;
        }

        private string NormalizeStatut(string motif)
        {
            string lower = motif.ToLowerInvariant();
            if (lower.IndexOf("wmi") >= 0) return "Rejeté (filtre WMI)";
            if (lower.IndexOf("sécurité") >= 0 || lower.IndexOf("security") >= 0
                || lower.IndexOf("refusé") >= 0 || lower.IndexOf("denied") >= 0) return "Rejeté (sécurité)";
            if (lower.IndexOf("vide") >= 0 || lower.IndexOf("empty") >= 0) return "Non appliqué (vide)";
            if (lower.IndexOf("désactivé") >= 0 || lower.IndexOf("disabled") >= 0) return "Désactivé";
            return "Rejeté (" + motif.Trim() + ")";
        }

        // ─────────────────────────────────────────────────────────────────────
        // Extensions CSE
        // ─────────────────────────────────────────────────────────────────────
        public List<GpoExtensionInfo> GetGpoExtensions()
        {
            var list = new List<GpoExtensionInfo>();
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;

            var knownExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Scripts", "Wireless Group Policy", "Enterprise QoS",
                "Group Policy Registry", "Registre", "Security", "AdmPwd",
                "Software Installation", "Group Policy Services",
                "Group Policy Scheduled Tasks", "Microsoft Offline Files",
                "Group Policy Shortcuts"
            };

            DateTime since5016 = now.AddHours(-25);
            DateTime since4016 = now.AddDays(-7);

            // Durées depuis les 5016
            var durByExt = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var timeByExt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var actByExt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                string xmlFilter =
                    "<QueryList><Query Id='0' Path='Microsoft-Windows-GroupPolicy/Operational'>" +
                    "<Select Path='Microsoft-Windows-GroupPolicy/Operational'>" +
                    "*[System[EventID=5016 and " +
                    "TimeCreated[@SystemTime&gt;='" + since5016.ToUniversalTime().ToString("o") + "']]]" +
                    "</Select></Query></QueryList>";

                var query = new EventLogQuery(
                    "Microsoft-Windows-GroupPolicy/Operational", PathType.LogName, xmlFilter);

                using (var reader = new EventLogReader(query))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            string desc = "";
                            try { desc = rec.FormatDescription() ?? ""; } catch { }

                            string extName = ExtractExtensionName(desc);
                            if (string.IsNullOrEmpty(extName)) continue;
                            if (Regex.IsMatch(extName, @"^\{[0-9A-Fa-f\-]{36}\}$")) continue;
                            if (!knownExtensions.Contains(extName)) continue;

                            double? ms = ExtractDurationMs(desc);

                            if (!timeByExt.ContainsKey(extName) ||
                                (rec.TimeCreated.HasValue && rec.TimeCreated.Value > timeByExt[extName]))
                            {
                                if (ms.HasValue) durByExt[extName] = ms.Value;
                                if (rec.TimeCreated.HasValue) timeByExt[extName] = rec.TimeCreated.Value;
                                if (rec.ActivityId.HasValue)
                                    actByExt[extName] = rec.ActivityId.Value.ToString("D");
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetGpoExtensions 5016: " + ex.Message); }

            // GPO listées depuis les 4016
            var gposByExt = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var hasChangesByExt = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            try
            {
                string xmlFilter =
                    "<QueryList><Query Id='0' Path='Microsoft-Windows-GroupPolicy/Operational'>" +
                    "<Select Path='Microsoft-Windows-GroupPolicy/Operational'>" +
                    "*[System[EventID=4016 and " +
                    "TimeCreated[@SystemTime&gt;='" + since4016.ToUniversalTime().ToString("o") + "']]]" +
                    "</Select></Query></QueryList>";

                var query = new EventLogQuery(
                    "Microsoft-Windows-GroupPolicy/Operational", PathType.LogName, xmlFilter);

                using (var reader = new EventLogReader(query))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            string desc = "";
                            try { desc = rec.FormatDescription() ?? ""; } catch { }

                            string extName = ExtractExtensionName(desc);
                            if (string.IsNullOrEmpty(extName)) continue;
                            if (!knownExtensions.Contains(extName)) continue;

                            if (!gposByExt.ContainsKey(extName))
                            {
                                gposByExt[extName] = ExtractGpoNamesFromExtensionEvent(desc);
                                hasChangesByExt[extName] =
                                    desc.IndexOf("modifications", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    desc.IndexOf("changes", StringComparison.OrdinalIgnoreCase) >= 0;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetGpoExtensions 4016: " + ex.Message); }

            foreach (string extName in durByExt.Keys)
            {
                list.Add(new GpoExtensionInfo
                {
                    SerialNumber = serial,
                    Timestamp = now,
                    Type = "Computer",
                    ExtensionName = extName,
                    Status = "Appliqué",
                    HasChanges = hasChangesByExt.ContainsKey(extName) && hasChangesByExt[extName],
                    DurationMs = durByExt[extName],
                    StartedAt = timeByExt.ContainsKey(extName) ? timeByExt[extName] : (DateTime?)null,
                    GpoNames = gposByExt.ContainsKey(extName) ? gposByExt[extName] : new List<string>()
                });
            }

            list.Sort((a, b) => (b.DurationMs ?? 0).CompareTo(a.DurationMs ?? 0));
            return list;
        }


        // ─────────────────────────────────────────────────────────────────────
        // GPP Trace logging — activation + parsing
        // ─────────────────────────────────────────────────────────────────────

        // Active le logging GPP pour toutes les extensions installées.
        // Écrit dans HKLM\SOFTWARE\Policies\Microsoft\Windows\Group Policy\{GUID}
        // TraceLevel=2, LogLevel=3, TraceFileMaxSize=16384, chemins des fichiers trace.
        // Appeler une seule fois au démarrage du service.
        // ─────────────────────────────────────────────────────────────────────
        // gpsvc.log — activation du debug GPO + parsing durées par GPO
        // ─────────────────────────────────────────────────────────────────────

        // Active le debug gpsvc.log via GPSvcDebugLevel=0x30002
        // Crée le répertoire de destination si absent.
        // Appeler une seule fois au démarrage du service.
        public void EnsureGpSvcLoggingEnabled()
        {
            try
            {
                // Créer le répertoire si absent (Windows ne le crée pas automatiquement)
                string logDir = System.IO.Path.Combine(
                    Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows",
                    @"debug\usermode");
                if (!System.IO.Directory.Exists(logDir))
                    System.IO.Directory.CreateDirectory(logDir);

                // Clé de debug
                const string diagPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Diagnostics";
                using (RegistryKey key = Registry.LocalMachine.CreateSubKey(
                    diagPath, RegistryKeyPermissionCheck.ReadWriteSubTree))
                {
                    if (key == null) return;
                    // 0x30002 = niveau debug complet avec timestamps
                    key.SetValue("GPSvcDebugLevel", 0x30002, RegistryValueKind.DWord);
                }
                Logger.Log("EnsureGpSvcLoggingEnabled: GPSvcDebugLevel=0x30002 configuré.");
            }
            catch (Exception ex) { Logger.Log("EnsureGpSvcLoggingEnabled: " + ex.Message); }
        }

        // Parse gpsvc.log et extrait la durée de traitement de chaque GPO.
        //
        // Logique :
        //   • Un bloc GPO commence par une ligne "ProcessGPO(Machine|User): ======"
        //   • La durée = timestamp du === suivant − timestamp du === courant
        //   • Le nom vient de "Found display name of: <NOM>"
        //   • Les extensions viennent de "Found extensions: [{GUID}...]"
        //   • Le type Machine/User vient du label dans ProcessGPO(...)
        //
        // Gestion de la taille : si le fichier dépasse 10 Mo après lecture, on le supprime
        // (il sera recréé au prochain cycle GPO).
        private List<GppDurationInfo> GetGppDurations()
        {
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;
            var result = new List<GppDurationInfo>();

            string logPath = System.IO.Path.Combine(
                Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows",
                @"debug\usermode\gpsvc.log");

            if (!System.IO.File.Exists(logPath)) return result;

            // Construire la map GUID → nom extension depuis le registre
            var extMap = BuildGuidToExtensionNameMap();

            List<string> lines = ReadGpSvcLogLines(logPath);
            Logger.Log("GetGppDurations: " + lines.Count + " lignes lues depuis gpsvc.log.");
            if (lines.Count == 0) return result;

            // ── Isoler le thread du cycle le plus récent ──────────────────────
            // Chercher le dernier "ProcessGPOs(Machine): Get N GPOs to process"
            // Exactement comme dans le script PowerShell qui fonctionne
            string mainThread = null;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var m = System.Text.RegularExpressions.Regex.Match(
                    lines[i], @"ProcessGPOs\(Machine\).*Get \d+ GPOs");
                if (m.Success)
                {
                    // Extraire le thread depuis le début de la ligne
                    var threadMatch = System.Text.RegularExpressions.Regex.Match(
                        lines[i], @"GPSVC\(([^)]+)\)");
                    if (threadMatch.Success)
                    {
                        mainThread = threadMatch.Groups[1].Value;
                        break;
                    }
                }
            }

            Logger.Log("GetGppDurations: thread détecté = '" + (mainThread ?? "NULL") + "'");
            if (mainThread == null)
            {
                // Log une ligne pour aider au diagnostic
                if (lines.Count > 0)
                    Logger.Log("GetGppDurations: exemple ligne[0] = " + lines[0]);
                Logger.Log("GetGppDurations: aucun thread ProcessGPOs trouvé.");
                return result;
            }

            // Filtrer sur ce thread
            var threadLines = new List<string>();
            string threadTag = "GPSVC(" + mainThread + ")";
            foreach (var l in lines)
                if (l.Contains(threadTag)) threadLines.Add(l);
            Logger.Log("GetGppDurations: " + threadLines.Count + " lignes sur thread " + mainThread);

            // ── Parser les blocs GPO ──────────────────────────────────────────
            // Regex de parsing d'une ligne : timestamp + message
            var lineRx = new System.Text.RegularExpressions.Regex(
                @"GPSVC\([^)]+\)\s+(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}:\d{3})\s+(.*)",
                System.Text.RegularExpressions.RegexOptions.Compiled);

            var sepRx = new System.Text.RegularExpressions.Regex(
                @"ProcessGPO\((Machine|User)\):\s+={10}",
                System.Text.RegularExpressions.RegexOptions.Compiled);

            var nameRx = new System.Text.RegularExpressions.Regex(
                @"Found display name of:\s+<(.+)>",
                System.Text.RegularExpressions.RegexOptions.Compiled);

            var extRx = new System.Text.RegularExpressions.Regex(
                @"Found extensions:\s+(.+)$",
                System.Text.RegularExpressions.RegexOptions.Compiled);

            var guidRx = new System.Text.RegularExpressions.Regex(
                @"\{([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}",
                System.Text.RegularExpressions.RegexOptions.Compiled);

            int i2 = 0;
            while (i2 < threadLines.Count)
            {
                string line = threadLines[i2];
                var sepMatch = sepRx.Match(line);
                if (!sepMatch.Success) { i2++; continue; }

                string gpoType = sepMatch.Groups[1].Value; // Machine | User
                DateTime? startTs = ParseGpSvcTimestamp(line, lineRx);

                string displayName = null;
                string extensionsRaw = null;
                DateTime? endTs = null;

                int j = i2 + 1;
                while (j < threadLines.Count)
                {
                    string next = threadLines[j];

                    // Fin du bloc = prochain séparateur ===
                    if (sepRx.IsMatch(next))
                    {
                        endTs = ParseGpSvcTimestamp(next, lineRx);
                        break;
                    }

                    var nm = nameRx.Match(next);
                    if (nm.Success) displayName = nm.Groups[1].Value.Trim();

                    var em = extRx.Match(next);
                    if (em.Success) extensionsRaw = em.Groups[1].Value;

                    j++;
                }

                if (displayName != null && startTs.HasValue && endTs.HasValue)
                {
                    // Résoudre les GUIDs en noms d'extension
                    var extNames = new List<string>();
                    if (extensionsRaw != null)
                    {
                        foreach (System.Text.RegularExpressions.Match gm
                            in guidRx.Matches(extensionsRaw))
                        {
                            string guid = gm.Groups[1].Value.ToUpperInvariant();
                            if (extMap.ContainsKey(guid) && !extNames.Contains(extMap[guid]))
                                extNames.Add(extMap[guid]);
                        }
                    }

                    double durationMs = (endTs.Value - startTs.Value).TotalMilliseconds;
                    if (durationMs < 0) durationMs = 0;

                    result.Add(new GppDurationInfo
                    {
                        SerialNumber = serial,
                        Timestamp = now,
                        Type = gpoType,
                        GpoName = displayName,
                        ExtensionName = string.Join(" | ", extNames),
                        DurationMs = Math.Round(durationMs, 0),
                        ProcessedAt = startTs.Value
                    });
                }

                i2 = j; // Avancer au prochain bloc
            }

            // Trier par durée décroissante
            result.Sort((a, b) => b.DurationMs.CompareTo(a.DurationMs));

            // ── Nettoyage : supprimer le log s'il dépasse 10 Mo ──────────────
            try
            {
                var fi = new System.IO.FileInfo(logPath);
                if (fi.Length > 10 * 1024 * 1024)
                {
                    fi.Delete();
                    Logger.Log("GetGppDurations: gpsvc.log supprimé (> 10 Mo).");
                }
            }
            catch { }

            Logger.Log("GetGppDurations: " + result.Count + " GPO parsées depuis gpsvc.log.");
            // Log les 3 premières pour valider
            foreach (var r in result.Take(3))
                Logger.Log("GetGppDurations: " + r.Type + " | " + r.GpoName + " | " + r.DurationMs + "ms");
            return result;
        }

        // ═════════════════════════════════════════════════════════════════════
        // PARSER GPO USER depuis gpsvc.log
        // Deux sources combinées :
        // 1. Blocs ProcessGPO(User): ====== (comme Machine) → durée par GUID via timestamps
        // 2. ParseRegistryFile: Entering/Leaving → durée registry.pol par GUID
        // La source 1 est prioritaire ; la source 2 complète les GPO manquantes
        private List<GppDurationInfo> GetGppDurationsUser()
        {
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;
            var result = new List<GppDurationInfo>();

            string logPath = System.IO.Path.Combine(
                Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows",
                @"debug\usermode\gpsvc.log");

            if (!System.IO.File.Exists(logPath)) return result;

            List<string> lines = ReadGpSvcLogLines(logPath);
            Logger.Log("GetGppDurationsUser: " + lines.Count + " lignes lues.");
            if (lines.Count == 0) return result;

            var lineRx = new System.Text.RegularExpressions.Regex(
                @"GPSVC\([^)]+\)\s+(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}:\d{3})\s+(.*)",
                System.Text.RegularExpressions.RegexOptions.Compiled);

            // ── Source 1 : blocs ProcessGPO(User): ====== ────────────────────
            // Trouver le thread du dernier cycle User
            string userThread = null;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var m = System.Text.RegularExpressions.Regex.Match(
                    lines[i], @"GPSVC\(([^)]+)\).*ProcessGPOs\(User\).*Get\s+\d+\s+GPOs");
                if (m.Success) { userThread = m.Groups[1].Value; break; }
            }

            if (userThread != null)
            {
                Logger.Log("GetGppDurationsUser: thread User = " + userThread);
                var threadLines = new List<string>();
                foreach (string l in lines)
                    if (l.IndexOf("GPSVC(" + userThread + ")", StringComparison.Ordinal) >= 0)
                        threadLines.Add(l);

                var sepRx = new System.Text.RegularExpressions.Regex(
                    @"ProcessGPO\(User\):\s+={10}",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var nameRx = new System.Text.RegularExpressions.Regex(
                    @"Found display name of:\s+<(.+)>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var extRx = new System.Text.RegularExpressions.Regex(
                    @"Found extensions:\s+(.+)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var guidPathRx = new System.Text.RegularExpressions.Regex(
                    @"Policies\\(\{[0-9A-Fa-f\-]{36}\})",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                int j = 0;
                while (j < threadLines.Count)
                {
                    if (!sepRx.IsMatch(threadLines[j])) { j++; continue; }

                    DateTime? startTs = ParseGpSvcTimestamp(threadLines[j], lineRx);
                    string gpoName = null;
                    string gpoGuid = null;

                    int k = j + 1;
                    while (k < threadLines.Count && !sepRx.IsMatch(threadLines[k]))
                    {
                        var mn = nameRx.Match(threadLines[k]);
                        if (mn.Success) gpoName = mn.Groups[1].Value.Trim();

                        // Chercher GUID dans les chemins de fichiers
                        if (gpoGuid == null)
                        {
                            var mg = guidPathRx.Match(threadLines[k]);
                            if (mg.Success)
                                gpoGuid = mg.Groups[1].Value.Trim('{', '}').ToUpperInvariant();
                        }
                        k++;
                    }

                    DateTime? endTs = k < threadLines.Count
                        ? ParseGpSvcTimestamp(threadLines[k], lineRx) : null;

                    if (startTs.HasValue && endTs.HasValue && gpoName != null)
                    {
                        double ms = Math.Max(0, (endTs.Value - startTs.Value).TotalMilliseconds);
                        result.Add(new GppDurationInfo
                        {
                            SerialNumber = serial,
                            Timestamp = now,
                            Type = "User",
                            GpoName = gpoName,
                            GpoGuid = gpoGuid ?? "",
                            ExtensionName = "ProcessGPO",
                            DurationMs = Math.Round(ms, 0),
                            ProcessedAt = startTs.Value,
                        });
                    }
                    j = k;
                }
                Logger.Log("GetGppDurationsUser (ProcessGPO): " + result.Count + " GPO.");
            }

            // ── Source 2 : ParseRegistryFile Entering/Leaving ─────────────────
            // Complète les GPO qui n'ont pas été capturées par les blocs ======
            var enterRx = new System.Text.RegularExpressions.Regex(
                @"ParseRegistryFile:\s+Entering with <.*\\Policies\\(\{[0-9A-Fa-f\-]{36}\})\\User\\registry\.pol>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var leaveRx = new System.Text.RegularExpressions.Regex(
                @"ParseRegistryFile:\s+Leaving\.",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            var inFlight = new Dictionary<string, System.Tuple<string, DateTime>>();

            foreach (string line in lines)
            {
                var tm = System.Text.RegularExpressions.Regex.Match(line, @"GPSVC\(([^)]+)\)");
                if (!tm.Success) continue;
                string thread = tm.Groups[1].Value;

                var em = enterRx.Match(line);
                if (em.Success)
                {
                    string guid = em.Groups[1].Value.Trim('{', '}').ToUpperInvariant();
                    DateTime? ts = ParseGpSvcTimestamp(line, lineRx);
                    if (ts.HasValue) inFlight[thread] = System.Tuple.Create(guid, ts.Value);
                    continue;
                }
                if (leaveRx.IsMatch(line) && inFlight.ContainsKey(thread))
                {
                    DateTime? endTs2 = ParseGpSvcTimestamp(line, lineRx);
                    if (endTs2.HasValue)
                    {
                        var d = inFlight[thread];
                        string guid = d.Item1;
                        // N'ajouter que si pas déjà capturé par Source 1
                        bool alreadyCaptured = result.Exists(r =>
                            !string.IsNullOrEmpty(r.GpoGuid) &&
                            r.GpoGuid.Equals(guid, StringComparison.OrdinalIgnoreCase));
                        if (!alreadyCaptured)
                        {
                            double ms2 = Math.Max(0, (endTs2.Value - d.Item2).TotalMilliseconds);
                            result.Add(new GppDurationInfo
                            {
                                SerialNumber = serial,
                                Timestamp = now,
                                Type = "User",
                                GpoName = "GPO_{" + guid + "}",
                                GpoGuid = guid,
                                ExtensionName = "Registre",
                                DurationMs = Math.Round(ms2, 0),
                                ProcessedAt = d.Item2,
                            });
                        }
                        inFlight.Remove(thread);
                    }
                }
            }

            Logger.Log("GetGppDurationsUser: total=" + result.Count + " GPO User (ProcessGPO + Registre).");
            foreach (var r in result.Take(5))
                Logger.Log("GetGppDurationsUser: " + r.GpoName + " | " + r.DurationMs + "ms | guid=" + r.GpoGuid);

            return result;
        }

        // Construit un dictionnaire GUID (sans accolades, uppercase) → Nom GPO
        // depuis le registre HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State
        private Dictionary<string, string> BuildGpoGuidToNameMap()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                // GPO Machine
                using (RegistryKey machineKey = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State\Machine\GPO-List"))
                {
                    if (machineKey != null)
                    {
                        foreach (string subName in machineKey.GetSubKeyNames())
                        {
                            try
                            {
                                using (RegistryKey key = machineKey.OpenSubKey(subName))
                                {
                                    if (key == null) continue;
                                    string name = key.GetValue("DisplayName")?.ToString() ?? "";
                                    string guidRaw = key.GetValue("GPOID")?.ToString() ?? "";
                                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(guidRaw))
                                    {
                                        string guid = guidRaw.Trim('{', '}').ToUpperInvariant();
                                        if (!map.ContainsKey(guid))
                                            map[guid] = name;
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }

                // GPO User (tous les SID)
                using (RegistryKey stateKey = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State"))
                {
                    if (stateKey != null)
                    {
                        foreach (string sid in stateKey.GetSubKeyNames())
                        {
                            if (sid.Equals("Machine", StringComparison.OrdinalIgnoreCase)) continue;

                            try
                            {
                                using (RegistryKey userKey = stateKey.OpenSubKey(sid + @"\GPO-List"))
                                {
                                    if (userKey == null) continue;
                                    foreach (string subName in userKey.GetSubKeyNames())
                                    {
                                        try
                                        {
                                            using (RegistryKey key = userKey.OpenSubKey(subName))
                                            {
                                                if (key == null) continue;
                                                string name = key.GetValue("DisplayName")?.ToString() ?? "";
                                                string guidRaw = key.GetValue("GPOID")?.ToString() ?? "";
                                                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(guidRaw))
                                                {
                                                    string guid = guidRaw.Trim('{', '}').ToUpperInvariant();
                                                    if (!map.ContainsKey(guid))
                                                        map[guid] = name;
                                                }
                                            }
                                        }
                                        catch { }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("BuildGpoGuidToNameMap: " + ex.Message); }

            Logger.Log("BuildGpoGuidToNameMap: " + map.Count + " GPO mappées (GUID → Nom)");
            return map;
        }

        // Parse le timestamp d'une ligne gpsvc.log
        // Format : "2026-02-24 23:06:41:512"
        private DateTime? ParseGpSvcTimestamp(string line,
            System.Text.RegularExpressions.Regex lineRx)
        {
            var m = lineRx.Match(line);
            if (!m.Success) return null;
            string raw = m.Groups[1].Value; // ex: "2026-02-24 23:06:41:512"
            // Remplacer le dernier ':' (séparateur ms) par '.'
            int lastColon = raw.LastIndexOf(':');
            if (lastColon < 0) return null;
            string normalized = raw.Substring(0, lastColon) + "." + raw.Substring(lastColon + 1);
            DateTime ts;
            if (DateTime.TryParseExact(normalized, "yyyy-MM-dd HH:mm:ss.fff",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out ts))
                return ts;
            return null;
        }

        // Lit gpsvc.log en UTF-16LE avec partage lecture (fichier en cours d'écriture)
        private List<string> ReadGpSvcLogLines(string path)
        {
            var lines = new List<string>();
            try
            {
                using (var fs = new System.IO.FileStream(path,
                    System.IO.FileMode.Open,
                    System.IO.FileAccess.Read,
                    System.IO.FileShare.ReadWrite))
                using (var sr = new System.IO.StreamReader(fs, System.Text.Encoding.Unicode))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                        lines.Add(line);
                }
            }
            catch (Exception ex) { Logger.Log("ReadGpSvcLogLines: " + ex.Message); }
            return lines;
        }

        // Construit GPO nom → extension principale depuis gpsvc.log
        // Utilise les GUIDs "Found extensions:" pour résoudre le nom lisible
        // Retourne un dictionnaire nom GPO → première extension lisible trouvée
        private Dictionary<string, string> BuildGpoToExtFromGpSvcLog(
            Dictionary<string, string> guidMap)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string logPath = System.IO.Path.Combine(
                Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows",
                @"debug\usermode\gpsvc.log");

            if (!System.IO.File.Exists(logPath)) return result;

            List<string> lines = ReadGpSvcLogLines(logPath);
            if (lines.Count == 0) return result;

            var nameRx = new System.Text.RegularExpressions.Regex(
                @"Found display name of:\s+<(.+)>",
                System.Text.RegularExpressions.RegexOptions.Compiled);
            var extRx = new System.Text.RegularExpressions.Regex(
                @"Found extensions:\s+(.+)$",
                System.Text.RegularExpressions.RegexOptions.Compiled);
            var guidRx = new System.Text.RegularExpressions.Regex(
                @"\{([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}",
                System.Text.RegularExpressions.RegexOptions.Compiled);

            string currentName = null;
            foreach (string line in lines)
            {
                var nm = nameRx.Match(line);
                if (nm.Success) { currentName = nm.Groups[1].Value.Trim(); continue; }

                var em = extRx.Match(line);
                if (em.Success && currentName != null)
                {
                    // Prendre la première extension lisible (ignorer 00000000-...)
                    foreach (System.Text.RegularExpressions.Match gm
                        in guidRx.Matches(em.Groups[1].Value))
                    {
                        string guid = gm.Groups[1].Value.ToUpperInvariant();
                        if (guid.StartsWith("00000000")) continue;
                        if (guidMap.ContainsKey(guid))
                        {
                            if (!result.ContainsKey(currentName))
                                result[currentName] = guidMap[guid];
                            break;
                        }
                    }
                    currentName = null;
                }
            }

            Logger.Log("BuildGpoToExtFromGpSvcLog: " + result.Count + " GPO enrichies.");
            return result;
        }


        // Construit GUID (uppercase sans accolades) → nom extension lisible
        // depuis HKLM\...\Winlogon\GPExtensions
        private Dictionary<string, string> BuildGuidToExtensionNameMap()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            const string path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\GPExtensions";
            try
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(path))
                {
                    if (root == null) return map;
                    foreach (string guid in root.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey k = root.OpenSubKey(guid))
                            {
                                if (k == null) continue;
                                string name = k.GetValue("")?.ToString() ?? "";
                                if (string.IsNullOrEmpty(name)) continue;
                                string cleanGuid = guid.Trim('{', '}').ToUpperInvariant();
                                if (!map.ContainsKey(cleanGuid))
                                    map[cleanGuid] = name;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("BuildGuidToExtensionNameMap: " + ex.Message); }
            return map;
        }




        private class GppDurationInfo
        {
            public string SerialNumber { get; set; }
            public DateTime Timestamp { get; set; }
            public string Type { get; set; }
            public string GpoName { get; set; }
            public string GpoGuid { get; set; }
            public string ExtensionName { get; set; }
            public double DurationMs { get; set; }
            public DateTime ProcessedAt { get; set; }
        }
    }
}