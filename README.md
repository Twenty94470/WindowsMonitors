# WorkstationMonitor — Service Windows de collecte système

Service Windows en C# qui collecte automatiquement les informations système des postes de travail
et les exporte en fichiers CSV horodatés, identifiés par le numéro de série de la machine.

---

## Fonctionnalités

| Donnée collectée | Fréquence | Fichier CSV |
|---|---|---|
| RAM utilisée + Top 10 processus | 5 min | `RAM_AAAA-MM-JJ.csv` |
| CPU utilisé + Top 10 processus | 5 min | `CPU_AAAA-MM-JJ.csv` |
| Batterie (charge, usure, plan d'énergie) | 5 min | `Battery_AAAA-MM-JJ.csv` |
| GPO appliquées (Computer + User) + durée | 1 heure | `GPO_AAAA-MM-JJ.csv` |
| Logiciels installés/désinstallés | 1 heure | `Software_AAAA-MM-JJ.csv` |
| Utilisateurs connectés (avec détection compte service) | 1 heure | `LoggedOnUsers_AAAA-MM-JJ.csv` |

---

## Structure des CSV

### RAM_AAAA-MM-JJ.csv
```
SerialNumber;Timestamp;TotalRAM_GB;UsedRAM_GB;UsedRAM_Percent;Rank;ProcessName;PID;RAM_MB
SN-001;2025-02-20 14:00:00;32,00;18,45;57,66;;;;;
SN-001;2025-02-20 14:00:00;;;;; 1;chrome;1234;4512,3
SN-001;2025-02-20 14:00:00;;;;; 2;Teams;5678;2048,1
...
```

### CPU_AAAA-MM-JJ.csv
```
SerialNumber;Timestamp;CPU_Total_Percent;Rank;ProcessName;CPU_Percent
SN-001;2025-02-20 14:00:00;42,30;;;;;
SN-001;2025-02-20 14:00:00;;;1;chrome;18,50
...
```

### Battery_AAAA-MM-JJ.csv
```
SerialNumber;Timestamp;HasBattery;ChargePercent;Status;PowerPlanName;DesignCapacity_mWh;FullChargeCapacity_mWh;WearLevel_Percent
SN-001;2025-02-20 14:00:00;Oui;78,0;Décharge;Économiseur d'énergie;56000;48300;13,75
```

- **WearLevel_Percent** : `(1 - FullChargeCapacity / DesignCapacity) × 100`
- **PowerPlanName** : nom du plan d'énergie actif (ex : "Performances élevées", "Économiseur d'énergie")

### GPO_AAAA-MM-JJ.csv
```
SerialNumber;CollectedAt;GPO_Name;GPO_GUID;Type;AppliedAt;ApplicationDuration_Seconds
SN-001;2025-02-20 09:00:00;Default Domain Policy;{31B2F340-...};Computer;2025-02-20 08:30:00;2,450
SN-001;2025-02-20 09:00:00;User Desktop Policy;{...};User;2025-02-20 08:30:05;1,120
```

**Sources Event Viewer utilisées :**
- Journal : `Microsoft-Windows-GroupPolicy/Operational`
- Event ID 4004 → GPO Computer appliquée avec succès
- Event ID 4006 → GPO User appliquée avec succès
- Event ID 8004 → Durée d'application GPO Computer (en ms)
- Event ID 8006 → Durée d'application GPO User (en ms)

### Software_AAAA-MM-JJ.csv
```
SerialNumber;CollectedAt;EventType;SoftwareName;Version;EventTime;EventID;Source
SN-001;2025-02-20 09:00:00;Installation;7-Zip 24.08;24.08;2025-02-20 08:45:00;11707;MsiInstaller
SN-001;2025-02-20 09:00:00;Installation (Registry);Microsoft Edge;131.0;2025-02-20;0;Registry
```

**Sources :**
- Event ID 11707 (Application) : Installation MSI réussie
- Event ID 11724 (Application) : Désinstallation MSI réussie
- Event ID 1033/1034 (Application) : Événements Windows Installer
- Registry `SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall` (InstallDate récente)

### LoggedOnUsers_AAAA-MM-JJ.csv
```
SerialNumber;Timestamp;Username;Domain;SessionType;IsServiceAccount;SessionID
SN-001;2025-02-20 14:00:00;jdupont;MONDOMAINE;Console;Non;3
SN-001;2025-02-20 14:00:00;svc_backup;MONDOMAINE;RemoteInteractive (RDP);Oui;4
```

**Détection compte service** : Si le nom commence par `svc_`, `srv_`, contient "service", ou se termine par `$`.

---

## Installation

### Prérequis
- Windows 10 / Windows 11 (ou Windows Server 2016+)
- .NET Runtime 4.8 (inclus avec Windows 10/11)
- Droits administrateur pour l'installation du service

### Compilation
```bat
REM Avec .NET SDK installé :
build.bat
```

Ou manuellement :
```bat
dotnet publish WorkstationMonitor.csproj -c Release -r win-x64 --self-contained false -o publish\
```

### Installation du service
```powershell
# Dans le dossier publish\ (en administrateur)
powershell -ExecutionPolicy Bypass -File ..\ServiceManager.ps1 -Action install
```

### Commandes de gestion
```powershell
# Vérifier le statut et lister les derniers CSV générés
.\ServiceManager.ps1 -Action status

# Tester en mode console (sans installer le service)
.\ServiceManager.ps1 -Action test

# Redémarrer
.\ServiceManager.ps1 -Action restart

# Désinstaller (conserve les CSV)
.\ServiceManager.ps1 -Action uninstall
```

---

## Fichiers de sortie

Tous les fichiers sont dans :
```
C:\ProgramData\WorkstationMonitor\exports\
```

Les logs du service sont dans :
```
C:\ProgramData\WorkstationMonitor\logs\
```

Un nouveau CSV est créé chaque jour (rotation automatique par date).

---

## Architecture du projet

```
WorkstationMonitor/
├── Program.cs                    # Point d'entrée (service ou console)
├── WorkstationMonitorService.cs  # Service Windows + timers
├── DataCollector.cs              # Collecte : WMI, PerformanceCounters, EventLog, Registry
├── CsvExporter.cs                # Export CSV avec en-têtes
├── Models.cs                     # Modèles de données
├── WorkstationMonitor.csproj     # Projet .NET
├── app.manifest                  # Droits élevés
├── ServiceManager.ps1            # Script install/uninstall/status
└── build.bat                     # Script de compilation
```

---

## Notes techniques

### GPO via Event Viewer
Le journal `Microsoft-Windows-GroupPolicy/Operational` contient les événements d'application des GPO.
Le service lit les 25 dernières heures pour capturer au moins un cycle complet d'application.

### Taux d'usure batterie
Calculé via WMI `root\WMI` :
```
Usure = (1 - FullChargedCapacity / DesignedCapacity) × 100
```

### CPU par processus
Utilise les `PerformanceCounter` avec deux snapshots à 500ms d'intervalle pour calculer le pourcentage CPU.
Le résultat est divisé par le nombre de cœurs logiques pour obtenir un pourcentage global.

### Identification machine
**Identifiant unique = numéro de série BIOS** (`Win32_BIOS.SerialNumber`).
Fallback sur `Environment.MachineName` si le numéro de série est vide.

### Déploiement en masse (GPO / SCCM / Intune)
Le service peut être déployé via :
- **GPO** : Computer Configuration > Preferences > Control Panel Settings > Services
- **SCCM** : Application ou Script
- **Intune** : Win32 App avec le script `ServiceManager.ps1 -Action install` comme commande d'installation
