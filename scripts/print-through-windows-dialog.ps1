# Opens a PDF in Excise, presses Ctrl+P, and works Windows' print dialog as a person would: looks at the
# preview, takes "Microsoft Print to PDF", prints, names the file, and counts its pages.
#
#   pwsh scripts/print-through-windows-dialog.ps1 [-Pdf file] [-Output folder]
#
# It needs a signed-in desktop, takes the mouse and keyboard, and presses Print only once the dialog shows
# "Microsoft Print to PDF" as its printer. Screenshots and the dialog's controls are left in -Output.
# Run it through scripts/run-print-tests.ps1 -Dialog, which builds first.
param(
    [string] $Pdf = 'test-pdfs/sample-pdfs/usgs-fs-2020-3001-north-slope-oil-gas-assessment.pdf',
    [string] $Output = 'artifacts/print-dialog')
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing

$printer = 'Microsoft Print to PDF'
$app = 'Excise.Desktop/bin/Release/net10.0/Excise.App.exe'
if (Get-Process Excise.App -ErrorAction SilentlyContinue) { throw 'Close Excise first.' }

New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path
$Pdf = (Resolve-Path $Pdf).Path
$printed = Join-Path $Output 'printed.pdf'
Remove-Item $printed -ErrorAction SilentlyContinue

$UIA = [System.Windows.Automation.AutomationElement]
$Everything = [System.Windows.Automation.Condition]::TrueCondition
$Scope = [System.Windows.Automation.TreeScope]

function WaitFor([string] $what, [int] $seconds, [scriptblock] $find) {
    $end = (Get-Date).AddSeconds($seconds)
    do {
        $found = & $find
        if ($found) { return $found }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $end)
    Screenshot 'failed'
    throw "Waited $seconds seconds for $what."
}

function Screenshot([string] $name) {
    $area = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $picture = [System.Drawing.Bitmap]::new($area.Width, $area.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($picture)
    try {
        $graphics.CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
        $picture.Save((Join-Path $Output "$name.png"))
    }
    finally { $graphics.Dispose(); $picture.Dispose() }
}

function Parts($element) {
    # A part can vanish while it is read.
    try { @($element.FindAll($Scope::Descendants, $Everything)) } catch { @() }
}

function KindOf($part) { $part.Current.ControlType.ProgrammaticName -replace '^ControlType\.', '' }

function Describe($window) {
    Parts $window | ForEach-Object {
        try { '{0} "{1}" id={2} class={3}' -f (KindOf $_), $_.Current.Name, $_.Current.AutomationId, $_.Current.ClassName } catch { }
    }
}

function Press($part) {
    $part.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

# Every window that was not there before Ctrl+P, also one that belongs to Excise's own window.
function NewWindows($before, $main) {
    $all = @($UIA::RootElement.FindAll($Scope::Children, $Everything)) + @(
        Parts $main | Where-Object { (KindOf $_) -eq 'Window' })
    $all | Where-Object { $_.Current.NativeWindowHandle -ne 0 -and $_.Current.NativeWindowHandle -notin $before }
}

# The print dialog is the new window with a Print button.
function PrintButton($window) {
    Parts $window | Where-Object { (KindOf $_) -eq 'Button' -and $_.Current.Name -eq 'Print' } | Select-Object -First 1
}

$excise = Start-Process $app -ArgumentList "`"$Pdf`"" -PassThru
try {
    $main = WaitFor 'the Excise window' 60 {
        $excise.Refresh()
        if ($excise.MainWindowHandle -ne 0) { $UIA::FromHandle($excise.MainWindowHandle) }
    }
    $file = Split-Path $Pdf -Leaf
    WaitFor "$file to open" 60 { $main.Current.Name -like "*$file*" } | Out-Null
    $before = @($UIA::RootElement.FindAll($Scope::Children, $Everything) | ForEach-Object { $_.Current.NativeWindowHandle })

    # Excise's window takes no focus through UI Automation, so bring it forward as the taskbar would.
    $shell = New-Object -ComObject WScript.Shell
    WaitFor 'Excise to come to the front' 30 { $shell.AppActivate($excise.Id) } | Out-Null
    Start-Sleep -Seconds 1
    [System.Windows.Forms.SendKeys]::SendWait('^p')
    $dialog = WaitFor 'the print dialog' 60 { NewWindows $before $main | Where-Object { PrintButton $_ } | Select-Object -First 1 }
    Start-Sleep -Seconds 5 # for the preview
    Screenshot 'dialog'
    Describe $dialog | Tee-Object (Join-Path $Output 'dialog.txt') | Out-Host
    if ($dialog.Current.ClassName -eq '#32770') { throw "This is Windows' older dialog. The current one did not open." }

    # The dialog must know how many sheets there are, which it learns from Excise's preview.
    $pages = [int](dotnet run --project Excise.Cli -c Release -- info $Pdf --json | ConvertFrom-Json).pageCount
    $names = @(Parts $dialog | ForEach-Object { $_.Current.Name }) -join "`n"
    if ($names -notmatch "(\bof|/)\s*$pages\b|\b$pages\s+(page|sheet)") { throw "The dialog does not show that there are $pages sheets. See dialog.txt." }

    # Take the PDF printer.
    function Chosen {
        Parts $dialog | Where-Object { (KindOf $_) -eq 'ComboBox' } | ForEach-Object {
            $combo = $_
            $pattern = $null
            if ($combo.TryGetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern, [ref] $pattern)) {
                $pattern.Current.GetSelection() | ForEach-Object { $_.Current.Name; Parts $_ | ForEach-Object { $_.Current.Name } }
            }
        }
    }
    if ((Chosen) -notcontains $printer) {
        $combo = Parts $dialog | Where-Object { (KindOf $_) -eq 'ComboBox' -and "$($_.Current.Name) $($_.Current.AutomationId)" -match 'printer' } |
            Select-Object -First 1
        if (-not $combo) { throw 'No list of printers was found in the dialog. See dialog.txt.' }
        $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $item = WaitFor "`"$printer`" in the list" 15 {
            Parts $UIA::RootElement | Where-Object { (KindOf $_) -eq 'ListItem' -and
                ($_.Current.Name -eq $printer -or (Parts $_ | Where-Object { $_.Current.Name -eq $printer })) } | Select-Object -First 1
        }
        $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Seconds 3
    }
    # Never print on anything else.
    if ((Chosen) -notcontains $printer) { throw "The dialog does not show `"$printer`" as its printer, so nothing was printed." }
    Screenshot 'chosen'
    Press (PrintButton $dialog)

    # Windows asks where the file goes.
    $save = WaitFor 'the question for a file name' 60 {
        @($UIA::RootElement.FindAll($Scope::Children, $Everything)) + @(Parts $main | Where-Object { (KindOf $_) -eq 'Window' }) |
            Where-Object { $_.Current.ClassName -eq '#32770' } | Select-Object -First 1
    }
    $name = WaitFor 'its file name box' 15 {
        Parts $save | Where-Object { (KindOf $_) -eq 'Edit' -and $_.Current.AutomationId -eq '1001' } | Select-Object -First 1
    }
    $name.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($printed)
    Press (Parts $save | Where-Object { (KindOf $_) -eq 'Button' -and $_.Current.AutomationId -eq '1' } | Select-Object -First 1)

    WaitFor 'the printed file' 120 {
        (Test-Path $printed) -and (Get-Item $printed).Length -gt 0 -and
            -not (Get-PrintJob -PrinterName $printer -ErrorAction SilentlyContinue)
    } | Out-Null
    $sheets = [int](dotnet run --project Excise.Cli -c Release -- info $printed --json | ConvertFrom-Json).pageCount
    if ($sheets -ne $pages) { throw "$pages pages were sent and $sheets were printed." }
    Write-Host "Windows' print dialog showed the preview and printed $sheets sheets. Look at $Output\dialog.png."
}
catch {
    Screenshot 'failed'
    Write-Host 'The windows on screen:'
    $UIA::RootElement.FindAll($Scope::Children, $Everything) | ForEach-Object {
        Write-Host ('"{0}" class={1} process={2}' -f $_.Current.Name, $_.Current.ClassName, $_.Current.ProcessId)
    }
    throw
}
finally {
    if (-not $excise.HasExited) { $excise.Kill() }
}
