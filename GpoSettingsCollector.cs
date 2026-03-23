using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace WorkstationMonitor
{
    public class GpoSettingsCollector : CollectorBase
    {
        private static readonly string HtmlGpoDir = @"C:\Windows\Fayat\Collector\GPO";

        public List<GpoSettingInfo> GetSettings(string scope)
        {
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;
            string date = now.ToString("yyyy-MM-dd");
            string htmlPath = Path.Combine(HtmlGpoDir, serial + "_GPO_" + scope + "_" + date + ".html");

            if (!File.Exists(htmlPath))
            {
                Logger.Log("GetSettings [" + scope + "]: HTML non trouvé: " + htmlPath);
                return new List<GpoSettingInfo>();
            }

            // Détecter l'encodage : UTF-16 LE si BOM ff fe, sinon UTF-8
            var rawBytes = File.ReadAllBytes(htmlPath);
            System.Text.Encoding enc = System.Text.Encoding.UTF8;
            if (rawBytes.Length >= 2 && rawBytes[0] == 0xFF && rawBytes[1] == 0xFE)
                enc = System.Text.Encoding.Unicode; // UTF-16 LE
            else if (rawBytes.Length >= 2 && rawBytes[0] == 0xFE && rawBytes[1] == 0xFF)
                enc = System.Text.Encoding.BigEndianUnicode; // UTF-16 BE
            string html = enc.GetString(rawBytes);
            Logger.Log("GetSettings [" + scope + "]: HTML lu, " + html.Length + " chars");

            var results = ParseSettings(html, serial, now, scope);
            Logger.Log("GetSettings [" + scope + "]: " + results.Count + " paramètres extraits");
            return results;
        }

        private static List<GpoSettingInfo> ParseSettings(string html, string serial, DateTime now, string scope)
        {
            var results = new List<GpoSettingInfo>();

            // ── Regex pour les titres de section (he0..he4) et les tables info3 ──
            var titleRx = new Regex(
                @"<div[^>]*class=""(he\d)[^""]*""[^>]*>\s*<(?:span|div)[^>]*class=""sectionTitle""[^>]*>\s*([^<]+?)\s*</(?:span|div)>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            // Parser les tables info3 en gérant les tables imbriquées (subtable_frame)
            // La regex simple (.*?)</table> s'arrête au premier </table> de la sous-table
            // On utilise une méthode qui compte les ouvertures/fermetures de <table>
            var tableRx = new Regex(
                @"<table[^>]*class=""info3""[^>]*>",
                RegexOptions.IgnoreCase);

            // Collecter tous les matches avec leur position
            var allMatches = new List<(int pos, string type, string val, string inner)>();

            foreach (Match m in titleRx.Matches(html))
                allMatches.Add((m.Index, "title_" + m.Groups[1].Value.ToLower(), DecodeHtml(m.Groups[2].Value.Trim()), ""));

            // Extraire chaque table info3 en gérant les sous-tables imbriquées
            var tableOpen = new Regex(@"<table[^>]*/?>", RegexOptions.IgnoreCase);
            var tableClose = new Regex(@"</table>", RegexOptions.IgnoreCase);
            foreach (Match tableStart in tableRx.Matches(html))
            {
                int depth = 1;
                int scanPos = tableStart.Index + tableStart.Length;
                string tableContent = "";
                while (scanPos < html.Length && depth > 0)
                {
                    var nextOpen = tableOpen.Match(html, scanPos);
                    var nextClose = tableClose.Match(html, scanPos);
                    if (!nextClose.Success) break;
                    if (nextOpen.Success && nextOpen.Index < nextClose.Index)
                    {
                        depth++;
                        scanPos = nextOpen.Index + nextOpen.Length;
                    }
                    else
                    {
                        depth--;
                        if (depth == 0)
                        {
                            tableContent = html.Substring(
                                tableStart.Index + tableStart.Length,
                                nextClose.Index - tableStart.Index - tableStart.Length);
                            break;
                        }
                        scanPos = nextClose.Index + nextClose.Length;
                    }
                }
                if (!string.IsNullOrEmpty(tableContent))
                    allMatches.Add((tableStart.Index, "table", "", tableContent));
            }

            allMatches.Sort((a, b) => a.pos.CompareTo(b.pos));

            string category = "";
            string subCategory = "";

            foreach (var (pos, type, val, inner) in allMatches)
            {
                if (type == "title_he0") { category = val; subCategory = ""; }
                else if (type == "title_he1")
                {
                    // he1 = catégorie si rien encore, sinon sous-catégorie
                    // (ex: "Modèles d'administration" est he1 comme "Stratégies")
                    if (string.IsNullOrEmpty(category)) { category = val; subCategory = ""; }
                    else { subCategory = val; }
                }
                else if (type == "title_he2" || type == "title_he3" || type == "title_he4")
                {
                    subCategory = val;
                }
                else if (type == "table")
                {
                    string cat = !string.IsNullOrEmpty(category) ? category : subCategory;
                    ParseTable(inner, serial, now, scope, cat, subCategory, results);
                }
            }

            return results;
        }

        private static void ParseTable(string tableHtml, string serial, DateTime now,
            string scope, string category, string subCategory, List<GpoSettingInfo> results)
        {
            var rowRx = new Regex(@"<tr[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var cellRx = new Regex(@"<td[^>]*>(.*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

            // Table certificat = 5 colonnes avec "mise" dans un th (Émise à / Délivré par / Date exp / Rôles / OSG)
            bool isCertTable = Regex.IsMatch(tableHtml,
                @"<th[^>]*>[^<]*mise[^<]*<",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            // Table AppLocker = 6 colonnes (Action / Utilisateur / Nom / Type de règle / Exceptions / OSG)
            bool isAppLockerTable = !isCertTable && Regex.IsMatch(tableHtml,
                @"<th[^>]*>[^<]*action[^<]*</th>\s*<th[^>]*>[^<]*utilisateur[^<]*</th>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            // Table multi-colonnes générique : OSG gagnant en DERNIÈRE colonne header
            // ex: QoS (5 cols), Scripts, Groupes restreints, etc.
            // On ne prend que les <th> de la première ligne <tr> (pas les sous-tables)
            var firstTrMatch = Regex.Match(tableHtml, @"<tr[^>]*>(.*?)</tr>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var multiColThs = firstTrMatch.Success
                ? Regex.Matches(firstTrMatch.Groups[1].Value, @"<th[^>]*>(.*?)</th>",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline)
                : Regex.Matches("", @"<th>");
            bool isMultiColTable = !isCertTable && !isAppLockerTable
                && multiColThs.Count >= 4
                && Regex.IsMatch(StripTags(multiColThs[multiColThs.Count - 1].Groups[1].Value),
                    @"OSG|gagnant", RegexOptions.IgnoreCase);
            int multiColCount = isMultiColTable ? multiColThs.Count : 0;

            GpoSettingInfo lastMain = null;

            foreach (Match row in rowRx.Matches(tableHtml))
            {
                string rowHtml = row.Groups[1].Value;
                if (rowHtml.IndexOf("<th", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                var cells = new List<string>();
                foreach (Match cell in cellRx.Matches(rowHtml))
                {
                    string v = DecodeHtml(StripTags(cell.Groups[1].Value)).Trim();
                    cells.Add(v);
                }
                cells.RemoveAll(c => string.IsNullOrWhiteSpace(c));

                if (isCertTable && cells.Count >= 5)
                {
                    // Colonnes : 0=Emis a, 1=Delivre par, 2=Date exp, 3=Roles, 4=OSG
                    results.Add(new GpoSettingInfo
                    {
                        SerialNumber = serial,
                        CollectedAt = now,
                        Scope = scope,
                        Category = category,
                        SubCategory = "Certificats",
                        PolicyName = cells[0],
                        Value = cells[2],
                        WinningGPO = cells[4],
                        IsRegistry = false,
                        IsSubParam = false,
                    });
                }
                else if (isAppLockerTable && cells.Count >= 6)
                {
                    // 0=Action, 1=Utilisateur, 2=Nom, 3=Type, 4=Exceptions, 5=OSG
                    results.Add(new GpoSettingInfo
                    {
                        SerialNumber = serial,
                        CollectedAt = now,
                        Scope = scope,
                        Category = category,
                        SubCategory = subCategory,
                        PolicyName = cells[2],
                        Value = cells[0] + " | " + cells[1] + " | " + cells[3],
                        WinningGPO = cells[5],
                        IsRegistry = false,
                        IsSubParam = false,
                    });
                }
                else if (isMultiColTable && cells.Count >= 3)
                {
                    // Table générique multi-col (Scripts, QoS, Groupes restreints, etc.)
                    // Les lignes peuvent avoir moins de colonnes que les headers (cellules vides fusionnées)
                    // PolicyName=col[0], Value=col[1], WinningGPO=dernière colonne disponible
                    results.Add(new GpoSettingInfo
                    {
                        SerialNumber = serial,
                        CollectedAt = now,
                        Scope = scope,
                        Category = category,
                        SubCategory = subCategory,
                        PolicyName = cells[0],
                        Value = cells[1],
                        WinningGPO = cells[cells.Count - 1],
                        IsRegistry = false,
                        IsSubParam = false,
                    });
                }
                else if (!isCertTable && !isAppLockerTable && !isMultiColTable && cells.Count >= 3)
                {
                    // Ignorer les lignes où WinningGPO contient plusieurs GPOs séparées par des virgules
                    // (lignes de récapitulatif ou filtres WMI)
                    if (cells[2].Contains(",") && cells[2].Length > 50) continue;

                    lastMain = new GpoSettingInfo
                    {
                        SerialNumber = serial,
                        CollectedAt = now,
                        Scope = scope,
                        Category = category,
                        SubCategory = subCategory,
                        PolicyName = cells[0],
                        Value = cells[1],
                        WinningGPO = cells[2],
                        IsRegistry = subCategory.IndexOf("Registre", StringComparison.OrdinalIgnoreCase) >= 0,
                        IsSubParam = false,
                    };
                    results.Add(lastMain);
                }
                else if (!isCertTable && cells.Count == 2 && lastMain != null)
                {
                    // Détecter si c'est une ligne de serveurs (subtable avec "stratégie de groupe")
                    // ou un sous-param ADMX normal (valeur simple)
                    bool isServerRow = rowHtml.IndexOf("strat", StringComparison.OrdinalIgnoreCase) >= 0
                        && rowHtml.IndexOf("groupe", StringComparison.OrdinalIgnoreCase) >= 0
                        && rowHtml.IndexOf("subtable", StringComparison.OrdinalIgnoreCase) >= 0;

                    results.Add(new GpoSettingInfo
                    {
                        SerialNumber = serial,
                        CollectedAt = now,
                        Scope = scope,
                        Category = category,
                        SubCategory = subCategory,
                        PolicyName = lastMain.PolicyName + " → " + cells[0],
                        Value = isServerRow ? cells[0] : cells[1],
                        WinningGPO = isServerRow ? cells[1] : lastMain.WinningGPO,
                        IsRegistry = lastMain.IsRegistry,
                        IsSubParam = true,
                    });
                }
            }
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