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
    public abstract class CollectorBase
    {

        // ─── Numéro de série (mis en cache) ─────────────────────────────────
        protected string _serialNumber;
        protected string GetSerialNumber()
        {
            if (_serialNumber != null) return _serialNumber;
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BIOS"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        _serialNumber = obj["SerialNumber"]?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(_serialNumber)) return _serialNumber;
                    }
                }
            }
            catch { }
            _serialNumber = Environment.MachineName;
            return _serialNumber;
        }

        protected bool IsAppliedSectionHeader(string line)
        {
            string lower = line.ToLowerInvariant();
            return lower.IndexOf("liste des objets") >= 0
                || lower.IndexOf("applicables :") >= 0 || lower.IndexOf("applicables:") >= 0
                || lower.IndexOf("the following group policy objects were applied") >= 0;
        }
        protected string ExtractExtensionName(string desc)
        {
            if (string.IsNullOrEmpty(desc)) return "";
            string firstLine = "";
            foreach (string l in desc.Split('\n'))
            {
                string t = l.Trim();
                if (t.Length > 0) { firstLine = t; break; }
            }
            if (string.IsNullOrEmpty(firstLine)) return "";

            firstLine = firstLine.Replace('\u2019', '\'').Replace('\u2018', '\'').Replace('\u02BC', '\'');

            int extIdx = firstLine.IndexOf("extension", StringComparison.OrdinalIgnoreCase);
            if (extIdx < 0) return "";

            int nameStart = extIdx + "extension".Length;
            while (nameStart < firstLine.Length &&
                   (firstLine[nameStart] == ' ' || firstLine[nameStart] == '\''))
                nameStart++;

            string rest = firstLine.Substring(nameStart);
            int endIdx = rest.Length;

            var mFr = Regex.Match(rest, @"\s+en\s+\d");
            if (mFr.Success && mFr.Index < endIdx) endIdx = mFr.Index;
            int procIdx = rest.IndexOf(" processing", StringComparison.OrdinalIgnoreCase);
            if (procIdx >= 0 && procIdx < endIdx) endIdx = procIdx;
            int compIdx = rest.IndexOf(" completed", StringComparison.OrdinalIgnoreCase);
            if (compIdx >= 0 && compIdx < endIdx) endIdx = compIdx;

            string name = rest.Substring(0, endIdx).Trim().TrimEnd('.');
            if (name.Length < 2 || name.Length > 80) return "";
            return name;
        }
        protected double? ExtractDurationMs(string desc)
        {
            var m = Regex.Match(desc, @"(\d+)\s*(?:milliseconds?|ms\b|millisecondes?)", RegexOptions.IgnoreCase);
            if (m.Success) return double.Parse(m.Groups[1].Value);
            m = Regex.Match(desc, @"(\d+)\s+second", RegexOptions.IgnoreCase);
            if (m.Success) return double.Parse(m.Groups[1].Value) * 1000.0;
            return null;
        }
        protected double? ExtractDurationSeconds(string desc)
        {
            var m = Regex.Match(desc, @"(\d+)\s+second", RegexOptions.IgnoreCase);
            if (m.Success) return double.Parse(m.Groups[1].Value);
            m = Regex.Match(desc, @"(\d+)\s*(?:milliseconds?|ms\b|millisecondes?)", RegexOptions.IgnoreCase);
            if (m.Success) return Math.Round(double.Parse(m.Groups[1].Value) / 1000.0, 3);
            return null;
        }
        protected List<string> ExtractGpoNamesFromExtensionEvent(string desc)
        {
            var gpos = new List<string>();
            bool inList = false;
            foreach (string rawLine in desc.Split('\n'))
            {
                string trimmed = rawLine.Trim();

                // Ne PAS réinitialiser inList sur ligne vide :
                // dans les 4016 il y a une ligne vide entre le header et les GPO
                if (string.IsNullOrEmpty(trimmed)) continue;

                if (IsAppliedSectionHeader(trimmed)) { inList = true; continue; }
                if (!inList) continue;

                // Ignorer les métadonnées entre parenthèses ex: "(Aucune modification...)"
                if (trimmed.StartsWith("(") && trimmed.EndsWith(")")) continue;

                bool isIndented = rawLine.StartsWith("\t") || rawLine.StartsWith("    ");
                if (isIndented) continue;

                if (trimmed.Length >= 2) gpos.Add(trimmed);
            }
            return gpos;
        }
        protected string ResolveUsername(string sid)
        {
            try
            {
                var sidObj = new System.Security.Principal.SecurityIdentifier(sid);
                var account = (System.Security.Principal.NTAccount)sidObj.Translate(
                    typeof(System.Security.Principal.NTAccount));
                return account.Value;
            }
            catch { return sid; }
        }

        protected static List<T> DistinctByKey<T>(List<T> source, Func<T, string> keySelector)
        {
            var seen = new HashSet<string>();
            var result = new List<T>();
            foreach (T item in source)
                if (seen.Add(keySelector(item)))
                    result.Add(item);
            return result;
        }

    }
}
