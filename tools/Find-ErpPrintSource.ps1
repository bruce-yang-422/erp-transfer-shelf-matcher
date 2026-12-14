#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()]
    [string[]] $Keyword = @('ERP'),

    [ValidateRange(0, 3600)]
    [int] $WatchSeconds = 0,

    [string[]] $PdfFolder
)

$keywordPattern = ($Keyword | ForEach-Object { [regex]::Escape($_) }) -join '|'

function Get-LocalFolder {
    param([string] $Path)

    if ($Path -notmatch '^[A-Za-z]:\\') {
        return
    }

    $drive = [System.IO.DriveInfo]::new($Path.Substring(0, 3))
    if ($drive.DriveType -notin @('Fixed', 'Removable', 'Ram')) {
        return
    }

    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if ($item -is [System.IO.DirectoryInfo]) {
        $item.FullName
    }
}

$shortcutFolders = @(
    [Environment]::GetFolderPath('DesktopDirectory')
    [Environment]::GetFolderPath('CommonDesktopDirectory')
    [Environment]::GetFolderPath('StartMenu')
    [Environment]::GetFolderPath('CommonStartMenu')
)
$shortcutReader = New-Object -ComObject WScript.Shell -ErrorAction SilentlyContinue
$installRegistryPaths = @(
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*'
    'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*'
    'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
)

$candidates = @(
    foreach ($shortcutFolder in ($shortcutFolders | Sort-Object -Unique)) {
        $localFolder = Get-LocalFolder -Path $shortcutFolder
        if (!$localFolder) {
            continue
        }

        Get-ChildItem -LiteralPath $localFolder -File -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in @('.lnk', '.url') } |
            ForEach-Object {
                $shortcut = $_
                $target = $null
                if ($shortcutReader -and $shortcut.Extension -eq '.lnk') {
                    try {
                        $target = $shortcutReader.CreateShortcut($shortcut.FullName).TargetPath
                    } catch {
                        Write-Verbose "Could not read shortcut: $($shortcut.FullName)"
                    }
                }

                if ($shortcut.BaseName -match $keywordPattern -or $target -match $keywordPattern) {
                    [pscustomobject]@{
                        Source = 'Shortcut'
                        Name = $shortcut.BaseName
                        Location = $shortcut.FullName
                        Target = $target
                    }
                }
            }
    }

    Get-Process | Where-Object {
        $_.ProcessName -match $keywordPattern -or $_.MainWindowTitle -match $keywordPattern
    } | ForEach-Object {
        [pscustomobject]@{
            Source = 'Running process'
            Name = $_.ProcessName
            Location = $_.Path
            Target = $null
        }
    }

    Get-ItemProperty -Path $installRegistryPaths -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -match $keywordPattern } |
        ForEach-Object {
            [pscustomobject]@{
                Source = 'Installed app'
                Name = $_.DisplayName
                Location = $_.InstallLocation
                Target = $null
            }
        }
)

Write-Host ('ERP candidates for: {0}' -f ($Keyword -join ', '))
if ($candidates.Count) {
    $candidates | Sort-Object -Property Source, Name, Location, Target -Unique |
        Format-List Source, Name, Location, Target | Out-Host
} else {
    Write-Host 'No matching candidates. Try the name shown on the ERP window or shortcut.'
}

if ($WatchSeconds -eq 0) {
    return
}

$defaultDownloads = Join-Path -Path $env:USERPROFILE -ChildPath 'Downloads'
$userFoldersKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders'
$downloadsId = '{374DE290-123F-4565-9164-39C4925E467B}'
$downloadsSetting = Get-ItemPropertyValue -LiteralPath $userFoldersKey -Name $downloadsId -ErrorAction SilentlyContinue
if ($downloadsSetting) {
    $defaultDownloads = [Environment]::ExpandEnvironmentVariables($downloadsSetting)
}

if (!$PdfFolder) {
    $PdfFolder = @(
        'C:\ERP_Watch'
        $defaultDownloads
        [Environment]::GetFolderPath('DesktopDirectory')
        [Environment]::GetFolderPath('MyDocuments')
    )
}

$watchFolders = @(
    foreach ($folder in $PdfFolder) {
        $localFolder = Get-LocalFolder -Path $folder
        if ($localFolder) {
            $localFolder
        } elseif ($PSBoundParameters.ContainsKey('PdfFolder')) {
            Write-Warning "Folder does not exist or is not on a local drive: $folder"
        }
    }
)
$watchFolders = @($watchFolders | Sort-Object -Unique)
if (!$watchFolders.Count) {
    throw 'No local folder to watch. Supply an existing folder with -PdfFolder.'
}

function Get-FolderPdfs {
    param([string[]] $Folders)

    Get-ChildItem -LiteralPath $Folders -File -Filter '*.pdf' -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -eq '.pdf' }
}

$baseline = @{}
Get-FolderPdfs -Folders $watchFolders | ForEach-Object {
    $baseline[$_.FullName] = '{0}:{1}' -f $_.LastWriteTimeUtc.Ticks, $_.Length
}
$reported = @{}

Write-Host "Watching these folders for $WatchSeconds seconds:"
$watchFolders | ForEach-Object { Write-Host "  $_" }
Write-Host 'Export or print a transfer order to PDF now.'

$timer = [System.Diagnostics.Stopwatch]::StartNew()
do {
    Start-Sleep -Milliseconds 500
    Get-FolderPdfs -Folders $watchFolders | ForEach-Object {
        $pdfPath = $_.FullName
        $fingerprint = '{0}:{1}' -f $_.LastWriteTimeUtc.Ticks, $_.Length
        if (!$reported.ContainsKey($pdfPath) -and $baseline[$pdfPath] -ne $fingerprint) {
            $reported[$pdfPath] = $true
            Write-Host "PDF: $pdfPath"
            Write-Host "Folder to watch: $($_.DirectoryName)"
        }
    }
} while ($timer.Elapsed.TotalSeconds -lt $WatchSeconds)

if (!$reported.Count) {
    Write-Host 'No new or changed PDF found. Check the save dialog or browser downloads for its folder.'
}
