#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Remove')][string]$Action,
    [switch]$OpenWith,
    [switch]$Thumbnails,
    [string]$ViewerPath = (Join-Path $PSScriptRoot 'STPViewer.exe')
)

$ErrorActionPreference = 'Stop'
if (-not ($OpenWith -or $Thumbnails)) { throw 'Choose -OpenWith, -Thumbnails or both.' }
if (-not [Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell.' }

$extensions = '.step', '.stp', '.stl'
$progId = 'STPViewer.CAD'
$clsid = '{37A63424-79E6-4DCE-8C70-73E08289C4D8}'
$handler = 'ShellEx\{E357FCCD-A995-4576-B01F-234630154E96}'
$hostPath = Join-Path $PSScriptRoot 'STPViewer.Thumbnails.comhost.dll'
$classes = 'Software\Classes'
$capabilities = 'Software\STPViewer\Capabilities'
$install = $Action -eq 'Install'
$viewer = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ViewerPath)
if ($install -and $OpenWith -and -not (Test-Path -LiteralPath $viewer -PathType Leaf)) { throw "Missing $viewer" }
if ($install -and $Thumbnails -and -not (Test-Path -LiteralPath $hostPath -PathType Leaf)) { throw "Missing $hostPath" }

# Only manage named entries we own. Never set an extension's default or Windows UserChoice.
function Get-Entry([string]$Path, [string]$Name, [string]$Value) {
    [pscustomobject]@{ Path = $Path; Name = $Name; Value = $Value }
}

$entries = @(
    if ($OpenWith) {
        Get-Entry "$classes\$progId\shell\open\command" '' ('"{0}" "%1"' -f $viewer)
        Get-Entry "$classes\$progId\Application" 'ApplicationName' 'STPViewer'
        Get-Entry "$classes\$progId" '' 'STPViewer CAD model'
        Get-Entry $capabilities 'ApplicationName' 'STPViewer'
        Get-Entry $capabilities 'ApplicationDescription' 'View STEP and STL models with STPViewer.'
        foreach ($ext in $extensions) {
            Get-Entry "$classes\$ext\OpenWithProgids" $progId ''
            Get-Entry "$capabilities\FileAssociations" $ext $progId
        }
        Get-Entry 'Software\RegisteredApplications' 'STPViewer' $capabilities
    }
    if ($Thumbnails) {
        Get-Entry "$classes\CLSID\$clsid\InprocServer32" '' $hostPath
        Get-Entry "$classes\CLSID\$clsid\InprocServer32" 'ThreadingModel' 'Apartment'
        foreach ($ext in $extensions) { Get-Entry "$classes\$ext\$handler" '' $clsid }
    }
)

function Read-Entry($Root, $Entry) {
    $key = $Root.OpenSubKey($Entry.Path)
    if ($null -ne $key) {
        try { $key.GetValue($Entry.Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
        finally { $key.Dispose() }
    }
}

# Preflight the entire selection before writing. Do not mask a machine-wide provider either.
function Update-Entries($User, $Machine) {
    foreach ($entry in $entries) {
        $current = Read-Entry $User $entry
        if ($null -ne $current -and $current -ne $entry.Value) {
            if ($install -or $entry.Path -like '*\InprocServer32' -or $entry.Path -like '*\open\command') {
                throw "Registration already in use at $($entry.Path). Remove it from the original folder first."
            }
        }
        if ($install -and $entry.Path.EndsWith($handler)) {
            $system = Read-Entry $Machine $entry
            if ($null -ne $system -and $system -ne $clsid) { throw "Another thumbnail provider owns $($entry.Path)." }
        }
    }
    foreach ($entry in $entries) {
        if ($install) {
            $key = $User.CreateSubKey($entry.Path)
            try { $key.SetValue($entry.Name, $entry.Value, [Microsoft.Win32.RegistryValueKind]::String) }
            finally { $key.Dispose() }
        } elseif ((Read-Entry $User $entry) -eq $entry.Value) {
            $key = $User.OpenSubKey($entry.Path, $true)
            try { $key.DeleteValue($entry.Name, $false) }
            finally { $key.Dispose() }
        }
    }
    if (-not $install) {
        # Keep shared extension keys and any keys with other applications' values.
        $paths = @($entries.Path)
        if ($OpenWith) { $paths += @("$classes\$progId\shell\open", "$classes\$progId\shell") }
        if ($Thumbnails) { $paths += "$classes\CLSID\$clsid" }
        foreach ($path in ($paths | Sort-Object -Unique | Sort-Object Length -Descending)) {
            if ($path -eq 'Software\RegisteredApplications' -or $path.EndsWith('\OpenWithProgids')) { continue }
            $key = $User.OpenSubKey($path)
            if ($null -eq $key) { continue }
            try { $empty = $key.ValueCount -eq 0 -and $key.SubKeyCount -eq 0 }
            finally { $key.Dispose() }
            if ($empty) { $User.DeleteSubKey($path, $false) }
        }
    }
}

if ($PSCmdlet.ShouldProcess('Current user, STEP/STL Explorer integration', $Action)) {
    Update-Entries ([Microsoft.Win32.Registry]::CurrentUser) ([Microsoft.Win32.Registry]::LocalMachine)
    if (-not ('STPViewer.Shell' -as [type])) {
        Add-Type -Namespace STPViewer -Name Shell -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("shell32.dll")]
public static extern void SHChangeNotify(int eventId, uint flags, System.IntPtr a, System.IntPtr b);
'@
    }
    [STPViewer.Shell]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
}
