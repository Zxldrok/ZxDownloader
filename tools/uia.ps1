# Helper UIA pour la vérification de ZX Downloader (WinUI 3).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

function Get-Root {
    $proc = Get-Process | Where-Object { $_.ProcessName -eq 'ZxDownloader.App' } | Select-Object -First 1
    if (-not $proc) { throw 'Application ZX Downloader non trouvée.' }
    return [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
}

function Get-ControlType {
    param([string]$Name)
    switch ($Name) {
        'Button'   { return [System.Windows.Automation.ControlType]::Button }
        'ComboBox' { return [System.Windows.Automation.ControlType]::ComboBox }
        'CheckBox' { return [System.Windows.Automation.ControlType]::CheckBox }
        'Edit'     { return [System.Windows.Automation.ControlType]::Edit }
        'Text'     { return [System.Windows.Automation.ControlType]::Text }
        'ListItem' { return [System.Windows.Automation.ControlType]::ListItem }
        'TabItem'  { return [System.Windows.Automation.ControlType]::TabItem }
        'Slider'   { return [System.Windows.Automation.ControlType]::Slider }
        default    { return $null }
    }
}

function Find-ByName {
    param($Root, [string]$Name, [string]$TypeName)
    $nameCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $ct = Get-ControlType $TypeName
    if ($ct) {
        $typeCond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ct)
        $cond = New-Object System.Windows.Automation.AndCondition($nameCond, $typeCond)
    } else {
        $cond = $nameCond
    }
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Find-ByType {
    param($Root, [string]$TypeName)
    $ct = Get-ControlType $TypeName
    if (-not $ct) { return @() }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ct)
    return $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Invoke-Click {
    param($Element)
    if ($null -eq $Element) { throw 'Elément introuvable.' }
    $pattern = $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}

function Show-Element {
    param($Element)
    if ($null -eq $Element) { return $null }
    $rect = $Element.BoundingRectangle
    $enabled = $Element.Current.IsEnabled
    $name = $Element.Current.Name
    $type = $Element.Current.ControlType.ProgrammaticName
    return "{0} | {1} | enabled={2} | rect={3}" -f $name, $type, $enabled, $rect
}