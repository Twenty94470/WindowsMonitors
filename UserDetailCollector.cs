using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;

namespace WorkstationMonitor
{
    public class UserDetailCollector : CollectorBase
    {
        private static readonly string HtmlGpoDir = @"C:\Windows\Fayat\Collector\GPO";

        public UserDetailInfo GetUserDetail()
        {
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;
            string date = now.ToString("yyyy-MM-dd");

            // ── HTML User ──────────────────────────────────────────────────
            string htmlUserPath = Path.Combine(HtmlGpoDir,
                serial + "_GPO_User_" + date + ".html");

            UserDetailInfo info = null;
            if (File.Exists(htmlUserPath))
            {
                var rawBytes = File.ReadAllBytes(htmlUserPath);
                System.Text.Encoding enc = System.Text.Encoding.UTF8;
                if (rawBytes.Length >= 2 && rawBytes[0] == 0xFF && rawBytes[1] == 0xFE)
                    enc = System.Text.Encoding.Unicode;
                else if (rawBytes.Length >= 2 && rawBytes[0] == 0xFE && rawBytes[1] == 0xFF)
                    enc = System.Text.Encoding.BigEndianUnicode;
                string html = enc.GetString(rawBytes);
                info = ParseGpResultHtml(html, serial, now);
            }
            else
            {
                Logger.Log("GetUserDetail: HTML User non trouvé: " + htmlUserPath);
                info = new UserDetailInfo { SerialNumber = serial, Timestamp = now };
            }

            // ── HTML Computer : infos machine + groupes ordinateur ──────────
            string htmlCompPath = Path.Combine(HtmlGpoDir,
                serial + "_GPO_Computer_" + date + ".html");

            if (File.Exists(htmlCompPath))
            {
                var rawBytes = File.ReadAllBytes(htmlCompPath);
                System.Text.Encoding enc = System.Text.Encoding.UTF8;
                if (rawBytes.Length >= 2 && rawBytes[0] == 0xFF && rawBytes[1] == 0xFE)
                    enc = System.Text.Encoding.Unicode;
                else if (rawBytes.Length >= 2 && rawBytes[0] == 0xFE && rawBytes[1] == 0xFF)
                    enc = System.Text.Encoding.BigEndianUnicode;
                string html = enc.GetString(rawBytes);
                ParseComputerHtml(html, info);
            }

            return info;
        }

        private static UserDetailInfo ParseGpResultHtml(string html, string serial, DateTime now)
        {
            var info = new UserDetailInfo
            {
                SerialNumber = serial,
                Timestamp = now,
            };

            // ── Extraire les paires Label / Valeur depuis <table class="info"> ──
            // Structure : <tr><td><strong>Label</strong></td><td>Valeur</td></tr>
            var rowRx = new Regex(
                @"<tr>\s*<td[^>]*>\s*<strong>([^<]+)</strong>\s*</td>\s*<td[^>]*>(.*?)</td>\s*</tr>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match row in rowRx.Matches(html))
            {
                // Normaliser l'apostrophe typographique → ASCII pour les comparaisons
                string label = DecodeHtml(row.Groups[1].Value).Trim()
                    .Replace("\u2019", "'")  // apostrophe typographique droite
                    .Replace("\u2018", "'")  // apostrophe typographique gauche
                    .Replace("\u00a0", " "); // espace insécable
                string value = row.Groups[2].Value; // HTML brut de la cellule valeur

                if (ContainsLabel(label, "Nom d'utilisateur", "Nom utilisateur", "User Name"))
                {
                    info.Username = DecodeHtml(StripTags(value)).Trim();
                }
                else if (ContainsLabel(label, "Domaine", "Domain"))
                {
                    info.Domain = DecodeHtml(StripTags(value)).Trim();
                }
                else if (ContainsLabel(label, "Unité d'organisation", "Organizational Unit"))
                {
                    info.OU = DecodeHtml(StripTags(value)).Trim();
                }
                else if (ContainsLabel(label, "Adhésion au groupe", "Security Group"))
                {
                    // Les groupes sont dans <div id="showItem">G1<br/>G2<br/>...</div>
                    var showDiv = Regex.Match(value,
                        @"<div[^>]*id=""showItem""[^>]*>(.*?)</div>",
                        RegexOptions.IgnoreCase | RegexOptions.Singleline);

                    string groupsHtml = showDiv.Success ? showDiv.Groups[1].Value : value;

                    // Séparer sur <br/>
                    var groups = new List<string>();
                    foreach (string g in Regex.Split(groupsHtml,
                        @"<br\s*/?>", RegexOptions.IgnoreCase))
                    {
                        string clean = DecodeHtml(StripTags(g)).Trim();
                        if (!string.IsNullOrEmpty(clean))
                            groups.Add(clean);
                    }
                    info.SecurityGroups = string.Join(" | ", groups);
                }
            }

            Logger.Log("GetUserDetail parsed: user=" + info.Username
                + " domain=" + info.Domain
                + " ou=" + (info.OU ?? "(vide)")
                + " groups=" + (string.IsNullOrEmpty(info.SecurityGroups)
                    ? "0" : (info.SecurityGroups.Split('|').Length).ToString()));

            return info;
        }

        private static bool ContainsLabel(string label, params string[] candidates)
        {
            foreach (var c in candidates)
                if (label.IndexOf(c, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        private static string StripTags(string html)
        {
            return Regex.Replace(html, @"<[^>]+>", "");
        }

        private static string DecodeHtml(string s)
        {
            return s.Replace("&nbsp;", " ")
                    .Replace("&amp;", "&")
                    .Replace("&lt;", "<")
                    .Replace("&gt;", ">")
                    .Replace("&quot;", "\"")
                    .Replace("&#39;", "'")
                    .Replace("&#233;", "é")
                    .Replace("&#201;", "É")
                    .Replace("\u00a0", " ");
        }

        private static string GetInteractiveUserLogin()
        {
            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT UserName FROM Win32_ComputerSystem"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        string u = o["UserName"]?.ToString();
                        if (!string.IsNullOrEmpty(u)) return u;
                    }
                }
            }
            catch { }
            return null;
        }
        private static void ParseComputerHtml(string html, UserDetailInfo info)
        {
            var rowRx = new Regex(
                @"<tr>\s*<td[^>]*>\s*<strong>([^<]+)</strong>\s*</td>\s*<td[^>]*>(.*?)</td>\s*</tr>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match row in rowRx.Matches(html))
            {
                string label = DecodeHtml(row.Groups[1].Value).Trim()
                    .Replace("\u2019", "'").Replace("\u00a0", " ");
                string value = row.Groups[2].Value;

                if (ContainsLabel(label, "Nom de l'ordinateur", "Computer Name"))
                    info.ComputerName = DecodeHtml(StripTags(value)).Trim();
                else if (ContainsLabel(label, "Domaine", "Domain") && string.IsNullOrEmpty(info.ComputerDomain))
                    info.ComputerDomain = DecodeHtml(StripTags(value)).Trim();
                else if (ContainsLabel(label, "Site"))
                    info.ComputerSite = DecodeHtml(StripTags(value)).Trim();
                else if (ContainsLabel(label, "Unité d'organisation", "Organizational Unit") && string.IsNullOrEmpty(info.ComputerOU))
                    info.ComputerOU = DecodeHtml(StripTags(value)).Trim();
                else if (ContainsLabel(label, "Adhésion au groupe", "Security Group") && string.IsNullOrEmpty(info.ComputerGroups))
                {
                    // Les groupes sont dans un div class="container" avec des >texte< séparés
                    var containerMatch = Regex.Match(value,
                        @"<div[^>]*class=""container""[^>]*>(.*?)</div>",
                        RegexOptions.IgnoreCase | RegexOptions.Singleline);
                    string groupsHtml = containerMatch.Success ? containerMatch.Groups[1].Value : value;

                    // Extraire tous les textes >texte< non vides
                    var groups = new List<string>();
                    foreach (Match m in Regex.Matches(groupsHtml, @">([^<]+)<"))
                    {
                        string g = DecodeHtml(m.Groups[1].Value).Trim();
                        if (string.IsNullOrEmpty(g) || g == "masquer" || g == "afficher") continue;
                        // Garder seulement les groupes reconnaissables
                        if (g.Contains("\\") || g == "Tout le monde" || g.StartsWith("S-1-5-")
                            || g.Contains("AUTORITE") || g.Contains("BUILTIN") || g.Contains("Étiquette"))
                            groups.Add(g);
                    }
                    info.ComputerGroups = string.Join(" | ", groups);
                    Logger.Log("ParseComputerHtml: " + groups.Count + " groupes machine");
                }
            }

            // Fallback si Domaine non trouvé séparément (peut être dans Nom ordinateur)
            if (string.IsNullOrEmpty(info.ComputerDomain) && !string.IsNullOrEmpty(info.ComputerName))
            {
                int bs = info.ComputerName.IndexOf('\\');
                if (bs >= 0) info.ComputerDomain = info.ComputerName.Substring(0, bs);
            }
        }

    }
}