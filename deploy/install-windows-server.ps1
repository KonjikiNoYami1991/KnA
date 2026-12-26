<#
KnA web edition on Windows as a service (starts with Windows, no user logged in, restarts by itself after a crash).

  Install / update:  irm https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-windows-server.ps1 | iex
                     (in an administrator PowerShell). Without parameters a guided procedure asks, step by step, for
                     the video folders, the port, the password and the account the service runs as, shows the GPUs
                     found and a summary, and changes nothing before you confirm.
  Without questions: .\install-windows-server.ps1 -MediaRoots "D:\Video;\\nas\film" -Password "secret" -Port 8585
                     (any parameter, or -Unattended, skips the guided procedure)
  Remove:            .\install-windows-server.ps1 -Uninstall          (keeps settings and data unless -Purge)

It downloads the complete server package (KnA-Server-Windows-x64.zip: FFmpeg, fdkaac, GPU encoders included),
installs it in -InstallDir, registers the "KnA" service, opens the port in the Windows firewall and starts it; from
3.3 it also opens UDP 8585 (KNA_DISCOVERY_PORT), where the desktop apps find the server on the local network.
An update keeps tools, models and data (the program files only are replaced).

Network shares: a service running as LocalSystem cannot see mapped drive letters (Z:) and usually has no rights on
a NAS. Use UNC paths (\\nas\film) and run the service as a user that can read/write them: -ServiceUser "PC\name".
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:ProgramData 'KnA-server'),
    [int]$Port = 8585,
    [string]$MediaRoots = '',
    [string]$ReadOnlyRoots = '',
    [string]$Password = '',
    [string]$Version = 'latest',
    [string]$ServiceUser = '',
    [switch]$AllowAdvanced,
    [switch]$Unattended,
    [switch]$Uninstall,
    [switch]$Purge
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is many times faster without the progress bar
$Repo = 'KonjikiNoYami1991/KnA'
$Service = 'KnA'
$It = (Get-Culture).TwoLetterISOLanguageName -eq 'it'
# (PowerShell names ignore case: the Italian text must not be called $it, or it would hide the language choice $It.)
function T([string]$en, [string]$itText) { if ($script:It) { $itText } else { $en } }
function Log([string]$m) { Write-Host "[KnA] $m" -ForegroundColor Magenta }

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw (T 'Run this script in an administrator PowerShell.' 'Esegui lo script in un PowerShell da amministratore.')
}
if ([Environment]::Is64BitOperatingSystem -eq $false) { throw (T 'KnA needs 64-bit Windows.' 'KnA richiede Windows a 64 bit.') }

$existing = Get-Service -Name $Service -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- uninstall
if ($Uninstall) {
    if ($existing) {
        if ($existing.Status -ne 'Stopped') { Stop-Service $Service -Force }
        sc.exe delete $Service | Out-Null
    }
    Get-NetFirewallRule -DisplayName 'KnA web', 'KnA discovery' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    if (Test-Path $InstallDir) {
        if ($Purge) { Remove-Item $InstallDir -Recurse -Force }
        else { Get-ChildItem $InstallDir -Exclude data, tools, ai | Remove-Item -Recurse -Force }
    }
    Log (T "Removed$(if (-not $Purge) { ' (settings, tools and models kept in ' + $InstallDir + ')' })." "Rimosso$(if (-not $Purge) { ' (impostazioni, strumenti e modelli restano in ' + $InstallDir + ')' }).")
    return
}

# ---------------------------------------------------------------- release
# Before any question: up to 3.2.1 kna-server cannot run as a Windows service (it does not answer the service manager),
# and those releases have no package of this name.
$api = if ($Version -eq 'latest') { "https://api.github.com/repos/$Repo/releases/latest" } else { "https://api.github.com/repos/$Repo/releases/tags/v$($Version.TrimStart('v'))" }
$release = Invoke-RestMethod -Uri $api -Headers @{ 'User-Agent' = 'KnA-installer' }
$asset = $release.assets | Where-Object name -eq 'KnA-Server-Windows-x64.zip' | Select-Object -First 1
if (-not $asset) {
    throw (T "KnA $($release.tag_name) cannot run as a Windows service: that comes with KnA 3.3. Nothing was changed." `
             "KnA $($release.tag_name) non può girare come servizio di Windows: arriva con KnA 3.3. Non è cambiato nulla.")
}

# ---------------------------------------------------------------- guided procedure
# Run without parameters (irm … | iex) in a console: questions one step at a time, the current settings of an existing
# install as the proposed answers, a summary, nothing changed before the confirmation.
$RemovePassword = $false
$guided = -not $Unattended -and $PSBoundParameters.Count -eq 0 -and [Environment]::UserInteractive -and $Host.Name -eq 'ConsoleHost'
if ($guided) {
    function Step([int]$n, [string]$title) { Write-Host ''; Write-Host (" [$n/5] " + $title) -ForegroundColor Yellow }
    function Note([string]$m) { Write-Host "       $m" -ForegroundColor DarkGray }
    function Ask([string]$q, [string]$default) {
        $a = Read-Host ("       $q" + $(if ($default) { " [$default]" } else { '' }))
        if ([string]::IsNullOrWhiteSpace($a)) { $default } else { $a.Trim() }
    }
    function AskYes([string]$q, [bool]$default) {
        $hint = if ($default) { T '[Y/n]' '[S/n]' } else { T '[y/N]' '[s/N]' }
        while ($true) {
            $a = (Read-Host "       $q $hint").Trim().ToLowerInvariant()
            if ($a -eq '') { return $default }
            if ($a -in 'y', 'yes', 's', 'si', 'sì') { return $true }
            if ($a -in 'n', 'no') { return $false }
        }
    }
    function PickFolder([string]$title) {
        # The folder dialog needs a single-threaded console (Windows PowerShell); otherwise the path is typed.
        if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { return $null }
        try {
            Add-Type -AssemblyName System.Windows.Forms
            $d = New-Object System.Windows.Forms.FolderBrowserDialog
            $d.Description = $title
            if ($d.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) { return $d.SelectedPath }
        } catch { }
        return $null
    }
    function AskFolders([string]$q, [string]$default, [bool]$optional) {
        while ($true) {
            Note (T "Several folders: separate them with ';'. NAS: \\server\share. Type ? to pick one in a window." `
                    "Più cartelle: separale con ';'. NAS: \\server\condivisione. Scrivi ? per sceglierne una in una finestra.")
            $a = Ask $q $default
            if ($a -eq '?') { $p = PickFolder $q; if ($p) { $a = if ($default) { "$default;$p" } else { $p } } else { Note (T 'No window here: type the path.' 'Qui niente finestra: scrivi il percorso.'); continue } }
            if ($optional -and ($a -eq '-' -or [string]::IsNullOrWhiteSpace($a))) { return '' }
            if ([string]::IsNullOrWhiteSpace($a)) { Note (T 'At least one folder is needed.' 'Serve almeno una cartella.'); continue }
            $bad = @($a -split ';' | Where-Object { $_ } | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Container) })
            $anyway = @()
            foreach ($b in $bad) {
                if ($b -like '\\*') {
                    # This administrator console may not reach a share the service's own account can open.
                    Note (T "$b cannot be reached from here (wrong path, or this account has no rights on it)." "$b non è raggiungibile da qui (percorso sbagliato, o questo account non ha i diritti).")
                    if (AskYes (T 'Use it anyway (the account of the service may reach it)?' "Usarla comunque (l'account del servizio potrebbe raggiungerla)?") $false) { $anyway += $b }
                }
                elseif (AskYes (T "$b does not exist. Create it?" "$b non esiste. Crearla?") $true) { New-Item -ItemType Directory -Path $b -Force | Out-Null }
            }
            # Accepted once every folder exists (the ones just created included) or was kept anyway; otherwise asked again.
            if (@($a -split ';' | Where-Object { $_ } | Where-Object { $_ -notin $anyway -and -not (Test-Path -LiteralPath $_ -PathType Container) }).Count -eq 0) {
                return (($a -split ';' | Where-Object { $_ }) -join ';')
            }
            $default = $a
        }
    }

    # Current settings of an existing install: the proposed answers.
    $cur = @{}
    foreach ($line in @((Get-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$Service" -Name Environment -ErrorAction SilentlyContinue).Environment)) {
        if ($line -match '^([^=]+)=(.*)$') { $cur[$Matches[1]] = $Matches[2] }
    }
    if ($cur['KNA_URLS'] -match ':(\d+)$') { $Port = [int]$Matches[1] }

    Write-Host ''
    Write-Host '  KnA - Konjiki no Autoencoder' -ForegroundColor Magenta
    $lang = (Read-Host '  Language / Lingua: [i]taliano, [e]nglish').Trim().ToLowerInvariant()
    if ($lang -like 'i*') { $script:It = $true } elseif ($lang -like 'e*') { $script:It = $false }
    Write-Host ''
    Write-Host (T '  This procedure installs the KnA web edition as a Windows service (it starts with Windows, also with nobody signed in).' `
                  "  Questa procedura installa l'edizione web di KnA come servizio di Windows (parte con Windows, anche senza nessuno connesso).")
    Write-Host (T '  5 steps; nothing is changed before the summary. Enter = the proposed answer in [brackets].' `
                  '  5 passi; nulla viene cambiato prima del riepilogo. Invio = la risposta proposta tra [parentesi].')
    if ($existing) { Write-Host (T '  KnA is already installed: the answers proposed are its current settings.' '  KnA è già installato: le risposte proposte sono le sue impostazioni attuali.') -ForegroundColor Cyan }

    # 1. videos
    Step 1 (T 'Your videos' 'I tuoi video')
    Note (T 'KnA reads and writes here (outputs next to the sources, uploads from the browser).' 'KnA legge e scrive qui (risultati accanto alle sorgenti, caricamenti dal browser).')
    $defMedia = if ($cur['KNA_MEDIA_ROOTS']) { $cur['KNA_MEDIA_ROOTS'] } else {
        $d = (Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Free -gt 0 -and $_.Root -notlike "$env:SystemDrive*" } | ForEach-Object Root) -join ';'
        if ($d) { $d } else { [Environment]::GetFolderPath('MyVideos') } }
    $MediaRoots = AskFolders (T 'Video folders' 'Cartelle dei video') $defMedia $false
    Note (T "Optional: folders KnA only reads (an archive). '-' = none." "Facoltative: cartelle che KnA legge soltanto (un archivio). '-' = nessuna.")
    $ReadOnlyRoots = AskFolders (T 'Read-only folders' 'Cartelle in sola lettura') $cur['KNA_READONLY_ROOTS'] $true

    # 2. port, folder of the program
    Step 2 (T 'Where and on which port' 'Dove e su quale porta')
    while ($true) { $p = Ask (T 'Port of the web page' 'Porta della pagina web') "$Port"; if ($p -match '^\d+$' -and [int]$p -gt 0 -and [int]$p -lt 65536) { $Port = [int]$p; break } }
    $InstallDir = Ask (T "Program folder (settings, tools and models live here too)" "Cartella del programma (anche impostazioni, strumenti e modelli)") $InstallDir

    # 3. password
    Step 3 (T 'Password' 'Password')
    Note (T "From KnA 3.3: the password of the administrator account 'admin' (without it, the first person who opens the page creates the administrator)." `
            "Da KnA 3.3: la password dell'account amministratore 'admin' (senza, il primo che apre la pagina crea l'amministratore).")
    Note (T 'Up to 3.2.x: the password of the page (any user name); without it anyone on your network can use KnA.' `
            'Fino alla 3.2.x: la password della pagina (qualsiasi nome utente); senza, chiunque nella tua rete può usare KnA.')
    $keep = $cur.ContainsKey('KNA_PASSWORD') -and (AskYes (T 'Keep the password already set?' 'Tenere la password già impostata?') $true)
    if (-not $keep) {
        if (AskYes (T 'Choose a password now?' 'Scegliere una password adesso?') $true) {
            while ($true) {
                $p1 = [Net.NetworkCredential]::new('', (Read-Host -AsSecureString (T '       Password' '       Password'))).Password
                $p2 = [Net.NetworkCredential]::new('', (Read-Host -AsSecureString (T '       Repeat it' '       Ripetila'))).Password
                if ($p1 -and $p1 -eq $p2) { $Password = $p1; break }
                Note (T 'Empty, or the two differ: again.' 'Vuota, o le due sono diverse: di nuovo.')
            }
        } elseif ($cur.ContainsKey('KNA_PASSWORD')) { $RemovePassword = $true }
    }
    $AllowAdvanced = [System.Management.Automation.SwitchParameter](AskYes (T 'Let administrators edit FFmpeg paths, extra arguments and Python from the browser (advanced)?' `
                                                                            'Permettere agli amministratori di modificare dal browser percorsi di FFmpeg, argomenti extra e Python (avanzato)?') ($cur['KNA_ALLOW_ADVANCED'] -eq 'true'))

    # 4. the account the service runs as, and the GPUs
    Step 4 (T 'Account of the service and GPUs' 'Account del servizio e GPU')
    $nas = @("$MediaRoots;$ReadOnlyRoots" -split ';' | Where-Object { $_ -like '\\*' })
    if ($nas.Count -gt 0) {
        Note (T "NAS folders ($($nas -join ', ')): the built-in LocalSystem account usually has no rights there. Run the service as a Windows user that can open them." `
                "Cartelle del NAS ($($nas -join ', ')): l'account LocalSystem di solito non ha i diritti lì. Fai girare il servizio come un utente di Windows che può aprirle.")
        if (AskYes (T 'Run the service as a Windows user (its password is asked in a window)?' "Far girare il servizio come un utente di Windows (la sua password viene chiesta in una finestra)?") $true) {
            while ($true) {
                $ServiceUser = Ask (T 'User (PC\name or DOMAIN\name)' 'Utente (PC\nome o DOMINIO\nome)') $(if ($env:USERDOMAIN -and $env:USERNAME) { "$env:USERDOMAIN\$env:USERNAME" } else { '' })
                if ($ServiceUser -match '^[^\\]+\\[^\\]+$') { break }
                Note (T 'Write it as PC\name or DOMAIN\name.' 'Scrivilo come PC\nome o DOMINIO\nome.')
            }
        }
    } else {
        Note (T 'Local folders only: the service runs as LocalSystem (nothing to set).' 'Solo cartelle locali: il servizio gira come LocalSystem (niente da impostare).')
    }
    $gpus = @(Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Where-Object { $_.Name })
    foreach ($g in $gpus) {
        $what = switch -Regex ($g.Name) {
            'NVIDIA' { 'NVENC (NVEncC)'; break }
            'AMD|Radeon' { 'AMF (VCEEncC)'; break }
            'Intel' { 'Quick Sync (QSVEncC)'; break }
            'Microsoft Basic' { T 'no driver installed: install the GPU maker''s driver' 'nessun driver installato: installa il driver del produttore della GPU'; break }
            default { '' }
        }
        Note ("GPU: $($g.Name)  ·  driver $($g.DriverVersion)$(if ($what) { "  →  $what" })")
    }
    if ($gpus.Count -eq 0) { Note (T 'No GPU found: KnA encodes on the CPU.' 'Nessuna GPU trovata: KnA codifica su CPU.') }
    Note (T 'The GPU encoders are in the package; at the first start KnA tests each one (Hardware card).' `
            'Gli encoder GPU sono nel pacchetto; al primo avvio KnA li prova uno per uno (scheda Hardware).')

    # 5. summary
    Step 5 (T 'Summary' 'Riepilogo')
    Note ((T 'Video folders: ' 'Cartelle dei video: ') + $MediaRoots)
    Note ((T 'Read-only folders: ' 'Cartelle in sola lettura: ') + $(if ($ReadOnlyRoots) { $ReadOnlyRoots } else { T 'none' 'nessuna' }))
    Note ((T 'Program folder: ' 'Cartella del programma: ') + $InstallDir)
    Note ((T 'Port: ' 'Porta: ') + $Port + (T '  ·  firewall: TCP for the page, UDP 8585 for the desktop apps' "  ·  firewall: TCP per la pagina, UDP 8585 per le app desktop"))
    Note ((T 'Password: ' 'Password: ') + $(if ($Password) { T 'new' 'nuova' } elseif ($keep) { T 'unchanged' 'invariata' } elseif ($RemovePassword) { T 'removed' 'rimossa' } else { T 'none' 'nessuna' }))
    Note ((T 'Service account: ' 'Account del servizio: ') + $(if ($ServiceUser) { $ServiceUser } else { 'LocalSystem' }))
    if (-not (AskYes (T 'Install with these settings?' 'Installare con queste impostazioni?') $true)) {
        Log (T 'Cancelled: nothing was changed.' 'Annullato: non è stato cambiato nulla.')
        return
    }
}

# ---------------------------------------------------------------- download
$tmp = Join-Path $env:TEMP ("kna-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    Log (T "Downloading KnA $($release.tag_name)…" "Download di KnA $($release.tag_name)…")
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile (Join-Path $tmp 'kna.zip') -Headers @{ 'User-Agent' = 'KnA-installer' }
    Expand-Archive -Path (Join-Path $tmp 'kna.zip') -DestinationPath (Join-Path $tmp 'x') -Force
    $src = Join-Path $tmp 'x\KnA-server'
    if (-not (Test-Path (Join-Path $src 'kna-server.exe'))) { throw (T 'The package does not contain kna-server.exe.' 'Il pacchetto non contiene kna-server.exe.') }

    if ($existing -and $existing.Status -ne 'Stopped') { Log (T 'Stopping the service…' 'Arresto del servizio…'); Stop-Service $Service -Force }
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    $update = Test-Path (Join-Path $InstallDir 'kna-server.exe')
    # Program files always; tools, models and data only on the first install (an update never downgrades them
    # or touches settings, presets and the queue).
    Get-ChildItem $src | ForEach-Object {
        if ($update -and $_.Name -in @('tools', 'ai', 'data')) { return }
        Copy-Item $_.FullName -Destination $InstallDir -Recurse -Force
    }
    Log (T "KnA $($release.tag_name) installed in $InstallDir." "KnA $($release.tag_name) installato in $InstallDir.")
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }

# ---------------------------------------------------------------- service
if (-not $existing) {
    New-Service -Name $Service -BinaryPathName "`"$(Join-Path $InstallDir 'kna-server.exe')`"" -DisplayName 'KnA - Konjiki no Autoencoder (web)' `
        -Description (T 'KnA web edition: video encoding queue with a browser interface.' 'KnA edizione web: coda di codifica video con interfaccia nel browser.') -StartupType Automatic | Out-Null
    # restart after 10 s, 30 s, 60 s when it stops unexpectedly
    sc.exe failure $Service reset= 86400 actions= restart/10000/restart/30000/restart/60000 | Out-Null
    # also restart after a clean exit with an error code: KnA exits with 75 to start its freshly installed update
    sc.exe failureflag $Service 1 | Out-Null
}
if ($ServiceUser) {
    $cred = Get-Credential -UserName $ServiceUser -Message (T 'Password of the account the service runs as' "Password dell'account con cui gira il servizio")
    sc.exe config $Service obj= $cred.UserName password= $cred.GetNetworkCredential().Password | Out-Null
    # settings, queue, logs and components live in the program folder (portable layout): that user writes there
    icacls $InstallDir /grant "$($cred.UserName):(OI)(CI)M" /T /Q | Out-Null
}

# Settings are environment variables of the service (registry), the same KNA_* names as Docker and Linux.
$key = "HKLM:\SYSTEM\CurrentControlSet\Services\$Service"
$envs = @{}
foreach ($line in @((Get-ItemProperty -Path $key -Name Environment -ErrorAction SilentlyContinue).Environment)) {
    if ($line -match '^([^=]+)=(.*)$') { $envs[$Matches[1]] = $Matches[2] }
}
$envs['KNA_URLS'] = "http://0.0.0.0:$Port"
if ($MediaRoots) { $envs['KNA_MEDIA_ROOTS'] = $MediaRoots }
if ($ReadOnlyRoots) { $envs['KNA_READONLY_ROOTS'] = $ReadOnlyRoots }
if ($Password) { $envs['KNA_PASSWORD'] = $Password }
if ($RemovePassword) { $envs.Remove('KNA_PASSWORD') }
if ($AllowAdvanced) { $envs['KNA_ALLOW_ADVANCED'] = 'true' }
if (-not $envs.ContainsKey('KNA_MEDIA_ROOTS')) {
    $envs['KNA_MEDIA_ROOTS'] = (Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Free -gt 0 -and $_.Root -notlike "$env:SystemDrive*" } | ForEach-Object Root) -join ';'
    if (-not $envs['KNA_MEDIA_ROOTS']) { $envs['KNA_MEDIA_ROOTS'] = [Environment]::GetFolderPath('MyVideos') }
}
Set-ItemProperty -Path $key -Name Environment -Type MultiString -Value ($envs.GetEnumerator() | Sort-Object Key | ForEach-Object { "$($_.Key)=$($_.Value)" })

if (-not (Get-NetFirewallRule -DisplayName 'KnA web' -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName 'KnA web' -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow -Profile Private, Domain | Out-Null
} else {
    Set-NetFirewallRule -DisplayName 'KnA web' -LocalPort $Port
}
# The desktop apps find the server by a UDP broadcast (3.3+); nothing to open with KNA_DISCOVERY=off.
$discovery = if ($envs['KNA_DISCOVERY_PORT']) { [int]$envs['KNA_DISCOVERY_PORT'] } else { 8585 }
if ($envs['KNA_DISCOVERY'] -eq 'off') {
    Get-NetFirewallRule -DisplayName 'KnA discovery' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
} elseif (-not (Get-NetFirewallRule -DisplayName 'KnA discovery' -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName 'KnA discovery' -Direction Inbound -Protocol UDP -LocalPort $discovery -Action Allow -Profile Private, Domain | Out-Null
} else {
    Set-NetFirewallRule -DisplayName 'KnA discovery' -LocalPort $discovery
}

Start-Service $Service
$ip = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -notlike '127.*' -and $_.PrefixOrigin -ne 'WellKnown' } | Select-Object -First 1).IPAddress
Log ((T 'Done!' 'Fatto!') + "  →  http://$(if ($ip) { $ip } else { 'localhost' }):$Port")
Log ((T 'Video folders' 'Cartelle video') + ": $($envs['KNA_MEDIA_ROOTS'])")
# From 3.3 the web server has user accounts; up to 3.2.x KNA_PASSWORD is the password of the page (any user name).
$installed = [version](($release.tag_name.TrimStart('v') -split '-')[0])
if ($installed -ge [version]'3.3') {
    if ($envs.ContainsKey('KNA_PASSWORD')) { Log (T 'Sign in as admin with the -Password you chose; accounts: Settings → Accounts.' "Accedi come admin con la -Password scelta; account: Impostazioni → Account.") }
    else { Log (T 'No -Password: the first person who opens KnA creates the administrator account.' "Nessuna -Password: il primo che apre KnA crea l'account amministratore.") }
    Log ((T 'Lost password' 'Password persa') + ": & `"$(Join-Path $InstallDir 'kna-server.exe')`" --reset-password admin")
    Log (T 'Desktop app: Settings → KnA server finds this server on the local network (UDP 8585).' 'App desktop: Impostazioni → Server KnA trova questo server nella rete locale (UDP 8585).')
} elseif ($envs.ContainsKey('KNA_PASSWORD')) {
    Log (T 'This release protects the page with -Password (any user name); user accounts come with KnA 3.3.' 'Questa release protegge la pagina con -Password (qualsiasi nome utente); gli account utente arrivano con KnA 3.3.')
} else {
    Write-Warning (T 'This release has no accounts and no -Password was given: anyone on the network can use the page. Run the script again with -Password.' "Questa release non ha account e non è stata data una -Password: chiunque in rete può usare la pagina. Riesegui lo script con -Password.")
}
Log (T 'Update: run this script again. Settings: run it again with other parameters.' 'Aggiornamento: riesegui lo script. Impostazioni: rieseguilo con altri parametri.')
