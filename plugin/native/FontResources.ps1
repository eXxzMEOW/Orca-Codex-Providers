# WPF resolves embedded typefaces through the entry assembly's .g.resources stream.
param([Parameter(Mandatory=$true)][string]$OutputPath)
$ErrorActionPreference = 'Stop'
$stream = [IO.File]::Open($OutputPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try {
    $writer = [Resources.ResourceWriter]::new($stream)
    try {
        foreach ($name in 'Geist.ttf', 'OFL.txt') {
            $file = [IO.File]::OpenRead((Join-Path $PSScriptRoot "fonts\$name"))
            $writer.AddResource('fonts/' + $name.ToLowerInvariant(), $file, $true)
        }
    } finally { $writer.Dispose() }
} finally { $stream.Dispose() }
