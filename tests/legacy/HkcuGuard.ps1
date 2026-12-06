# Shared HKCU Uninstall invariance guard for all tests/legacy/*.ps1 scripts.
# Snapshots every key matching HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop*
# and fails the test script if any key or property is added, modified, or removed.

function Get-HkcuUninstallSnapshot {
    $basePath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
    $result = New-Object 'System.Collections.Generic.List[object]'
    if (Test-Path -LiteralPath $basePath) {
        $keys = @(Get-ChildItem -LiteralPath $basePath -ErrorAction SilentlyContinue |
            Where-Object { $_.PSChildName -like 'PDFMathTranslate-Desktop*' } |
            Sort-Object PSChildName)
        foreach ($k in $keys) {
            $props = [ordered]@{}
            foreach ($name in ($k.GetValueNames() | Sort-Object)) {
                $val = $k.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                $props[$name] = if ($null -eq $val) { '<NULL>' } else { [string]$val }
            }
            $result.Add([ordered]@{
                Key = $k.PSChildName
                Values = $props
            })
        }
    }
    return [string](ConvertTo-Json -InputObject @($result.ToArray()) -Depth 5 -Compress)
}

function Assert-HkcuUninstallUnchanged {
    param(
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [string]$BeforeSnapshot,
        [Parameter(Mandatory = $true)]
        [string]$ScriptName
    )
    [string]$afterSnapshot = Get-HkcuUninstallSnapshot
    if ($BeforeSnapshot -ne $afterSnapshot) {
        Write-Error "HKCU GUARD FAIL [$ScriptName]: HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop* changed during test execution!`nBEFORE: $BeforeSnapshot`nAFTER:  $afterSnapshot"
        throw "HKCU Uninstall key modified by $ScriptName"
    }
    Write-Output "PASS [HKCU Guard]: HKCU:\...\Uninstall\PDFMathTranslate-Desktop* unchanged ($ScriptName)"
}
