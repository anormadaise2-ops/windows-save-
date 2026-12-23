# WindowsBaseline

## Version 0.3.0

- bouton **Réparer Windows Update** ;
- sauvegarde de sécurité automatique avant toute réparation ;
- arrêt des services wuauserv, BITS, UsoSvc et WaaSMedicSvc ;
- renommage des dossiers `SoftwareDistribution` et `Catroot2` avec copie de repli `.backup-date` ;
- recréation des dossiers propres et redémarrage des services configurés ;
- journal détaillé des éléments réussis ou en échec ;
- redémarrage facultatif proposé après confirmation.

## Version 0.2.0

- redémarrage facultatif proposé après une restauration réussie ;
- option cochée/décochée avant l’opération ;
- archive de sécurité `BeforeRestore` conservée sur C: ;
- aucune suppression automatique des sauvegardes ;
- source publiée sans SourceLink afin d’être compatible avec les dépôts Git SHA-256.

Application WPF en français pour sauvegarder sous forme de fichiers certains réglages du registre liés à Windows Update, puis les réappliquer. **Elle ne crée pas de point de restauration.**

Dépôt public : <https://github.com/anormadaise2-ops/windows-save->

## Installation publique

Commande rapide dans PowerShell (récupère le script depuis la release publique, vérifie le SHA-256 de l’archive, puis installe) :

```powershell
irm https://github.com/anormadaise2-ops/windows-save-/releases/latest/download/install.ps1 | iex
```

Pour examiner le script avant de l’exécuter :

```powershell
$installer = "$env:TEMP\windows-save-install.ps1"
Invoke-WebRequest -UseBasicParsing "https://github.com/anormadaise2-ops/windows-save-/releases/latest/download/install.ps1" -OutFile $installer
notepad $installer
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
& $installer
```

La stratégie `Bypass` ci-dessus ne vaut que pour la fenêtre PowerShell courante ; elle ne change pas la stratégie enregistrée pour Windows.

Le script récupère la dernière release publique, vérifie le SHA-256 de l’archive, puis l’installe dans `%LOCALAPPDATA%\Programs\WindowsBaseline\<version>`. Lancez `WindowsBaseline.exe` ; l’application demande une confirmation administrateur pour accéder au registre système.

## Environnement de développement

- .NET SDK 10.0.405
- Git for Windows (MinGit) 2.56.1
- Visual Studio Code 1.151.1 et l’extension C# officielle (`ms-dotnettools.csharp`)

Compiler depuis PowerShell :

```powershell
dotnet build "$env:LOCALAPPDATA\Projects\WindowsBaseline\WindowsBaseline.csproj" -c Release
```

Le workflow GitHub Actions publie une archive autonome Windows x64 lorsqu’un tag `v*` est envoyé. L’archive inclut le runtime .NET et les dépendances natives WPF ; `SHA256SUMS.txt` fournit son empreinte.

## Sauvegarde fichier

Les archives vont dans `C:\ProgramData\WindowsBaseline\Backups\<date-heure>-<type>`. L’application ne contient aucune fonction de suppression automatique. Chaque sauvegarde inclut :

- des exports `.reg` de la stratégie Windows Update et des clés de configuration de `wuauserv`, `BITS`, `UsoSvc` et `WaaSMedicSvc` ;
- un fichier JSON avec le build Windows, l’état de ces services, les hotfixs et l’historique Windows Update ;
- `baseline.json`, qui décrit les éléments exportés et ceux qui ont échoué.

Le bouton de restauration crée d’abord une archive `BeforeRestore`, puis réimporte seulement les clés `.reg` connues de cette application. Si la clé de stratégie Windows Update était absente lors de la sauvegarde, elle est supprimée au retour arrière. Les exports sont vérifiés pour s’assurer qu’ils ne contiennent que les branches prévues.

## Limites importantes

Ce n’est **pas une image complète de Windows** : cela ne restaure pas les fichiers système et ne désinstalle pas les mises à jour déjà installées. L’import des paramètres de services ou de stratégie peut nécessiter un redémarrage. Les sauvegardes restent sur C: ; elles seront perdues si C: est effacé ou tombe en panne. Pour ce cas, il faut une copie sur un autre disque ou un stockage réseau.
