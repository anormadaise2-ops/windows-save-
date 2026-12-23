using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace WindowsBaseline;

public partial class MainWindow : Window
{
    private static readonly string BackupRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "WindowsBaseline", "Backups");

    private static readonly (string Name, string FileName)[] RegistryKeys =
    [
        ("HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows\\WindowsUpdate", "windows-update-policy.reg"),
        ("HKLM\\SYSTEM\\CurrentControlSet\\Services\\wuauserv", "service-wuauserv.reg"),
        ("HKLM\\SYSTEM\\CurrentControlSet\\Services\\BITS", "service-bits.reg"),
        ("HKLM\\SYSTEM\\CurrentControlSet\\Services\\UsoSvc", "service-usosvc.reg"),
        ("HKLM\\SYSTEM\\CurrentControlSet\\Services\\WaaSMedicSvc", "service-waasmedicsvc.reg")
    ];

    private const string PolicyRegistryKey = "HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows\\WindowsUpdate";
    private const string CurrentVersion = "0.4.0";
    private const string UpdateApiUrl = "https://anormadaise2-ops.github.io/windows-save-/update.json";

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {CurrentVersion}";
        BackupLocationText.Text = $"Emplacement des archives : {BackupRoot}";
        Log("Application prête. Elle enregistre des fichiers et ne crée pas de point de restauration.");
        RefreshRestoreAvailability();
        Loaded += (_, _) => CheckForUpdateAsync();
    }

    private async void CheckForUpdateAsync()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WindowsBaseline/" + CurrentVersion);
            var json = await client.GetStringAsync(UpdateApiUrl);
            var update = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions);

            if (update is null || !IsVersionNewer(update.Version, CurrentVersion))
            {
                Log($"Mise à jour : aucune version supérieure à {CurrentVersion} publiée.");
                return;
            }

            Log($"Nouvelle version disponible : {update.Version}");
            StatusText.Text = $"Mise à jour disponible : v{update.Version}";

            var answer = MessageBox.Show(
                $"Une nouvelle version de WindowsBaseline est disponible : v{update.Version}\n\n" +
                $"{update.Message}\n\n" +
                "Voulez-vous télécharger et installer cette mise à jour maintenant ?",
                "Mise à jour WindowsBaseline",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (answer == MessageBoxResult.Yes)
                await InstallUpdateAsync(update);
        }
        catch (Exception ex)
        {
            Log($"Vérification de mise à jour indisponible : {ex.Message}");
        }
    }

    private async Task InstallUpdateAsync(UpdateManifest update)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerUrl))
        {
            MessageBox.Show("Cette release ne fournit pas d’installeur PowerShell.", "Mise à jour impossible", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        StatusText.Text = $"Téléchargement de la mise à jour v{update.Version}…";
        var tempScript = Path.Combine(Path.GetTempPath(), "windows-save-update-" + Guid.NewGuid().ToString("N") + ".ps1");

        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var script = await client.GetStringAsync(update.InstallerUrl);
            await File.WriteAllTextAsync(tempScript, script);

            var answer = MessageBox.Show(
                $"Le script de la version v{update.Version} a été téléchargé.\n\nVoulez-vous l’exécuter maintenant ? Windows demandera éventuellement une confirmation administrateur.",
                "Confirmer l’installation",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
                return;

            var startInfo = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(tempScript);

            using var process = Process.Start(startInfo);
            if (process is null)
                throw new InvalidOperationException("Impossible de démarrer l’installeur.");

            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"L’installeur a retourné le code {process.ExitCode}.");

            var restartAnswer = MessageBox.Show(
                $"La mise à jour v{update.Version} semble installée. Fermer cette application et relancer la nouvelle version ?",
                "Mise à jour installée",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (restartAnswer == MessageBoxResult.Yes)
            {
                var newExecutable = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "WindowsBaseline", "v" + update.Version, "WindowsBaseline.exe");

                if (File.Exists(newExecutable))
                    Process.Start(new ProcessStartInfo(newExecutable) { UseShellExecute = true });
                Application.Current.Shutdown();
            }
        }
        finally
        {
            try { File.Delete(tempScript); } catch { }
        }
    }

    private static bool IsVersionNewer(string? candidate, string current)
    {
        if (!TryParseVersion(candidate, out var candidateVersion) || !TryParseVersion(current, out var currentVersion))
            return false;
        return candidateVersion.CompareTo(currentVersion) > 0;
    }

    private static bool TryParseVersion(string? text, out Version version)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            version = new Version(0, 0, 0);
            return false;
        }

        if (Version.TryParse(text.TrimStart('v'), out var parsed) && parsed is not null)
        {
            version = parsed;
            return true;
        }

        version = new Version(0, 0, 0);
        return false;
    }

    private async void BackupButton_Click(object sender, RoutedEventArgs e)
    {
        BackupButton.IsEnabled = false;
        RestoreButton.IsEnabled = false;
        StatusText.Text = "Collecte des réglages et création de l’archive…";
        Log("Démarrage d'une nouvelle sauvegarde fichier.");

        try
        {
            var result = await Task.Run(() => CreateSnapshot("Baseline"));
            foreach (var line in result.LogLines)
                Log(line);

            var exportedCount = result.Manifest.RegistryExports.Count(item => item.Exported);
            StatusText.Text = $"Archive créée : {exportedCount}/{RegistryKeys.Length} clés exportées.";
            MessageBox.Show(
                $"Les fichiers sont enregistrés ici :\n{result.BackupDirectory}\n\n" +
                $"Clés registre exportées : {exportedCount}/{RegistryKeys.Length}.\n" +
                $"État Windows Update : {(result.Manifest.WindowsUpdateMetadataCaptured ? "collecté" : "collecte partielle — voir le journal")}.\n\n" +
                "L’application ne supprimera pas cette archive automatiquement.",
                "Sauvegarde créée",
                MessageBoxButton.OK,
                exportedCount > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            StatusText.Text = "La sauvegarde a échoué. Consultez le journal.";
            Log($"ERREUR : {ex.Message}");
            MessageBox.Show(ex.Message, "Échec de la sauvegarde", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BackupButton.IsEnabled = true;
            RefreshRestoreAvailability();
        }
    }

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        var baseline = FindLatestBaseline();
        if (baseline is null)
        {
            RestoreButton.IsEnabled = false;
            MessageBox.Show("Aucune archive exploitable n’a été trouvée.", "Restauration indisponible", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var answer = MessageBox.Show(
            $"La sauvegarde du {baseline.Manifest.CreatedAt.LocalDateTime:dd/MM/yyyy à HH:mm:ss} sera réappliquée.\n\n" +
            "Avant cela, l’application enregistrera l’état actuel dans une archive de sécurité.\n\n" +
            "Les clés de stratégie Windows Update et les clés de configuration de ses services seront importées. Cela ne désinstalle pas les mises à jour, ne restaure pas les fichiers Windows et peut nécessiter un redémarrage.\n\n" +
            "Continuer ?",
            "Confirmer la restauration des réglages sauvegardés",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
            return;

        BackupButton.IsEnabled = false;
        RestoreButton.IsEnabled = false;
        StatusText.Text = "Création de l’archive de sécurité puis restauration des clés…";

        try
        {
            var result = await Task.Run(() => RestoreBaseline(baseline));
            foreach (var line in result.LogLines)
                Log(line);

            StatusText.Text = result.FailedOperations.Count == 0
                ? "Les opérations de restauration ont été effectuées. Un redémarrage est recommandé."
                : $"Restauration partielle : {result.FailedOperations.Count} opération(s) à vérifier dans le journal.";

            MessageBox.Show(
                $"Archive de sécurité créée ici :\n{result.SafetySnapshotDirectory}\n\n" +
                (result.FailedOperations.Count == 0
                    ? "Les clés sauvegardées ont été réappliquées. Windows doit relire cette configuration."
                    : "Certaines opérations ont échoué. Consultez le journal. Les clés absentes à la sauvegarde ou non exportées ne peuvent pas être restaurées."),
                "Restauration terminée",
                MessageBoxButton.OK,
                result.FailedOperations.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);

            if (result.FailedOperations.Count == 0 && RestartCheckBox.IsChecked == true)
            {
                var restartAnswer = MessageBox.Show(
                    "Voulez-vous redémarrer Windows maintenant ?\n\nEnregistrez votre travail avant de continuer.",
                    "Redémarrer Windows",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (restartAnswer == MessageBoxResult.Yes)
                {
                    Log("Redémarrage demandé. Fermeture de l’application après confirmation de Windows.");
                    StartWindowsRestart();
                }
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "La restauration a échoué. Consultez le journal.";
            Log($"ERREUR : {ex.Message}");
            MessageBox.Show(ex.Message, "Échec de la restauration", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BackupButton.IsEnabled = true;
            RefreshRestoreAvailability();
        }
    }

    private async void RepairButton_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            "Cette réparation va :\n" +
            "• créer une sauvegarde de sécurité ;\n" +
            "• arrêter wuauserv, BITS, UsoSvc et WaaSMedicSvc ;\n" +
            "• renommer SoftwareDistribution et Catroot2 avec une copie de repli ;\n" +
            "• recréer ces dossiers propres ;\n" +
            "• remettre les services en démarrage automatique, puis les démarrer.\n\n" +
            "Les fichiers personnels et les mises à jour déjà installées ne seront pas supprimés. Continuer ?",
            "Réparer Windows Update",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
            return;

        SetOperationButtonsEnabled(false);
        StatusText.Text = "Création de la sauvegarde puis réparation de Windows Update…";

        try
        {
            var result = await Task.Run(RepairWindowsUpdate);
            foreach (var line in result.LogLines)
                Log(line);

            StatusText.Text = result.FailedOperations.Count == 0
                ? "Réparation terminée. Vérifiez Windows Update après quelques minutes."
                : $"Réparation partielle : {result.FailedOperations.Count} élément(s) à vérifier.";

            MessageBox.Show(
                $"Sauvegarde de sécurité :\n{result.SafetySnapshotDirectory}\n\n" +
                (result.FailedOperations.Count == 0
                    ? "Les composants Windows Update ont été remis en état."
                    : "Certaines opérations ont échoué ; consultez le journal ci-dessus."),
                "Réparation Windows Update",
                MessageBoxButton.OK,
                result.FailedOperations.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);

            if (result.FailedOperations.Count == 0 && RestartCheckBox.IsChecked == true)
            {
                var restartAnswer = MessageBox.Show(
                    "Voulez-vous redémarrer Windows maintenant après la réparation ?\n\nEnregistrez votre travail avant de continuer.",
                    "Redémarrer Windows",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (restartAnswer == MessageBoxResult.Yes)
                    StartWindowsRestart();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "La réparation a échoué. Consultez le journal.";
            Log($"ERREUR : {ex.Message}");
            MessageBox.Show(ex.Message, "Échec de la réparation", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetOperationButtonsEnabled(true);
            RefreshRestoreAvailability();
        }
    }

    private static RepairResult RepairWindowsUpdate()
    {
        var safetySnapshot = CreateSnapshot("BeforeRepair");
        var logLines = new List<string>
        {
            $"Sauvegarde de sécurité : {safetySnapshot.BackupDirectory}"
        };
        var failures = new List<string>();

        foreach (var serviceName in new[] { "UsoSvc", "WaaSMedicSvc", "wuauserv", "BITS" })
        {
            var stopResult = RunPowerShell($"Stop-Service -Name '{serviceName}' -Force -ErrorAction SilentlyContinue", TimeSpan.FromSeconds(30));
            logLines.Add(stopResult.ExitCode == 0
                ? $"Service arrêté : {serviceName}"
                : $"Service déjà arrêté ou arrêt impossible : {serviceName} — {FirstUsefulLine(stopResult.StandardError, stopResult.StandardOutput)}");
        }

        foreach (var folder in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Catroot2")
                 })
        {
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
                logLines.Add($"Dossier recréé : {folder}");
                continue;
            }

            try
            {
                var backupFolder = $"{folder}.backup-{DateTime.Now:yyyyMMdd-HHmmss}";
                if (Directory.Exists(backupFolder))
                    backupFolder = $"{folder}.backup-{DateTime.Now:yyyyMMdd-HHmmss-fff}";

                Directory.Move(folder, backupFolder);
                Directory.CreateDirectory(folder);
                logLines.Add($"Dossier renommé puis recréé : {folder} -> {backupFolder}");
            }
            catch (Exception ex)
            {
                var message = $"Impossible de renommer {folder} : {ex.Message}";
                failures.Add(message);
                logLines.Add($"ÉCHEC : {message}");
            }
        }

        foreach (var serviceName in new[] { "UsoSvc", "WaaSMedicSvc", "wuauserv", "BITS" })
        {
            var startMode = serviceName is "UsoSvc" or "WaaSMedicSvc" ? "Automatic" : "Manual";
            var configureScript =
                $"Set-Service -Name '{serviceName}' -StartupType {startMode} -ErrorAction Stop; " +
                $"Start-Service -Name '{serviceName}' -ErrorAction Stop";
            var configureResult = RunPowerShell(configureScript, TimeSpan.FromSeconds(45));

            if (configureResult.ExitCode == 0)
                logLines.Add($"Service recréé/configuré et démarré : {serviceName} (début {startMode})");
            else
            {
                var message = $"Impossible de configurer/démarrer {serviceName} — {FirstUsefulLine(configureResult.StandardError, configureResult.StandardOutput)}";
                failures.Add(message);
                logLines.Add($"ÉCHEC : {message}");
            }
        }

        return new RepairResult(safetySnapshot.BackupDirectory, failures, logLines);
    }

    private void SetOperationButtonsEnabled(bool enabled)
    {
        BackupButton.IsEnabled = enabled;
        RestoreButton.IsEnabled = enabled && FindLatestBaseline() is not null;
        RepairButton.IsEnabled = enabled;
    }

    private static SnapshotResult CreateSnapshot(string snapshotType)
    {
        Directory.CreateDirectory(BackupRoot);
        var createdAt = DateTimeOffset.Now;
        var folderName = $"{createdAt:yyyyMMdd-HHmmss-fff}-{snapshotType}";
        var backupDirectory = Path.Combine(BackupRoot, folderName);
        Directory.CreateDirectory(backupDirectory);

        var logLines = new List<string> { $"Dossier : {backupDirectory}" };
        var registryExports = new List<RegistryExportResult>();

        foreach (var (key, fileName) in RegistryKeys)
        {
            var outputPath = Path.Combine(backupDirectory, fileName);
            var keyExists = CheckRegistryKeyExists(key, out var keyCheckError);
            if (keyExists is null)
            {
                registryExports.Add(new RegistryExportResult(key, fileName, null, false, keyCheckError));
                logLines.Add($"Clé non vérifiée : {key} — {keyCheckError}");
                continue;
            }

            if (keyExists == false)
            {
                registryExports.Add(new RegistryExportResult(key, fileName, false, false, null));
                logLines.Add($"Clé absente à la sauvegarde : {key}");
                continue;
            }

            var export = RunRegExport(key, outputPath);
            var success = export.ExitCode == 0 && File.Exists(outputPath);
            var error = success ? null : FirstUsefulLine(export.StandardError, export.StandardOutput);
            registryExports.Add(new RegistryExportResult(key, fileName, true, success, error));
            logLines.Add(success ? $"Clé exportée : {key}" : $"Clé non exportée : {key} — {error}");
        }

        var metadataPath = Path.Combine(backupDirectory, "windows-update-baseline.json");
        var metadataResult = RunPowerShell(BuildMetadataScript(metadataPath), TimeSpan.FromMinutes(3));
        var metadataCaptured = metadataResult.ExitCode == 0 && File.Exists(metadataPath);
        var metadataError = metadataCaptured ? null : FirstUsefulLine(metadataResult.StandardError, metadataResult.StandardOutput);
        logLines.Add(metadataCaptured
            ? "État des services, mises à jour installées et historique collectés."
            : $"Collecte partielle de Windows Update : {metadataError}");

        var manifest = new BaselineManifest(
            createdAt,
            snapshotType,
            Environment.MachineName,
            Environment.OSVersion.VersionString,
            metadataCaptured,
            metadataError,
            registryExports);
        File.WriteAllText(Path.Combine(backupDirectory, "baseline.json"), JsonSerializer.Serialize(manifest, JsonOptions));

        return new SnapshotResult(backupDirectory, manifest, logLines);
    }

    private static RestoreResult RestoreBaseline(BaselineCandidate baseline)
    {
        var safetySnapshot = CreateSnapshot("BeforeRestore");
        var logLines = new List<string>
        {
            $"État précédent archivé dans : {safetySnapshot.BackupDirectory}",
            $"Restauration depuis : {baseline.Directory}"
        };
        var failures = new List<string>();

        foreach (var (key, fileName) in RegistryKeys)
        {
            var export = baseline.Manifest.RegistryExports.FirstOrDefault(item =>
                string.Equals(item.RegistryKey, key, StringComparison.OrdinalIgnoreCase));

            if (export is null)
            {
                var message = $"Entrée absente du manifeste : {key}";
                failures.Add(message);
                logLines.Add($"ÉCHEC : {message}");
                continue;
            }

            if (export.KeyExistedAtBackup == false)
            {
                if (string.Equals(key, PolicyRegistryKey, StringComparison.OrdinalIgnoreCase))
                {
                    var deleteResult = RunRegDelete(key);
                    if (deleteResult.ExitCode == 0 || CheckRegistryKeyExists(key, out _) == false)
                        logLines.Add($"La clé de stratégie absente de la sauvegarde a été supprimée : {key}");
                    else
                    {
                        var message = $"Impossible de remettre la clé de stratégie à son état absent : {key}";
                        failures.Add(message);
                        logLines.Add($"ÉCHEC : {message}");
                    }
                }
                else
                {
                    logLines.Add($"Service non exporté car sa clé était absente à la sauvegarde : {key}");
                }
                continue;
            }

            if (export.KeyExistedAtBackup != true || !export.Exported ||
                !string.Equals(export.FileName, fileName, StringComparison.Ordinal))
            {
                var message = $"Export indisponible ou incomplet : {key}";
                failures.Add(message);
                logLines.Add($"ÉCHEC : {message}");
                continue;
            }

            var regFile = Path.Combine(baseline.Directory, fileName);
            if (!File.Exists(regFile) || !RegFileContainsOnlyExpectedBranch(regFile, key))
            {
                var message = $"Fichier registre absent ou contenu inattendu : {fileName}";
                failures.Add(message);
                logLines.Add($"ÉCHEC : {message}");
                continue;
            }

            var import = RunRegImport(regFile);
            if (import.ExitCode == 0)
                logLines.Add($"Clé restaurée : {key}");
            else
            {
                var message = $"Échec d’import de {key} — {FirstUsefulLine(import.StandardError, import.StandardOutput)}";
                failures.Add(message);
                logLines.Add($"ÉCHEC : {message}");
            }
        }

        return new RestoreResult(safetySnapshot.BackupDirectory, failures, logLines);
    }

    private static bool? CheckRegistryKeyExists(string key, out string? error)
    {
        error = null;
        const string prefix = "HKLM\\";
        if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "Seules les clés HKLM sont autorisées.";
            return null;
        }

        try
        {
            using var registryKey = Registry.LocalMachine.OpenSubKey(key[prefix.Length..], writable: false);
            return registryKey is not null;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool RegFileContainsOnlyExpectedBranch(string filePath, string expectedKey)
    {
        var expectedHeader = expectedKey.Replace("HKLM\\", "HKEY_LOCAL_MACHINE\\", StringComparison.OrdinalIgnoreCase);
        var foundHeader = false;

        foreach (var rawLine in File.ReadLines(filePath))
        {
            var line = rawLine.Trim();
            if (line.Length < 3 || line[0] != '[' || line[^1] != ']')
                continue;

            var registryPath = line[1..^1];
            if (registryPath.StartsWith('-'))
                registryPath = registryPath[1..];

            if (!registryPath.Equals(expectedHeader, StringComparison.OrdinalIgnoreCase) &&
                !registryPath.StartsWith(expectedHeader + "\\", StringComparison.OrdinalIgnoreCase))
                return false;

            foundHeader = true;
        }

        return foundHeader;
    }

    private static ProcessResult RunRegExport(string key, string outputPath)
    {
        var startInfo = CreateRegProcess("export", key, outputPath, "/y");
        return RunProcess(startInfo, TimeSpan.FromSeconds(30));
    }

    private static ProcessResult RunRegImport(string filePath)
    {
        var startInfo = CreateRegProcess("import", filePath);
        return RunProcess(startInfo, TimeSpan.FromSeconds(30));
    }

    private static ProcessResult RunRegDelete(string key)
    {
        var startInfo = CreateRegProcess("delete", key, "/f");
        return RunProcess(startInfo, TimeSpan.FromSeconds(30));
    }

    private static ProcessStartInfo CreateRegProcess(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("reg.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private static string BuildMetadataScript(string outputPath)
    {
        var escapedPath = EscapePowerShell(outputPath);
        return $$"""
            $ErrorActionPreference = 'Stop'
            $serviceNames = @('wuauserv', 'BITS', 'UsoSvc', 'WaaSMedicSvc')
            $services = @(foreach ($name in $serviceNames) {
                $service = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction SilentlyContinue
                if ($service) {
                    [pscustomobject]@{
                        name = $service.Name
                        displayName = $service.DisplayName
                        state = $service.State
                        startMode = $service.StartMode
                        startName = $service.StartName
                    }
                }
            })
            $hotfixes = @(Get-HotFix -ErrorAction SilentlyContinue | Select-Object -First 200 HotFixID, Description, InstalledBy, InstalledOn)
            $history = @()
            $historyError = $null
            try {
                $session = New-Object -ComObject Microsoft.Update.Session
                $searcher = $session.CreateUpdateSearcher()
                $count = $searcher.GetTotalHistoryCount()
                if ($count -gt 0) {
                    $history = @($searcher.QueryHistory(0, [Math]::Min([int]$count, 200)) | ForEach-Object {
                        [pscustomobject]@{
                            date = $_.Date
                            title = $_.Title
                            operation = $_.Operation
                            resultCode = $_.ResultCode
                            supportUrl = $_.SupportUrl
                        }
                    })
                }
            } catch {
                $historyError = $_.Exception.Message
            }
            $os = Get-CimInstance Win32_OperatingSystem | Select-Object Caption, Version, BuildNumber, OSArchitecture, InstallDate, LastBootUpTime
            $result = [pscustomobject]@{
                capturedAt = (Get-Date).ToString('o')
                computerName = $env:COMPUTERNAME
                operatingSystem = $os
                services = $services
                installedHotfixes = $hotfixes
                updateHistory = $history
                updateHistoryError = $historyError
            }
            $result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath '{{escapedPath}}' -Encoding UTF8
            """;
    }

    private void StartWindowsRestart()
    {
        try
        {
            var startInfo = new ProcessStartInfo("shutdown.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("/r");
            startInfo.ArgumentList.Add("/t");
            startInfo.ArgumentList.Add("10");
            startInfo.ArgumentList.Add("/d");
            startInfo.ArgumentList.Add("p:0:0");
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add("WindowsBaseline : redemarrage demande apres restauration.");

            using var process = Process.Start(startInfo);
            if (process is null)
                throw new InvalidOperationException("Impossible de démarrer shutdown.exe.");

            process.WaitForExit(10000);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"shutdown.exe a retourné le code {process.ExitCode}.");

            Log("Redémarrage planifié dans 10 secondes. Ouvrez shutdown.exe /a pour annuler.");
        }
        catch (Exception ex)
        {
            Log($"Impossible de planifier le redémarrage : {ex.Message}");
            MessageBox.Show(ex.Message, "Erreur de redémarrage", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static ProcessResult RunPowerShell(string command, TimeSpan timeout)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add("$ErrorActionPreference = 'Stop'; try { " + command + " } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }");
        return RunProcess(startInfo, timeout);
    }

    private static ProcessResult RunProcess(ProcessStartInfo startInfo, TimeSpan timeout)
    {
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException($"Impossible de démarrer {startInfo.FileName}.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)timeout.TotalMilliseconds))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"La commande {Path.GetFileName(startInfo.FileName)} a dépassé le délai autorisé.");
        }

        Task.WaitAll(stdoutTask, stderrTask);
        return new ProcessResult(process.ExitCode, stdoutTask.Result, stderrTask.Result);
    }

    private void RefreshRestoreAvailability()
    {
        RestoreButton.IsEnabled = FindLatestBaseline() is not null;
    }

    private static BaselineCandidate? FindLatestBaseline()
    {
        if (!Directory.Exists(BackupRoot))
            return null;

        foreach (var directory in Directory.GetDirectories(BackupRoot).OrderByDescending(Path.GetFileName))
        {
            try
            {
                var manifestPath = Path.Combine(directory, "baseline.json");
                if (!File.Exists(manifestPath))
                    continue;

                var manifest = JsonSerializer.Deserialize<BaselineManifest>(File.ReadAllText(manifestPath), JsonOptions);
                if (manifest is { SnapshotType: "Baseline" } && manifest.RegistryExports.Any(item => item.Exported))
                    return new BaselineCandidate(directory, manifest);
            }
            catch
            {
                // Ignore incomplete or unreadable folders; they cannot be used for restore.
            }
        }

        return null;
    }

    private void Log(string message)
    {
        LogText.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        LogText.ScrollToEnd();
    }

    private static string FirstUsefulLine(string stderr, string stdout)
    {
        var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        return text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()
            ?? "raison non précisée";
    }

    private static string EscapePowerShell(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
    private sealed record RegistryExportResult(string RegistryKey, string FileName, bool? KeyExistedAtBackup, bool Exported, string? Error);
    private sealed record BaselineManifest(
        DateTimeOffset CreatedAt,
        string SnapshotType,
        string ComputerName,
        string OperatingSystem,
        bool WindowsUpdateMetadataCaptured,
        string? WindowsUpdateMetadataError,
        IReadOnlyList<RegistryExportResult> RegistryExports);
    private sealed record SnapshotResult(string BackupDirectory, BaselineManifest Manifest, IReadOnlyList<string> LogLines);
    private sealed record BaselineCandidate(string Directory, BaselineManifest Manifest);
    private sealed record RestoreResult(string SafetySnapshotDirectory, IReadOnlyList<string> FailedOperations, IReadOnlyList<string> LogLines);
    private sealed record RepairResult(string SafetySnapshotDirectory, IReadOnlyList<string> FailedOperations, IReadOnlyList<string> LogLines);
    private sealed record UpdateManifest(
        [property: System.Text.Json.Serialization.JsonPropertyName("version")] string? Version,
        [property: System.Text.Json.Serialization.JsonPropertyName("message")] string? Message,
        [property: System.Text.Json.Serialization.JsonPropertyName("installerUrl")] string? InstallerUrl,
        [property: System.Text.Json.Serialization.JsonPropertyName("channel")] string? Channel,
        [property: System.Text.Json.Serialization.JsonPropertyName("forceUpdate")] bool ForceUpdate);
}
