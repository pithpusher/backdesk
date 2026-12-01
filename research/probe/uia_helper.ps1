# Runs ON the hidden desktop. Asks: does UI Automation see and drive windows there?
param([string]$Out)
$r = @{}
try {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $AE = [Windows.Automation.AutomationElement]
    $root = $AE::RootElement
    $kids = $root.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition)
    $r.root_children = @($kids | ForEach-Object { $_.Current.Name })
    $win = $root.FindFirst([Windows.Automation.TreeScope]::Children,
        (New-Object Windows.Automation.PropertyCondition($AE::NameProperty, 'Character Map')))
    $r.found_window = [bool]$win
    if ($win) {
        $all = $win.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
        $r.descendant_count = $all.Count
        $btn = $win.FindFirst([Windows.Automation.TreeScope]::Descendants,
            (New-Object Windows.Automation.PropertyCondition($AE::NameProperty, 'Select')))
        $r.found_select_button = [bool]$btn
        if ($btn) {
            $btn.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $r.invoked = $true
        }
    }
} catch { $r.error = $_.Exception.Message }
$r | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 $Out
