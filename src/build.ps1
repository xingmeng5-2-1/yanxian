# Backwards-compatible invocation from src/. Use the 2.0 build pipeline at the repository root.
& (Join-Path $PSScriptRoot '..\build.ps1') @args
