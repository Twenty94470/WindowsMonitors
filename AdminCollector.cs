using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WorkstationMonitor
{
    public class AdminCollector : CollectorBase
    {
        public List<AdminInfo> GetLocalAdmins()
        {
            var list = new List<AdminInfo>();
            string serial = GetSerialNumber();
            DateTime now = DateTime.Now;
            try
            {
                string groupName = GetLocalAdminGroupName();
                // net localgroup fonctionne depuis SYSTEM, contrairement à WMI Win32_GroupUser
                var psi = new ProcessStartInfo("net", "localgroup \"" + groupName + "\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);

                    // Parser la sortie : les membres sont listés après la ligne de séparation "---"
                    bool inMembers = false;
                    foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.StartsWith("---")) { inMembers = true; continue; }
                        if (!inMembers) continue;
                        // Fin de liste
                        if (trimmed.StartsWith("La commande") || trimmed.StartsWith("The command")
                            || trimmed.StartsWith("Membres") || trimmed.Length == 0) continue;

                        // Chaque ligne = un membre (peut être DOMAIN\User ou juste User)
                        if (string.IsNullOrWhiteSpace(trimmed)) continue;

                        string memberName, memberDomain;
                        int backslash = trimmed.IndexOf('\\');
                        if (backslash >= 0)
                        {
                            memberDomain = trimmed.Substring(0, backslash);
                            memberName = trimmed.Substring(backslash + 1);
                        }
                        else
                        {
                            memberDomain = Environment.MachineName;
                            memberName = trimmed;
                        }

                        list.Add(new AdminInfo
                        {
                            SerialNumber = serial,
                            Timestamp = now,
                            MemberName = memberName,
                            MemberDomain = memberDomain,
                            MemberType = "Utilisateur"
                        });
                    }
                }
                Logger.Log("GetLocalAdmins: " + list.Count + " membre(s) dans '" + groupName + "'.");
            }
            catch (Exception ex) { Logger.Log("GetLocalAdmins: " + ex.Message); }
            return list;
        }

        private string GetLocalAdminGroupName()
        {
            try
            {
                var sid = new System.Security.Principal.SecurityIdentifier("S-1-5-32-544");
                var account = (System.Security.Principal.NTAccount)sid.Translate(
                    typeof(System.Security.Principal.NTAccount));
                string name = account.Value;
                int idx = name.IndexOf('\\');
                return idx >= 0 ? name.Substring(idx + 1) : name;
            }
            catch { return "Administrators"; }
        }
    }
}