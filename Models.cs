using System;
using System.Collections.Generic;

namespace WorkstationMonitor
{
    public class ProcessInfo
    {
        public string Name { get; set; }
        public int Pid { get; set; }
        public int InstanceCount { get; set; }
        public double ValueMB { get; set; }
        public double RamPercentOfTotal { get; set; }  // % par rapport à la RAM totale machine
        public double CpuPercent { get; set; }
    }

    public class RamInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public double TotalRamGB { get; set; }
        public double UsedRamGB { get; set; }
        public double UsedRamPercent { get; set; }
        public List<ProcessInfo> Top10Processes { get; set; } = new List<ProcessInfo>();
    }

    public class CpuInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public double CpuTotalPercent { get; set; }
        public double DiskActivityPercent { get; set; }  // % temps d'écriture disque
        public double DiskWritePercent { get; set; }  // % temps d'écriture disque
        public double GpuPercent { get; set; }  // % GPU (0 si absent)
        public bool HasGpu { get; set; }  // true si GPU détecté
        public List<ProcessInfo> Top10Processes { get; set; } = new List<ProcessInfo>();
    }

    public class BatteryInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public bool HasBattery { get; set; }
        public double ChargePercent { get; set; }
        public string Status { get; set; }
        public string PowerPlanName { get; set; }
        public double WearLevelPercent { get; set; }
        public ulong DesignCapacity { get; set; }
        public ulong FullChargeCapacity { get; set; }
    }

    public class GpoInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public string GpoName { get; set; }
        public string GpoGuid { get; set; }
        public string Type { get; set; }   // Computer / User
        public string UserSid { get; set; }   // Compte (User GPO seulement)
        public string Extension { get; set; }   // Scripts, Security, Registre, etc.
        public string Status { get; set; }   // Appliqué / Rejeté / Erreur / Inconnu
        public DateTime? AppliedAt { get; set; }
        public double? ApplicationDurationSeconds { get; set; }
        public double? GppDurationMs { get; set; }   // Durée individuelle depuis gpsvc.log
        public bool HasWinningParams { get; set; }   // Au moins un paramètre gagnant dans GPO_Settings
    }

    public class EventInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public string EventType { get; set; }   // Installation, Désinstallation, Ajout, Suppression
        public string EventCategory { get; set; }   // Software, Service, AdminGroup
        public string Name { get; set; }   // Nom du logiciel / service / utilisateur
        public string Details { get; set; }   // Version / Chemin / Info supplémentaire
        public DateTime EventTime { get; set; }
        public int EventId { get; set; }
        public string Source { get; set; }
    }

    public class UserInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public string Username { get; set; }
        public string Domain { get; set; }
        public string SessionType { get; set; }
        public bool IsServiceAccount { get; set; }
        public string SessionId { get; set; }
    }

    public class AdminInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public string MemberName { get; set; }
        public string MemberDomain { get; set; }
        public string MemberType { get; set; }
    }
    // ─────────────────────────────────────────────────────────────────────
    // Extension CSE (Client Side Extension) — un enregistrement par extension
    // Sources : EventID 4016/4017 (début) et 5016/5017 (fin + durée)
    // ─────────────────────────────────────────────────────────────────────
    public class GpoExtensionInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public string Type { get; set; }   // Computer / User
        public string ExtensionName { get; set; }   // "Scripts", "Security", etc.
        public string Status { get; set; }   // Appliqué / Erreur
        public bool HasChanges { get; set; }   // Des modifications ont été détectées
        public double? DurationMs { get; set; }   // Durée en ms (depuis 5016/5017)
        public DateTime? StartedAt { get; set; }   // Heure de début (depuis 4016/4017)
        // GPO listées dans cette extension (depuis le texte de l'événement 4016/4017)
        public List<string> GpoNames { get; set; } = new List<string>();
    }


    public class UserDetailInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public string Username { get; set; }   // FAYAT\VPANNIER
        public string Domain { get; set; }   // fayat.lan
        public string OU { get; set; }   // fayat.lan/FAYAT/.../Users_Standard
        public string SecurityGroups { get; set; }   // groupes user séparés par |
        // Informations ordinateur (depuis HTML gpresult Computer)
        public string ComputerName { get; set; }   // FAYAT\FIT5P1BF7N
        public string ComputerDomain { get; set; }   // fayat.lan
        public string ComputerSite { get; set; }   // MAGNY-LES-HAMEAUX
        public string ComputerOU { get; set; }   // fayat.lan/FAYAT/FAYAT-IT/Computers
        public string ComputerGroups { get; set; }   // groupes machine séparés par |
    }
    public class GpoSettingInfo
    {
        public string SerialNumber { get; set; }
        public DateTime CollectedAt { get; set; }
        public string Scope { get; set; }  // User / Computer
        public string Category { get; set; }  // Modèles d'administration, Scripts, etc.
        public string SubCategory { get; set; }  // Composants Windows/Copilot, etc.
        public string PolicyName { get; set; }  // Nom de la stratégie / chemin registre
        public string Value { get; set; }  // Activé, Désactivé, valeur chiffrée, etc.
        public string WinningGPO { get; set; }  // Nom de la GPO appliquante
        public bool IsRegistry { get; set; }  // true = section "Autres paramètres Registre"
        public bool IsSubParam { get; set; }  // true = sous-paramètre d'une stratégie parente
    }

    public class GpoPrefInfo
    {
        public string SerialNumber { get; set; }
        public DateTime CollectedAt { get; set; }
        public string Scope { get; set; }  // User / Computer
        public string Category { get; set; }  // Raccourcis, Registre, Tâches planifiées...
        public string ItemName { get; set; }  // Nom de l'item (raccourci, valeur registre...)
        public string WinningGPO { get; set; }  // GPO qui applique cet item
        public string Result { get; set; }  // Opération réussie / Erreur
        public string Action { get; set; }  // Mettre à jour / Remplacer / Créer / Supprimer
        public string Properties { get; set; }  // JSON des propriétés spécifiques à la catégorie
    }


    public class DiskGpuInfo
    {
        public string SerialNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public double DiskActivityPercent { get; set; }
        public double DiskWritePercent { get; set; }
        public double GpuPercent { get; set; }
        public bool HasGpu { get; set; }
    }

}