using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WorkstationMonitor
{
    // Extrait les préférences GPO depuis le HTML gpresult /h
    // Section "Préférences" → Raccourcis, Registre, Tâches planifiées, Imprimantes, etc.
    // Chaque item appliqué devient une ligne CSV avec ses propriétés en JSON
    public class GpoPreferencesCollector : CollectorBase
    {
        private static readonly string HtmlGpoDir = @"C:\Windows\Fayat\Collector\GPO";

        public List<GpoPrefInfo> GetPreferences(string scope)
        {
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;
            string date = now.ToString("yyyy-MM-dd");

            string htmlPath = Path.Combine(HtmlGpoDir,
                serial + "_GPO_" + scope + "_" + date + ".html");

            if (!File.Exists(htmlPath))
            {
                Logger.Log("GetPreferences [" + scope + "]: HTML non trouvé: " + htmlPath);
                return new List<GpoPrefInfo>();
            }

            var rawBytes = File.ReadAllBytes(htmlPath);
            System.Text.Encoding enc = System.Text.Encoding.UTF8;
            if (rawBytes.Length >= 2 && rawBytes[0] == 0xFF && rawBytes[1] == 0xFE)
                enc = System.Text.Encoding.Unicode;
            else if (rawBytes.Length >= 2 && rawBytes[0] == 0xFE && rawBytes[1] == 0xFF)
                enc = System.Text.Encoding.BigEndianUnicode;
            string html = enc.GetString(rawBytes);
            var results = ParsePreferences(html, serial, now, scope);
            Logger.Log("GetPreferences [" + scope + "]: " + results.Count + " items extraits.");
            return results;
        }

        // ── Parser principal ──────────────────────────────────────────────────
        private static List<GpoPrefInfo> ParsePreferences(string html, string serial,
            DateTime now, string scope)
        {
            var results = new List<GpoPrefInfo>();

            // Localiser la section "Préférences" dans le HTML
            int prefStart = FindSection(html, "Préférences");
            if (prefStart < 0)
            {
                Logger.Log("GetPreferences: section Préférences non trouvée.");
                return results;
            }

            // Trouver la section suivante "Objets de stratégie" pour délimiter
            int prefEnd = html.IndexOf("Objets de strat", prefStart, StringComparison.OrdinalIgnoreCase);
            if (prefEnd < 0) prefEnd = html.Length;

            string section = html.Substring(prefStart, prefEnd - prefStart);

            // ── Extraire les catégories (he2) : Raccourcis, Registre, Tâches... ──
            var catRx = new Regex(
                @"<(?:div|span)[^>]*class=""(?:he2|sectionTitle)""[^>]*>\s*(?:<[^>]+>)*([^<]+?)(?:</[^>]+>)*\s*</(?:div|span)>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            // Splitter la section par les blocs he2
            var he2Splits = SplitByClass(section, "he2");

            foreach (var (catTitle, catHtml) in he2Splits)
            {
                string category = DecodeHtml(StripTags(catTitle)).Trim();
                if (string.IsNullOrEmpty(category)) continue;

                // Dans chaque catégorie, trouver les items (he3)
                var he3Splits = SplitByClass(catHtml, "he3");
                foreach (var (itemTitle, itemHtml) in he3Splits)
                {
                    string itemName = DecodeHtml(StripTags(itemTitle)).Trim();
                    if (string.IsNullOrEmpty(itemName)) continue;

                    // Nettoyer le titre de l'item (enlever le préfixe "Raccourci (chemin...)")
                    itemName = CleanItemTitle(itemName, category);

                    // Extraire OSG gagnant
                    string winningGpo = ExtractWinningGpo(itemHtml);

                    // Extraire résultat
                    string result = ExtractResult(itemHtml);

                    // Extraire action
                    string action = ExtractTableValue(itemHtml, "Action");

                    // Extraire les propriétés selon la catégorie
                    var properties = ExtractProperties(itemHtml, category);

                    results.Add(new GpoPrefInfo
                    {
                        SerialNumber = serial,
                        CollectedAt = now,
                        Scope = scope,
                        Category = category,
                        ItemName = itemName,
                        WinningGPO = winningGpo,
                        Result = result,
                        Action = action,
                        Properties = SerializeJson(properties),
                    });
                }
            }

            return results;
        }

        // ── Localise une section par son titre dans le HTML ───────────────────
        private static int FindSection(string html, string title)
        {
            // Cherche <span class="sectionTitle">Préférences</span>
            int idx = html.IndexOf(title, StringComparison.OrdinalIgnoreCase);
            while (idx >= 0)
            {
                // Vérifier que c'est bien un titre de section
                int tagStart = html.LastIndexOf('<', idx);
                if (tagStart >= 0)
                {
                    string tag = html.Substring(tagStart, Math.Min(100, html.Length - tagStart));
                    if (tag.IndexOf("sectionTitle", StringComparison.OrdinalIgnoreCase) >= 0)
                        return tagStart;
                }
                idx = html.IndexOf(title, idx + 1, StringComparison.OrdinalIgnoreCase);
            }
            return -1;
        }

        // ── Splitpe le HTML par des divs d'une classe donnée ─────────────────
        private static List<(string title, string body)> SplitByClass(string html, string cls)
        {
            var result = new List<(string, string)>();
            // Chercher les divs avec cette classe (he2, he3, etc.)
            var divRx = new Regex(
                @"<div[^>]*class=""" + cls + @"[^""]*""[^>]*>(.*?)</div>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            // Trouver tous les blocs de cette classe avec leur contenu suivant
            var matches = new List<(int start, int end, string titleHtml)>();
            foreach (Match m in divRx.Matches(html))
            {
                matches.Add((m.Index, m.Index + m.Length, m.Groups[1].Value));
            }

            for (int i = 0; i < matches.Count; i++)
            {
                int bodyStart = matches[i].end;
                int bodyEnd = i + 1 < matches.Count ? matches[i + 1].start : html.Length;
                // Chercher le container div après le titre
                int containerStart = html.IndexOf("<div class=\"container\">", bodyStart,
                    Math.Min(200, bodyEnd - bodyStart), StringComparison.OrdinalIgnoreCase);
                if (containerStart < 0) containerStart = bodyStart;

                string body = html.Substring(containerStart, Math.Max(0, bodyEnd - containerStart));
                result.Add((matches[i].titleHtml, body));
            }

            return result;
        }

        // ── Extrait l'OSG gagnant ─────────────────────────────────────────────
        private static string ExtractWinningGpo(string html)
        {
            // <td scope="row"><b>OSG gagnant</b></td><td>NOM</td>
            var m = Regex.Match(html,
                @"OSG\s+gagnant[^<]*</(?:b|td)>\s*</td>\s*<td[^>]*>([^<]+)",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (m.Success) return DecodeHtml(m.Groups[1].Value.Trim());

            // Fallback: chercher après "OSG gagnant"
            var m2 = Regex.Match(html,
                @"OSG\s+gagnant.*?<td[^>]*>([^<]{3,80})</td>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return m2.Success ? DecodeHtml(m2.Groups[1].Value.Trim()) : "";
        }

        // ── Extrait le résultat (Opération réussie / Erreur) ──────────────────
        private static string ExtractResult(string html)
        {
            var m = Regex.Match(html,
                @"Résultat\s*:\s*([^<\r\n]{3,60})",
                RegexOptions.IgnoreCase);
            return m.Success ? DecodeHtml(m.Groups[1].Value.Trim()) : "";
        }

        // ── Extrait une valeur dans table.info par clé ────────────────────────
        private static string ExtractTableValue(string html, string key)
        {
            var m = Regex.Match(html,
                @"<td[^>]*>\s*" + Regex.Escape(key) + @"\s*</td>\s*<td[^>]*>([^<]+)",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return m.Success ? DecodeHtml(m.Groups[1].Value.Trim()) : "";
        }

        // ── Extrait toutes les propriétés depuis table.subtable ───────────────
        private static Dictionary<string, string> ExtractProperties(string html, string category)
        {
            var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Parser table.subtable : <tr><td>Clé</td><td>Valeur</td></tr>
            var tableRx = new Regex(
                @"<table[^>]*class=""subtable[^""]*""[^>]*>(.*?)</table>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match tbl in tableRx.Matches(html))
            {
                string tblHtml = tbl.Groups[1].Value;
                // Extraire les paires <tr><td>...</td><td>...</td></tr>
                var rowRx = new Regex(
                    @"<tr[^>]*>\s*(?:<td[^>]*>([^<]*)</td>\s*){2,}",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);

                foreach (Match row in rowRx.Matches(tblHtml))
                {
                    var cells = new List<string>();
                    foreach (Match td in Regex.Matches(row.Value,
                        @"<td[^>]*>(.*?)</td>",
                        RegexOptions.IgnoreCase | RegexOptions.Singleline))
                    {
                        string v = DecodeHtml(StripTags(td.Groups[1].Value)).Trim();
                        if (!string.IsNullOrEmpty(v)) cells.Add(v);
                    }

                    if (cells.Count >= 2)
                    {
                        string k = cells[0].TrimEnd(':').Trim();
                        string v = cells[1].Trim();
                        if (!string.IsNullOrEmpty(k) && k.Length < 100)
                            props[k] = v;
                    }
                    else if (cells.Count == 1 && cells[0].Length > 3)
                    {
                        // Ligne de texte seule (ex: "1. Démarrer un programme")
                        string k = "Note_" + props.Count;
                        props[k] = cells[0];
                    }
                }
            }

            // Pour les tâches planifiées, extraire aussi l'action (programme/script)
            if (category.IndexOf("Tâche", StringComparison.OrdinalIgnoreCase) >= 0 ||
                category.IndexOf("tache", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var scriptM = Regex.Match(html,
                    @"Programme/script\s*</td>\s*<td[^>]*>([^<]+)",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (scriptM.Success)
                    props["Script"] = DecodeHtml(scriptM.Groups[1].Value.Trim());
            }

            return props;
        }

        // ── Nettoie le titre d'un item ────────────────────────────────────────
        private static string CleanItemTitle(string title, string category)
        {
            // "Raccourci (chemin d'accès : C:\Users\...\SAGE_XRT.lnk)" → "SAGE_XRT"
            // "Élément de Registre (Chemin d'accès à la clé : HKCU\..., Nom : TaskbarSd)" → "TaskbarSd"
            // "Tâche programmée ... (nom : Installation_Printers_On_Site)" → "Installation_Printers_On_Site"

            // Chercher le nom entre parenthèses à la fin
            var mNom = Regex.Match(title, @"nom\s*:\s*([^)]+)\)", RegexOptions.IgnoreCase);
            if (mNom.Success) return mNom.Groups[1].Value.Trim();

            // Pour les raccourcis : extraire le nom de fichier du chemin
            var mPath = Regex.Match(title, @"chemin[^:]*:\s*([^)]+)\)", RegexOptions.IgnoreCase);
            if (mPath.Success)
            {
                string path = mPath.Groups[1].Value.Trim();
                string fname = Path.GetFileNameWithoutExtension(path);
                return string.IsNullOrEmpty(fname) ? path : fname;
            }

            // Pour le registre : extraire le nom de la valeur
            var mVal = Regex.Match(title, @"Nom de la valeur\s*:\s*([^)]+)\)", RegexOptions.IgnoreCase);
            if (mVal.Success) return mVal.Groups[1].Value.Trim();

            // Sinon nettoyer les parenthèses
            title = Regex.Replace(title, @"\s*\([^)]{0,200}\)", "").Trim();
            return title.Length > 80 ? title.Substring(0, 80) : title;
        }

        // ── Sérialise un dictionnaire en JSON minimaliste ─────────────────────
        private static string SerializeJson(Dictionary<string, string> props)
        {
            if (props.Count == 0) return "{}";
            var sb = new StringBuilder("{");
            bool first = true;
            foreach (var kv in props)
            {
                if (!first) sb.Append(',');
                sb.Append('"');
                sb.Append(EscapeJson(kv.Key));
                sb.Append("\":\"");
                sb.Append(EscapeJson(kv.Value));
                sb.Append('"');
                first = false;
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static string EscapeJson(string s)
        {
            return (s ?? "")
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }

        private static string StripTags(string html)
        {
            return Regex.Replace(html ?? "", @"<[^>]+>", "");
        }

        private static string DecodeHtml(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Replace("&nbsp;", " ").Replace("&amp;", "&")
                    .Replace("&lt;", "<").Replace("&gt;", ">")
                    .Replace("&quot;", "\"").Replace("&#39;", "'")
                    .Replace("&#233;", "é").Replace("&#201;", "É")
                    .Replace("&#232;", "è").Replace("&#234;", "ê")
                    .Replace("&#224;", "à").Replace("&#226;", "â")
                    .Replace("&#160;", " ").Replace("\u00a0", " ").Trim();
        }
    }
}