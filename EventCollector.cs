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
    public class EventCollector : CollectorBase
    {
        public List<EventInfo> GetRecentEvents()
        {
            var list = new List<EventInfo>();
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;
            DateTime since = now.AddHours(-25);

            list.AddRange(GetSoftwareEvents(serial, now, since));
            list.AddRange(GetServiceEvents(serial, now, since));
            list.AddRange(GetWindowsUpdateEvents(serial, now, since));
            list.AddRange(GetAdminGroupEvents(serial, now, since));

            // Dédoublonner :
            // - Sources Registry : même nom + date (pas l'heure car InstallDate = date seule)
            // - Autres sources : même catégorie + nom + type + heure à la minute
            return DistinctByKey(list, x =>
            {
                if (x.Source == "Registry")
                    return "Registry|" + x.Name + "|" + x.EventTime.ToString("yyyyMMdd");
                return x.EventCategory + "|" + x.Name + "|" + x.EventType + "|" + x.EventTime.ToString("yyyyMMddHHmm");
            });
        }

        private List<EventInfo> GetSoftwareEvents(string serial, DateTime now, DateTime since)
        {
            var list = new List<EventInfo>();
            list.AddRange(GetSoftwareFromEventLog(serial, now, since, "Application", new[] { 11707, 11724, 1033, 1034 }));
            list.AddRange(GetSoftwareFromEventLog(serial, now, since, "System", new[] { 1035 }));
            list.AddRange(GetSoftwareFromRegistry(serial, now, since));
            return list;
        }

        private List<EventInfo> GetServiceEvents(string serial, DateTime now, DateTime since)
        {
            var list = new List<EventInfo>();
            try
            {
                string xmlFilter =
                    "<QueryList><Query Id='0' Path='System'>" +
                    "<Select Path='System'>*[System[Provider[@Name='Service Control Manager'] " +
                    "and EventID=7045 and TimeCreated[@SystemTime&gt;='" +
                    since.ToUniversalTime().ToString("o") + "']]]</Select>" +
                    "</Query></QueryList>";

                var query = new EventLogQuery("System", PathType.LogName, xmlFilter);
                using (var reader = new EventLogReader(query))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            string desc = "";
                            try { desc = rec.FormatDescription() ?? ""; } catch { }

                            string serviceName = ExtractServiceValue(desc, "Service Name:\\s*(.+)");
                            string serviceFile = ExtractServiceValue(desc, "Service File Name:\\s*(.+)");

                            if (!string.IsNullOrEmpty(serviceName))
                            {
                                list.Add(new EventInfo
                                {
                                    SerialNumber = serial,
                                    Timestamp = now,
                                    EventType = "Installation",
                                    EventCategory = "Service",
                                    Name = serviceName,
                                    Details = serviceFile ?? "",
                                    EventTime = rec.TimeCreated ?? now,
                                    EventId = rec.Id,
                                    Source = rec.ProviderName ?? "Service Control Manager"
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetServiceEvents: " + ex.Message); }
            return list;
        }

        private List<EventInfo> GetWindowsUpdateEvents(string serial, DateTime now, DateTime since)
        {
            var list = new List<EventInfo>();
            // Chercher dans Setup ET System (ID 19/20 peuvent apparaître dans les deux)
            foreach (string logName in new[] { "Setup", "System" })
            {
                try
                {
                    string xmlFilter =
                        "<QueryList><Query Id='0' Path='" + logName + "'>" +
                        "<Select Path='" + logName + "'>*[System[Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] " +
                        "and (EventID=19 or EventID=20 or EventID=43 or EventID=44) " +
                        "and TimeCreated[@SystemTime>='" +
                        since.ToUniversalTime().ToString("o") + "']]]</Select>" +
                        "</Query></QueryList>";

                    var query = new EventLogQuery(logName, PathType.LogName, xmlFilter);
                    using (var reader = new EventLogReader(query))
                    {
                        EventRecord rec;
                        while ((rec = reader.ReadEvent()) != null)
                        {
                            using (rec)
                            {
                                string desc = "";
                                try { desc = rec.FormatDescription() ?? ""; } catch { }

                                string updateName = "";
                                string errorCode = "";

                                if (rec.Id == 20)
                                {
                                    // "Échec de l'installation : ... a échoué avec l'erreur 0xXXXX : NomUpdate"
                                    // Extraire le code d'erreur
                                    var mErr = Regex.Match(desc, @"erreur\s+(0x[0-9A-Fa-f]+)", RegexOptions.IgnoreCase);
                                    if (mErr.Success) errorCode = mErr.Groups[1].Value;
                                    // Extraire le nom (dernière partie après ":")
                                    var mName = Regex.Match(desc, @":\s*([^
:]+)\s*$", RegexOptions.Multiline);
                                    if (mName.Success) updateName = mName.Groups[1].Value.Trim();
                                }
                                else
                                {
                                    // ID 19 : "Installation réussie : ... : NomUpdate"
                                    var m = Regex.Match(desc, @":\s*(.+)$", RegexOptions.Multiline);
                                    if (m.Success) updateName = m.Groups[1].Value.Trim();
                                }
                                if (string.IsNullOrEmpty(updateName)) updateName = desc.Trim();

                                string eventType;
                                switch (rec.Id)
                                {
                                    case 19: eventType = "Installation réussie"; break;
                                    case 20: eventType = "Échec installation"; break;
                                    case 43: eventType = "Installation démarrée"; break;
                                    case 44: eventType = "Téléchargement démarré"; break;
                                    default: eventType = "Mise à jour"; break;
                                }

                                string details = string.IsNullOrEmpty(errorCode)
                                    ? desc.Trim()
                                    : "Erreur " + errorCode + " – " + desc.Trim();

                                list.Add(new EventInfo
                                {
                                    SerialNumber = serial,
                                    Timestamp = now,
                                    EventType = eventType,
                                    EventCategory = "WindowsUpdate",
                                    Name = updateName,
                                    Details = details,
                                    EventTime = rec.TimeCreated ?? now,
                                    EventId = rec.Id,
                                    Source = "WindowsUpdateClient"
                                });
                            }
                        }
                    }
                }
                catch (Exception ex) { Logger.Log("GetWindowsUpdateEvents(" + logName + "): " + ex.Message); }
            }
            Logger.Log("GetWindowsUpdateEvents: " + list.Count + " événements trouvés.");
            return list;
        }

        private List<EventInfo> GetAdminGroupEvents(string serial, DateTime now, DateTime since)
        {
            var list = new List<EventInfo>();
            try
            {
                string xmlFilter =
                    "<QueryList><Query Id='0' Path='Security'>" +
                    "<Select Path='Security'>*[System[(EventID=4732 or EventID=4733) " +
                    "and TimeCreated[@SystemTime>='" +
                    since.ToUniversalTime().ToString("o") + "']]]</Select>" +
                    "</Query></QueryList>";

                var query = new EventLogQuery("Security", PathType.LogName, xmlFilter);
                using (var reader = new EventLogReader(query))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            string desc = "";
                            try { desc = rec.FormatDescription() ?? ""; } catch { }

                            Logger.Log("AdminGroupEvent " + rec.Id + " raw: " + desc.Replace("\n", " | ").Substring(0, Math.Min(300, desc.Length)));

                            if (!desc.Contains("Administrators") &&
                                !desc.Contains("Administrateurs") &&
                                !desc.Contains("S-1-5-32-544"))
                                continue;

                            // Normaliser d'abord pour les espaces insécables
                            string normDesc = NormalizeEventText(desc);
                            string subjectAccount = ParseEventSection(normDesc, "Sujet", "Nom du compte");
                            // 4732 = "Domaine de comptes", 4733 = "Domaine du compte"
                            string subjectDomain = ParseEventSection(normDesc, "Sujet", "Domaine de comptes");
                            if (string.IsNullOrEmpty(subjectDomain))
                                subjectDomain = ParseEventSection(normDesc, "Sujet", "Domaine du compte");
                            string memberSid = ParseEventSection(normDesc, "Membre", "ID de sécurité");
                            string memberAccount = ParseEventSection(normDesc, "Membre", "Nom du compte");
                            string groupName = ParseEventSection(normDesc, "Groupe", "Nom du groupe");

                            // Si le nom du membre est vide, résoudre le SID en nom
                            string memberDisplay = (!string.IsNullOrEmpty(memberAccount) && memberAccount != "-")
                                ? memberAccount
                                : ResolveSid(memberSid);
                            if (string.IsNullOrEmpty(memberDisplay)) memberDisplay = memberSid;

                            string subjectDisplay = string.IsNullOrEmpty(subjectDomain)
                                ? subjectAccount
                                : subjectDomain + @"\" + subjectAccount;

                            string eventType = rec.Id == 4732 ? "Ajout" : "Suppression";
                            Logger.Log("AdminGroup parsed: subject=" + subjectAccount + " domain=" + subjectDomain + " member=" + memberDisplay + " group=" + groupName);

                            list.Add(new EventInfo
                            {
                                SerialNumber = serial,
                                Timestamp = now,
                                EventType = eventType,
                                EventCategory = "AdminGroup",
                                Name = memberDisplay ?? "Inconnu",
                                Details = eventType + " par " + (subjectDisplay ?? "Système")
                                                + " dans " + (groupName ?? "Administrateurs"),
                                EventTime = rec.TimeCreated ?? now,
                                EventId = rec.Id,
                                Source = rec.ProviderName ?? "Security"
                            });
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetAdminGroupEvents: " + ex.Message); }
            return list;
        }

        private List<EventInfo> GetSoftwareFromEventLog(
            string serial, DateTime now, DateTime since, string logName, int[] ids)
        {
            var list = new List<EventInfo>();
            try
            {
                string xmlFilter =
                    "<QueryList><Query Id='0' Path='" + logName + "'>" +
                    "<Select Path='" + logName + "'>*[System[TimeCreated[@SystemTime>='" +
                    since.ToUniversalTime().ToString("o") + "']]]</Select>" +
                    "</Query></QueryList>";

                var query = new EventLogQuery(logName, PathType.LogName, xmlFilter);
                using (var reader = new EventLogReader(query))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            bool found = false;
                            foreach (int id in ids) if (rec.Id == id) { found = true; break; }
                            if (!found) continue;

                            // Ignorer SPP (Software Protection Platform / licences Windows)
                            string provider = rec.ProviderName ?? "";
                            if (provider.IndexOf("Security-SPP", StringComparison.OrdinalIgnoreCase) >= 0)
                                continue;
                            string desc = "";
                            try { desc = rec.FormatDescription() ?? ""; } catch { }
                            string eventType = (rec.Id == 11724 || rec.Id == 1034)
                                ? "Désinstallation" : "Installation";
                            string productName = ExtractProductName(desc, rec.Id);
                            string version = ExtractVersion(desc);

                            list.Add(new EventInfo
                            {
                                SerialNumber = serial,
                                Timestamp = now,
                                EventType = eventType,
                                EventCategory = "Software",
                                Name = productName,
                                Details = "Version " + (version ?? "inconnue"),
                                EventTime = rec.TimeCreated ?? now,
                                EventId = rec.Id,
                                Source = rec.ProviderName ?? logName
                            });
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetSoftwareFromEventLog(" + logName + "): " + ex.Message); }
            return list;
        }

        private List<EventInfo> GetSoftwareFromRegistry(string serial, DateTime now, DateTime since)
        {
            var list = new List<EventInfo>();
            string[] keys = {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            foreach (string keyPath in keys)
            {
                try
                {
                    using (RegistryKey root = Registry.LocalMachine.OpenSubKey(keyPath))
                    {
                        if (root == null) continue;
                        foreach (string sub in root.GetSubKeyNames())
                        {
                            try
                            {
                                using (RegistryKey app = root.OpenSubKey(sub))
                                {
                                    if (app == null) continue;
                                    string installDateStr = app.GetValue("InstallDate")?.ToString() ?? "";
                                    if (string.IsNullOrEmpty(installDateStr)) continue;
                                    if (DateTime.TryParseExact(installDateStr, "yyyyMMdd", null,
                                        System.Globalization.DateTimeStyles.None, out DateTime installDate))
                                    {
                                        if (installDate < since) continue;
                                        string name = app.GetValue("DisplayName")?.ToString() ?? sub;
                                        string version = app.GetValue("DisplayVersion")?.ToString() ?? "";
                                        // Si installé aujourd'hui, utiliser CollectedAt comme heure
                                        // (InstallDate Registry n'a pas l'heure, juste la date)
                                        DateTime evtTime = installDate.Date == now.Date ? now : installDate;
                                        list.Add(new EventInfo
                                        {
                                            SerialNumber = serial,
                                            Timestamp = now,
                                            EventType = "Installation",
                                            EventCategory = "Software",
                                            Name = name,
                                            Details = "Version " + (string.IsNullOrEmpty(version) ? "inconnue" : version),
                                            EventTime = evtTime,
                                            EventId = 0,
                                            Source = "Registry"
                                        });
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }
            return list;
        }

        private string ExtractProductName(string desc, int eventId)
        {
            string[] patterns = {
                "produit\\s+\"([^\"]+)\"", "product\\s+\"([^\"]+)\"",
                "\"([^\"]+)\"\\s+a été",   "\"([^\"]{3,80})\"\\s+--"
            };
            foreach (string pat in patterns)
            {
                var m = Regex.Match(desc, pat, RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value;
            }
            string[] lines = desc.Split('\n');
            return lines.Length > 0 ? lines[0].Trim().TrimEnd('.') : "Event " + eventId;
        }

        private string ExtractVersion(string desc)
        {
            var m = Regex.Match(desc, @"(\d+\.\d+[\.\d]*)");
            return m.Success ? m.Groups[1].Value : "";
        }

        private string ExtractServiceValue(string text, string pattern)
        {
            try
            {
                var m = Regex.Match(text, pattern, RegexOptions.Multiline);
                return m.Success ? m.Groups[1].Value.Trim() : "";
            }
            catch { return ""; }
        }

        private string ExtractAdminValue(string text, string pattern)
        {
            try
            {
                var m = Regex.Match(text, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase);
                if (!m.Success) return "";
                string val = m.Groups[1].Value.Trim();
                int newline = val.IndexOf('\n');
                if (newline > 0) val = val.Substring(0, newline).Trim();
                return val;
            }
            catch { return ""; }
        }

        // Extrait la valeur d'un champ dans une section nommée d'un événement Windows
        private static string ResolveSid(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return "";
            try
            {
                var secId = new System.Security.Principal.SecurityIdentifier(sid);
                var account = secId.Translate(typeof(System.Security.Principal.NTAccount));
                return account?.Value ?? sid;
            }
            catch { return sid; }
        }

        // Normalise le texte d'un événement : supprime les espaces insécables,
        // caractères de contrôle et autres artefacts d'encodage Windows
        private static string NormalizeEventText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            // Remplacer espace insécable (U+00A0) et espace étroit (U+202F) par espace normal
            text = text.Replace('\u00a0', ' ').Replace('\u202f', ' ');
            // Supprimer les caractères de contrôle sauf \t \r \n
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '\t' || c == '\r' || c == '\n' || c >= ' ')
                    sb.Append(c);
            }
            return sb.ToString();
        }

        private static string ParseEventSection(string text, string section, string field)
        {
            try
            {
                text = NormalizeEventText(text);

                // Chercher le début de section — peut s'écrire "Sujet :" ou "Sujet:"
                int secIdx = -1;
                foreach (string sep in new[] { section + " :", section + ":" })
                {
                    secIdx = text.IndexOf(sep, StringComparison.OrdinalIgnoreCase);
                    if (secIdx >= 0) break;
                }
                if (secIdx < 0) return "";

                string secText = text.Substring(secIdx);
                string[] lines = secText.Split('\n');
                bool inSection = false;

                foreach (string rawLine in lines)
                {
                    string t = rawLine.Trim().Replace('\t', ' ');
                    // Compresser les espaces multiples (tab → espace → valeur)
                    while (t.Contains("  ")) t = t.Replace("  ", " ");

                    if (!inSection)
                    {
                        // Ligne de titre de section : commence par le nom et se termine par ":"
                        if (t.StartsWith(section, StringComparison.OrdinalIgnoreCase)
                            && (t.EndsWith(":") || t == section + " :"))
                        { inSection = true; continue; }
                        continue;
                    }

                    // Fin de section : ligne courte sans contenu de champ se terminant par ":"
                    if (t.EndsWith(":") && t.Length < 50
                        && t.IndexOf(' ') == t.Length - 2  // "Membre :"
                        || (t.EndsWith(":") && !t.Contains(" ") && t.Length < 30))
                        break;

                    // Chercher le champ dans la ligne
                    if (t.IndexOf(field, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        int colon = t.LastIndexOf(':');
                        if (colon >= 0)
                        {
                            string val = t.Substring(colon + 1).Trim();
                            if (!string.IsNullOrEmpty(val) && val != "-") return val;
                        }
                    }
                }
            }
            catch { }
            return "";
        }
    }
}