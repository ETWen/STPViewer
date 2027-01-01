#Requires -Version 5.1
param([Parameter(Mandatory)][string]$PublishDir)

$ErrorActionPreference = 'Stop'
$scriptPath = (Resolve-Path -LiteralPath (Join-Path $PublishDir 'Explorer.ps1')).Path
$viewerPath = Join-Path (Split-Path $scriptPath) 'STPViewer.exe'
$root = [Microsoft.Win32.Registry]::CurrentUser
$testKey = 'Software\STPViewer-Test-' + [guid]::NewGuid().ToString('N')
$user = $root.CreateSubKey("$testKey\User")
$machine = $root.CreateSubKey("$testKey\Machine")

function Test-Change([string]$Operation, [switch]$Files, [switch]$Images) {
    # Load only the registration plan. Apply it to the test keys, never the real associations.
    . $scriptPath -Action $Operation -OpenWith:$Files -Thumbnails:$Images -WhatIf
    Update-Entries $user $machine
}

function Assert-Value($Path, $Name, $Expected) {
    $key = $user.OpenSubKey($Path)
    $actual = $null
    if ($null -ne $key) {
        try { $actual = $key.GetValue($Name) }
        finally { $key.Dispose() }
    }
    if ($actual -cne $Expected) { throw "Unexpected $Path [$Name] = '$actual'" }
}

function Add-TestValue($Root, $Path, $Name, $Value) {
    $key = $Root.CreateSubKey($Path)
    try { $key.SetValue($Name, $Value) }
    finally { $key.Dispose() }
}

try {
    $classes = 'Software\Classes'
    $provider = 'ShellEx\{E357FCCD-A995-4576-B01F-234630154E96}'
    $id = '{37A63424-79E6-4DCE-8C70-73E08289C4D8}'
    $command = "$classes\STPViewer.CAD\shell\open\command"
    $choice = 'Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.step\UserChoice'
    Add-TestValue $user $choice 'ProgId' 'OtherCAD'
    Add-TestValue $user "$classes\.step" '' 'OtherCAD'
    Add-TestValue $user "$classes\.step\OpenWithProgids" 'OtherCAD' ''
    Add-TestValue $machine "$classes\.stl\$provider" '' 'OtherProvider'
    $blocked = $false
    try { Test-Change Install -Files -Images }
    catch { if ($_.Exception.Message -notlike 'Another thumbnail provider*') { throw }; $blocked = $true }
    if (!$blocked) { throw 'Machine-wide thumbnail handler was masked' }
    Assert-Value $command '' $null
    $machine.DeleteSubKey("$classes\.stl\$provider")

    Test-Change Install -Files
    Assert-Value $command '' ('"{0}" "%1"' -f $viewerPath)
    Assert-Value "$classes\.step\$provider" '' $null
    Test-Change Install -Images
    Test-Change Install -Files -Images
    Assert-Value 'Software\RegisteredApplications' 'STPViewer' 'Software\STPViewer\Capabilities'
    Assert-Value "$classes\CLSID\$id\InprocServer32" 'ThreadingModel' 'Apartment'
    foreach ($extension in '.step', '.stp', '.stl') {
        Assert-Value "$classes\$extension\OpenWithProgids" 'STPViewer.CAD' ''
        Assert-Value 'Software\STPViewer\Capabilities\FileAssociations' $extension 'STPViewer.CAD'
        Assert-Value "$classes\$extension\$provider" '' $id
    }
    # An older copy of the script must not remove a different installation.
    Add-TestValue $user $command '' '"C:\Other folder\STPViewer.exe" "%1"'
    foreach ($action in 'Install', 'Remove') {
        $blocked = $false
        try { Test-Change $action -Files -Images }
        catch { if ($_.Exception.Message -notlike 'Registration already in use*') { throw }; $blocked = $true }
        if (!$blocked) { throw "Different installation was not protected during $action" }
        Assert-Value $command '' '"C:\Other folder\STPViewer.exe" "%1"'
        Assert-Value "$classes\.stp\$provider" '' $id
    }
    Add-TestValue $user $command '' ('"{0}" "%1"' -f $viewerPath)
    Add-TestValue $user "$classes\.stl\$provider" '' 'Replacement'
    Test-Change Remove -Images
    Assert-Value "$classes\.stl\$provider" '' 'Replacement'
    Assert-Value "$classes\.stp\$provider" '' $null
    Assert-Value $command '' ('"{0}" "%1"' -f $viewerPath)
    Test-Change Remove -Files
    Test-Change Remove -Files -Images
    Assert-Value $command '' $null
    Assert-Value 'Software\RegisteredApplications' 'STPViewer' $null
    Assert-Value "$classes\.step\OpenWithProgids" 'STPViewer.CAD' $null
    Assert-Value "$classes\.step\OpenWithProgids" 'OtherCAD' ''
    Assert-Value "$classes\.step" '' 'OtherCAD'
    Assert-Value $choice 'ProgId' 'OtherCAD'
    'Explorer registration tests passed'
}
finally {
    $user.Dispose()
    $machine.Dispose()
    $root.DeleteSubKeyTree($testKey)
}
