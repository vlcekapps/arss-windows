[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$repositoryDirectory = Split-Path -Parent $PSScriptRoot

function Assert-GuideSourceContract {
    param([bool] $Condition, [string] $Message)
    if (-not $Condition) { throw "Guide detail source contract: $Message" }
}

function Get-GuideMethodSource {
    param([string] $Source, [string] $Name)
    # Deliberately a source-wiring guard, not a C# parser or a runtime UI test.
    $pattern = '(?ms)^    private\s+(?:async\s+)?[\w<>?]+\s+' + [regex]::Escape($Name) + '\s*\([^)]*\)\s*(?:=>[^;]*;|\{.*?^    \})'
    $found = [regex]::Matches($Source, $pattern)
    Assert-GuideSourceContract ($found.Count -eq 1) "Expected one recognizable $Name method. Update this guard when intentionally refactoring."
    return $found[0].Value
}

[xml] $document = Get-Content -LiteralPath (Join-Path $repositoryDirectory "Pages/TvGuidePage.xaml") -Raw
$source = Get-Content -LiteralPath (Join-Path $repositoryDirectory "Pages/TvGuidePage.Details.cs") -Raw
$pageSource = Get-Content -LiteralPath (Join-Path $repositoryDirectory "Pages/TvGuidePage.xaml.cs") -Raw
$xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml"
$lists = @($document.SelectNodes("//*") | Where-Object { $_.GetAttribute("Name", $xamlNamespace) -ceq "ProgramList" })
Assert-GuideSourceContract ($lists.Count -eq 1) "Expected exactly one ProgramList."
$list = $lists[0]
Assert-GuideSourceContract ($list.LocalName -ceq "ListView" -and $list.GetAttribute("IsItemClickEnabled") -ieq "True") "Programmes must retain native, explicit item activation."
Assert-GuideSourceContract ($list.GetAttribute("ItemClick") -ceq "ProgramList_ItemClick") "The list must use its explicit ItemClick handler."
Assert-GuideSourceContract ($list.GetAttribute("SelectionChanged") -ceq "ProgramList_SelectionChanged") "Selection must use the availability-only handler."
Assert-GuideSourceContract (-not $list.HasAttribute("KeyDown") -and -not $list.HasAttribute("KeyUp")) "Do not duplicate native Enter activation with key handlers."
Assert-GuideSourceContract ($pageSource -match 'ListFocus\.Configure\(\s*ProgramList\s*\)') "Retain the existing repeated-key guard."
$buttons = @($document.SelectNodes("//*") | Where-Object { $_.GetAttribute("Name", $xamlNamespace) -ceq "ProgramDetailButton" })
Assert-GuideSourceContract ($buttons.Count -eq 1 -and $buttons[0].GetAttribute("Click") -ceq "ProgramDetailButton_Click") "Retain an explicit visible detail button."

$selection = Get-GuideMethodSource $source "ProgramList_SelectionChanged"
Assert-GuideSourceContract ($selection -match '=>\s*UpdateDetailAvailability\(\s*\)\s*;') "Arrow selection may only update detail availability."
$availability = Get-GuideMethodSource $source "UpdateDetailAvailability"
Assert-GuideSourceContract ($availability -notmatch '\b(?:ShowProgramDetailsAsync|ShowAsync|LaunchUriAsync|Focus|SelectedOrFirst)\(') "Updating button availability must not open content or move focus."
$activation = Get-GuideMethodSource $source "ProgramList_ItemClick"
Assert-GuideSourceContract ($activation -match 'e\.ClickedItem\s+is\s+GuideProgramView\s+selected' -and $activation -match 'await\s+ShowProgramDetailsAsync\(selected\)') "List activation must use the clicked programme, not an earlier selection."
$buttonActivation = Get-GuideMethodSource $source "ProgramDetailButton_Click"
Assert-GuideSourceContract ($buttonActivation -match 'ProgramList\.SelectedItem\s+is\s+GuideProgramView\s+selected' -and $buttonActivation -match 'await\s+ShowProgramDetailsAsync\(selected\)') "The visible detail button must invoke the selected programme explicitly."

$detail = Get-GuideMethodSource $source "ShowProgramDetailsAsync"
$textBoxes = [regex]::Matches($detail, '(?s)var\s+text\s*=\s*new\s+TextBox\s*\{(?<properties>.*?)\};')
Assert-GuideSourceContract ($textBoxes.Count -eq 1) "Expected the native programme-information TextBox."
$properties = $textBoxes[0].Groups["properties"].Value
$multiline = [regex]::Match($properties, '\bAcceptsReturn\s*=\s*true\s*,')
$textAssignment = [regex]::Match($properties, '\bText\s*=\s*string\.Join\(Environment\.NewLine,\s*lines\)\s*,')
Assert-GuideSourceContract ($multiline.Success -and $textAssignment.Success -and $multiline.Index -lt $textAssignment.Index) "AcceptsReturn must be true BEFORE assigning multiline Text; the opposite order truncates the actual WinUI value."
Assert-GuideSourceContract ($properties -match '\bIsReadOnly\s*=\s*true\s*,') "Programme information must remain read-only and selectable."
Assert-GuideSourceContract ($detail -match 'DefaultButton\s*=\s*ContentDialogButton\.None') "Opening the detail must not arm a default browser action."
Assert-GuideSourceContract ($detail -match 'dialog\.Opened\s*\+=\s*\([^)]*\)\s*=>\s*text\.Focus\(FocusState\.Programmatic\)') "Initial focus must remain in the information text, not a web button."
Assert-GuideSourceContract ($detail -match '_detailDialog\s+is\s+not\s+null' -and $detail -match '(?s)_detailDialog\s*=\s*dialog\s*;.*?await\s+dialog\.ShowAsync\(\)') "Guard reentrant activation before showing the modal."
Assert-GuideSourceContract ($detail -match '_displayedStation\s+is\s+not\s+\{\s*\}\s+station' -and $detail -match 'GuideProgramDetails\.Create\(selected\.Model,\s*station\)') "Details must use the displayed station and selected programme snapshot."
Assert-GuideSourceContract ($detail -match '(?s)finally\s*\{\s*if\s*\(ReferenceEquals\(_detailDialog,\s*dialog\)\)\s*_detailDialog\s*=\s*null;\s*if\s*\(_loaded\s*&&\s*IsLoaded\s*&&\s*generation\s*==\s*_requestGeneration\s*&&\s*Programs\.Contains\(selected\)\)\s*\{\s*ProgramList\.SelectedItem\s*=\s*selected;\s*ListFocus\.SelectedOrFirst\(ProgramList\);') "Finally must restore the same row only on the same active page/request generation."
$unload = Get-GuideMethodSource $pageSource "Page_Unloaded"
Assert-GuideSourceContract ($unload -match '_detailDialog\?\.Hide\(\)') "Leaving the guide page must close its detail dialog."

$clickPosition = $detail.IndexOf("button.Click +=", [StringComparison]::Ordinal)
$launches = [regex]::Matches($source, '\bLauncher\.LaunchUriAsync\(')
$launchPosition = $detail.IndexOf("Launcher.LaunchUriAsync(", [StringComparison]::Ordinal)
Assert-GuideSourceContract ($launches.Count -eq 1 -and $clickPosition -ge 0 -and $launchPosition -gt $clickPosition) "The only browser launch must remain inside an explicit web-button click handler."
Assert-GuideSourceContract ($detail -match 'GuideProgramDetails\.SafeWebLink\(address\)\s+is\s+null\s*\|\|\s*!await\s+Launcher\.LaunchUriAsync\(address\)') "Revalidate the address before the explicit external browser launch."
Assert-GuideSourceContract ($detail -notmatch '\b(?:WebView|WebView2)\b') "Do not embed a browser in programme details."

Write-Host "Guide detail source-contract checks passed: full multiline text, explicit activation, guarded modal/focus return, validated external links."
Write-Host "This is a source-wiring check, not runtime keyboard, UI Automation, NVDA, or speech certification."
