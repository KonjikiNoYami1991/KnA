<#
KnA desktop app on Windows 10/11, for your user only (no administrator): downloads the complete package of the latest
release and installs it, without questions. The same command updates it; settings, presets and queue stay.

  Install / update:  irm https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.ps1 | iex
  With options:      & ([scriptblock]::Create((irm https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.ps1))) -Uninstall

  -Version 3.2.1     a given release instead of the latest
  -Force             reinstall even when already up to date
  -DryRun            show what it would do, without changing anything
  -Uninstall         remove the app; settings and presets stay (-Yes: no confirmation)
  -Lang it|en        language of the messages (otherwise Windows')

It goes to %LOCALAPPDATA%\Programs\KnA, with a shortcut in the Start menu; settings are in %APPDATA%\KnA.
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [switch]$Force,
    [switch]$DryRun,
    [switch]$Uninstall,
    [switch]$Yes,
    [string]$Lang = ''
)

# In a scope of its own: with "irm | iex" everything else would stay in the person's PowerShell window. For the same
# reason errors are thrown: "exit" would close that window.
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $repo = 'KonjikiNoYami1991/KnA'
    $wanted = if ($Lang) { $Lang } elseif ($env:KNA_INSTALL_LANG) { $env:KNA_INSTALL_LANG } else { (Get-UICulture).Name }
    $italian = $wanted -match '^it\b'
    function T([string]$en, [string]$itText) { if ($italian) { $itText } else { $en } }
    function Log([string]$en, [string]$itText) { Write-Host "[KnA] $(T $en $itText)" -ForegroundColor Magenta }

    $parent = Join-Path $env:LOCALAPPDATA 'Programs'
    $dest = Join-Path $parent 'KnA'
    $exe = Join-Path $dest 'KnA.exe'
    $marker = Join-Path $dest '.kna-installer'
    $shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'KnA.lnk'
    $data = Join-Path $env:APPDATA 'KnA'

    # Only a folder put there by this script is ever replaced or removed.
    if ((Test-Path -LiteralPath $dest) -and -not (Test-Path -LiteralPath $marker)) {
        throw (T "$dest exists but was not installed by this script: leaving it alone. Move it and run the command again." `
                 "$dest esiste ma non l'ha installata questo script: non la tocco. Spostala e rilancia il comando.")
    }
    function Assert-Closed {
        if ($DryRun) { return }
        # KnA, or a program of its package still at work (an FFmpeg): Windows does not replace files in use.
        if (Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest\*" }) {
            throw (T 'KnA is open: close it (its encodes resume at the next start) and run the command again.' `
                     'KnA è aperta: chiudila (le codifiche riprendono al prossimo avvio) e rilancia il comando.')
        }
    }

    # ---------------------------------------------------------------- uninstall
    if ($Uninstall) {
        if (-not (Test-Path -LiteralPath $dest)) { throw (T "KnA is not installed in $dest." "KnA non è installata in $dest.") }
        Assert-Closed
        if ($DryRun) { Log "It would remove $dest and $shortcut" "Toglierebbe $dest e $shortcut"; return }
        if (-not $Yes -and (Read-Host (T "Remove KnA from $dest? [y/N]" "Tolgo KnA da $dest? [s/N]")) -notmatch '^\s*(y|yes|s|si|sì)\s*$') {
            Log 'Nothing was changed.' 'Non è cambiato nulla.'; return
        }
        # Renamed first: with a file in use that fails at once, instead of leaving half an app.
        $gone = "$dest.removed"
        if (Test-Path -LiteralPath $gone) { Remove-Item -LiteralPath $gone -Recurse -Force }
        Move-Item -LiteralPath $dest -Destination $gone
        Remove-Item -LiteralPath $gone -Recurse -Force
        if (Test-Path -LiteralPath $shortcut) { Remove-Item -LiteralPath $shortcut -Force }
        Log "KnA removed. Settings, presets and logs are still in $data" "KnA rimossa. Impostazioni, preset e log sono rimasti in $data"
        return
    }

    # ---------------------------------------------------------------- release
    if (-not [Environment]::Is64BitOperatingSystem) { throw (T 'KnA needs 64-bit Windows.' 'KnA richiede Windows a 64 bit.') }
    # curl and tar are part of Windows from 10 version 1803; the full path, so that no other program of that name is taken.
    $system = Join-Path $env:SystemRoot $(if ([Environment]::Is64BitProcess) { 'System32' } else { 'Sysnative' })
    $curl = Join-Path $system 'curl.exe'
    $tar = Join-Path $system 'tar.exe'
    if (-not ((Test-Path $curl) -and (Test-Path $tar))) {
        throw (T 'KnA needs Windows 10 version 1803 or later.' 'KnA richiede Windows 10 versione 1803 o successiva.')
    }
    # The machine's own processor, also from an emulated PowerShell.
    $arm = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').PROCESSOR_ARCHITECTURE -eq 'ARM64'
    # The names of the packages from 3.3, then the ones up to 3.2.1.
    $names = if ($arm) { 'KnA-Windows-ARM64.zip', 'KnA-portable-win-arm64.zip' } else { 'KnA-Windows-x64.zip', 'KnA-portable-win-x64.zip' }

    if ($Version) { $tag = 'v' + $Version.TrimStart('v') }
    else {
        $tag = "$(& $curl -fsSL -o NUL -w '%{url_effective}' "https://github.com/$repo/releases/latest")".Split('/')[-1]
        if ($LASTEXITCODE -ne 0) { throw (T 'GitHub cannot be reached: check the connection and try again.' 'GitHub non è raggiungibile: controlla la connessione e riprova.') }
    }
    if ($tag -notlike 'v*') { throw (T 'No KnA release found on GitHub.' 'Nessuna release di KnA trovata su GitHub.') }
    $number = $tag.TrimStart('v')

    function Set-Shortcut {
        $s = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        $s.TargetPath = $exe; $s.WorkingDirectory = $dest; $s.IconLocation = "$exe,0"
        $s.Description = 'KnA - Konjiki no Autoencoder'
        $s.Save()
    }
    if (-not $Force -and (Test-Path -LiteralPath $exe) -and "$(Get-Content -LiteralPath $marker -TotalCount 1)" -eq $tag) {
        if (-not $DryRun) { Set-Shortcut }
        Log "KnA $number is already installed and up to date." "KnA $number è già installata e aggiornata."
        return
    }

    $package = $null
    foreach ($n in $names) {
        & $curl -fsI -o NUL "https://github.com/$repo/releases/download/$tag/$n" 2>$null   # not following the redirect: its signed address answers to GET only
        if ($LASTEXITCODE -eq 0) { $package = $n; break }
    }
    if (-not $package) { throw (T "The release $tag has no package for this computer." "La release $tag non ha un pacchetto per questo computer.") }
    $url = "https://github.com/$repo/releases/download/$tag/$package"
    # Checksum and size as GitHub publishes them. Its API allows 60 requests an hour per address: without an answer the
    # installation goes on and says so.
    $asset = $null
    try {
        $asset = (Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/tags/$tag" -Headers @{ 'User-Agent' = 'KnA-installer' }).assets |
            Where-Object name -eq $package | Select-Object -First 1
    } catch { Write-Verbose "$_" }

    $mb = if ($asset) { [math]::Round($asset.size / 1MB) } else { 0 }
    Log "Downloading KnA $number ($package$(if ($mb) { ", $mb MB" }))..." "Scarico KnA $number ($package$(if ($mb) { ", $mb MB" }))..."
    if ($DryRun) {
        Write-Host "  $url"
        Log "It would go to $dest. Only a dry run: nothing was changed." "Andrebbe in $dest. Era solo una prova: non è cambiato nulla."
        return
    }
    Assert-Closed   # before a long download, not only after

    # ---------------------------------------------------------------- download, check, swap
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    $free = [math]::Round(([IO.DriveInfo][IO.Path]::GetPathRoot($parent)).AvailableFreeSpace / 1MB)
    if ($free -lt $mb * 4) {   # the package, and what is inside
        throw (T "Not enough disk space: $free MB free, about $($mb * 4) MB needed." "Spazio su disco insufficiente: $free MB liberi, ne servono circa $($mb * 4).")
    }
    # Next to the destination: the new version is then put in place with a rename. A short name: long paths have a limit.
    $tmp = Join-Path $parent ('.kna-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $zip = Join-Path $tmp 'kna.zip'
        & $curl -fL --retry 3 --progress-bar -o $zip $url
        if ($LASTEXITCODE -ne 0) { throw (T 'Download failed: try again.' 'Download non riuscito: riprova.') }
        if ("$($asset.digest)" -like 'sha256:*') {
            if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $asset.digest.Substring(7)) {
                throw (T 'The downloaded package is not the published one (different SHA-256): deleted. Try again.' `
                         'Il pacchetto scaricato non è quello pubblicato (SHA-256 diverso): eliminato. Riprova.')
            }
        } else {
            Write-Warning (T "GitHub did not give the package's checksum: only its integrity is checked." "GitHub non ha dato il checksum del pacchetto: ne controllo solo l'integrità.")
        }
        Log 'Extracting...' 'Estraggo...'
        & $tar -xf $zip -C $tmp   # many times faster than Expand-Archive
        $new = Join-Path $tmp 'KnA'
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $new 'KnA.exe'))) { throw (T 'The package is damaged: try again.' 'Il pacchetto è danneggiato: riprova.') }
        # An installed app keeps its settings in the user's folder, not next to the program: no portable marker, no data.
        foreach ($f in 'portable.txt', 'data') { $p = Join-Path $new $f; if (Test-Path $p) { Remove-Item $p -Recurse -Force } }
        Set-Content -LiteralPath (Join-Path $new '.kna-installer') -Value $tag -Encoding ascii

        Assert-Closed
        $old = Join-Path $tmp 'old'
        if (Test-Path -LiteralPath $dest) { Move-Item -LiteralPath $dest -Destination $old }
        try { Move-Item -LiteralPath $new -Destination $dest }
        catch {
            if (Test-Path -LiteralPath $old) { Move-Item -LiteralPath $old -Destination $dest }
            throw (T "The new version cannot be put in ${dest}: the previous one stays. $_" "Non riesco a mettere la versione nuova in ${dest}: resta quella di prima. $_")
        }
    }
    finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    Set-Shortcut
    Log "KnA $number is installed: open it from the Start menu." "KnA $number è installata: aprila dal menu Start."
    Log 'To update it, run the same command again.' 'Per aggiornarla, rilancia lo stesso comando.'
}
