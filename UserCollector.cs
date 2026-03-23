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
    public class UserCollector : CollectorBase
    {
        // ─────────────────────────────────────────────────────────────────────
        // Utilisateurs connectés
        // ─────────────────────────────────────────────────────────────────────
        public List<UserInfo> GetLoggedOnUser()
        {
            var list = new List<UserInfo>();
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;

            var sessionMap = new Dictionary<string, string>();
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT LogonId, LogonType FROM Win32_LogonSession " +
                    "WHERE LogonType=2 OR LogonType=10 OR LogonType=11"))
                {
                    foreach (ManagementObject s in searcher.Get())
                    {
                        string id = s["LogonId"]?.ToString();
                        if (id != null) sessionMap[id] = LogonTypeLabel(Convert.ToUInt16(s["LogonType"]));
                    }
                }
            }
            catch { }

            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_LoggedOnUser"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        try
                        {
                            string antecedent = obj["Antecedent"]?.ToString() ?? "";
                            string dependent = obj["Dependent"]?.ToString() ?? "";
                            var domainMatch = Regex.Match(antecedent, "Domain=\"([^\"]+)\"");
                            var nameMatch = Regex.Match(antecedent, "Name=\"([^\"]+)\"");
                            var logonIdMatch = Regex.Match(dependent, "LogonId=\"([^\"]+)\"");
                            if (!nameMatch.Success) continue;
                            string username = nameMatch.Groups[1].Value;
                            string domain = domainMatch.Success ? domainMatch.Groups[1].Value : "";
                            string logonId = logonIdMatch.Success ? logonIdMatch.Groups[1].Value : "";
                            if (IsSystemAccount(username)) continue;
                            if (!sessionMap.ContainsKey(logonId)) continue;
                            list.Add(new UserInfo
                            {
                                SerialNumber = serial,
                                Timestamp = now,
                                Username = username,
                                Domain = domain,
                                SessionType = sessionMap[logonId],
                                IsServiceAccount = IsServiceAccount(username, domain),
                                SessionId = logonId
                            });
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("GetLoggedOnUser: " + ex.Message); }

            if (list.Count == 0) list.AddRange(GetUsersFromQueryUser(serial, now));
            return list;
        }

        private static string LogonTypeLabel(ushort t)
        {
            switch (t)
            {
                case 2: return "Console";
                case 10: return "RemoteInteractive (RDP)";
                case 11: return "CachedInteractive";
                default: return "Type " + t;
            }
        }

        private bool IsSystemAccount(string username)
        {
            string[] sys = { "SYSTEM","LOCAL SERVICE","NETWORK SERVICE",
                "DWM-1","DWM-2","DWM-3","UMFD-0","UMFD-1" };
            foreach (string s in sys)
                if (username.Equals(s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private bool IsServiceAccount(string username, string domain)
        {
            if (username.EndsWith("$")) return true;
            string lower = username.ToLowerInvariant();
            if (lower.StartsWith("svc") || lower.StartsWith("srv")) return true;
            if (lower.IndexOf("service") >= 0) return true;
            return false;
        }

        private List<UserInfo> GetUsersFromQueryUser(string serial, DateTime now)
        {
            var list = new List<UserInfo>();
            try
            {
                var psi = new ProcessStartInfo("query", "user")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using (var proc = Process.Start(psi))
                {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit();
                    string[] lines = output.Split('\n');
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (string.IsNullOrWhiteSpace(lines[i])) continue;
                        string[] parts = lines[i].Trim().Split(
                            new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 1) continue;
                        string username = parts[0].TrimStart('>');
                        if (IsSystemAccount(username)) continue;
                        list.Add(new UserInfo
                        {
                            SerialNumber = serial,
                            Timestamp = now,
                            Username = username,
                            Domain = Environment.MachineName,
                            SessionType = parts.Length > 2 ? parts[2] : "Console",
                            IsServiceAccount = IsServiceAccount(username, ""),
                            SessionId = parts.Length > 1 ? parts[1] : ""
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        // ─────────────────────────────────────────────────────────────────────
        // Administrateurs locaux
    }
}
