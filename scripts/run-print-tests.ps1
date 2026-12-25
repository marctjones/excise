# Prints on this Windows computer to "Microsoft Print to PDF" and checks the files: pages, paper, copies, look.
#
#   pwsh scripts/run-print-tests.ps1            # without the print dialog
#   pwsh scripts/run-print-tests.ps1 -Dialog    # then once more through the real dialog and its preview
#
# Nothing goes to a real printer and the default printer stays as it is. Where mutool is on the PATH it reads
# the printed files; without it Excise does. -Dialog takes the mouse and keyboard for about a minute.
# Set EXCISE_PRINT_TESTS_KEEP to a folder to keep pictures of the sheets that look wrong.
param([switch] $Dialog)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

function DefaultPrinter { (Get-CimInstance Win32_Printer -Filter 'Default = TRUE').Name }

if (-not (Get-Printer -Name 'Microsoft Print to PDF' -ErrorAction SilentlyContinue)) {
    throw 'The printer "Microsoft Print to PDF" is not installed. Turn it on under Windows features.'
}
$defaultBefore = DefaultPrinter
$allowBefore = $env:EXCISE_ALLOW_MISSING_ORACLES
$env:EXCISE_PRINT_TESTS = '1'
if (-not (Get-Command mutool -ErrorAction SilentlyContinue)) { $env:EXCISE_ALLOW_MISSING_ORACLES = '1' }
try {
    dotnet build Excise.App.Tests -c Release -v q
    if ($LASTEXITCODE -ne 0) { throw 'the build failed' }
    dotnet test --project Excise.App.Tests -c Release --no-build --filter-class '*.PrintedPaperTests' --output Detailed
    if ($LASTEXITCODE -ne 0) { throw 'printing without the dialog failed' }
    if ($Dialog) { & (Join-Path $PSScriptRoot 'print-through-windows-dialog.ps1') }
}
finally {
    $env:EXCISE_PRINT_TESTS = $null
    $env:EXCISE_ALLOW_MISSING_ORACLES = $allowBefore
}
if ((DefaultPrinter) -ne $defaultBefore) { throw 'the default printer changed' }
Write-Host 'Printing works.'
