#Requires -Version 5.1
<#
.SYNOPSIS
    Compila e executa os testes isolados do instalador.
#>

[CmdletBinding()]
param(
    [string]$StageDirectory
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$source = [IO.Path]::GetFullPath((Join-Path $scriptDir '..\CaiporasInstaller.cs'))
$launcher = [IO.Path]::GetFullPath((Join-Path $scriptDir '..\CaiporasLauncher.cs'))
$testSource = Join-Path $scriptDir 'CaiporasInstallerTests.cs'
$manifest = [IO.Path]::GetFullPath((Join-Path $scriptDir '..\client-mods.json'))

$candidates = @(
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe',
    'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
)
$compiler = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $compiler) {
    throw 'O compilador do .NET Framework nao foi encontrado.'
}
$framework = Split-Path -Parent $compiler

$testRoot = Join-Path $env:TEMP ("caiporas-installer-test-build-" + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $testRoot
$output = Join-Path $testRoot 'CaiporasInstallerTests.exe'

try {
    & $compiler /nologo /target:exe /optimize+ /main:CaiporasInstallerTests "/out:$output" `
        "/reference:$framework\mscorlib.dll" `
        "/reference:$framework\System.dll" `
        "/reference:$framework\System.Net.dll" `
        "/reference:$framework\System.Core.dll" `
        "/reference:$framework\System.IO.Compression.dll" `
        "/reference:$framework\System.IO.Compression.FileSystem.dll" `
        "/resource:$manifest,CaiporasInstaller.client-mods.json" `
        $source $launcher $testSource

    if ($LASTEXITCODE -ne 0) {
        throw 'A compilacao dos testes falhou.'
    }

    $testArguments = @($manifest)
    if ($StageDirectory) { $testArguments += $StageDirectory }
    & $output @testArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Os testes falharam com codigo $LASTEXITCODE."
    }
}
finally {
    $resolvedTemp = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
    $resolvedTestRoot = [IO.Path]::GetFullPath($testRoot)
    if ($resolvedTestRoot.StartsWith($resolvedTemp, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path -Leaf $resolvedTestRoot).StartsWith('caiporas-installer-test-build-')) {
        Remove-Item -LiteralPath $resolvedTestRoot -Recurse -Force
    }
}
