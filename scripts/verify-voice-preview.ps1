[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$voiceRepositoryDirectory = Split-Path -Parent $PSScriptRoot

function Assert-VoiceSourceContract {
    param([bool] $Condition, [string] $Message)
    if (-not $Condition) { throw "Voice preview source contract: $Message" }
}

function Get-VoiceMethodSource {
    param([string] $Source, [string] $Name)
    # This deliberately checks the known source wiring, not arbitrary C# syntax.
    $pattern = '(?ms)^    (?:private|public)\s+(?:static\s+)?(?:async\s+)?[\w<>?]+\s+' +
        [regex]::Escape($Name) + '\s*\([^)]*\)\s*(?:=>[^;]*;|\{.*?^    \})'
    $found = [regex]::Matches($Source, $pattern)
    Assert-VoiceSourceContract ($found.Count -eq 1) "Expected one recognizable $Name method. Update this guard when intentionally refactoring."
    return $found[0].Value
}

$voicePageSource = Get-Content -LiteralPath (Join-Path $voiceRepositoryDirectory 'Pages/SettingsPage.Voice.cs') -Raw
$voiceServiceSource = Get-Content -LiteralPath (Join-Path $voiceRepositoryDirectory 'Services/WindowsVoiceService.cs') -Raw
$voicePreview = Get-VoiceMethodSource $voicePageSource 'VoicePreview_Click'
$voiceSessionQuery = Get-VoiceMethodSource $voiceServiceSource 'CanSpeakNow'
$voiceSpeak = Get-VoiceMethodSource $voiceServiceSource 'SpeakAsync'

$voiceResourceKeys = @(
    'VoiceStopPreview', 'VoiceExamplePodcast', 'VoiceExampleArticle', 'VoiceExampleEpisode',
    'VoicePreviewCompleted', 'VoicePreviewStopped', 'VoiceUnavailable'
)
$voiceLocalizedKeySets = @{}
foreach ($voiceLocale in @('cs-CZ', 'en-US')) {
    [xml] $voiceResources = Get-Content -LiteralPath (Join-Path $voiceRepositoryDirectory "Strings/$voiceLocale/Resources.resw") -Raw
    $voiceLocalizedKeys = @($voiceResources.SelectNodes('/root/data') | Where-Object {
        $_.GetAttribute('name').StartsWith('Voice', [StringComparison]::Ordinal)
    } | ForEach-Object { $_.GetAttribute('name') } | Sort-Object)
    $voiceLocalizedKeySets[$voiceLocale] = $voiceLocalizedKeys -join "`n"
    foreach ($voiceKey in $voiceResourceKeys) {
        Assert-VoiceSourceContract ($voiceKey -cmatch '^[A-Za-z][A-Za-z0-9]*$') 'Runtime voice labels must use dedicated simple resource keys, not XAML property identifiers.'
        $voiceEntries = @($voiceResources.SelectNodes('/root/data') | Where-Object { $_.GetAttribute('name') -ceq $voiceKey })
        Assert-VoiceSourceContract ($voiceEntries.Count -eq 1) "Expected one $voiceKey resource in $voiceLocale."
        $voiceValues = @($voiceEntries[0].SelectNodes('value'))
        Assert-VoiceSourceContract ($voiceValues.Count -eq 1 -and -not [string]::IsNullOrWhiteSpace($voiceValues[0].InnerText)) "Expected a nonempty $voiceKey translation in $voiceLocale."
    }
}
Assert-VoiceSourceContract ($voiceLocalizedKeySets['cs-CZ'] -ceq $voiceLocalizedKeySets['en-US']) 'Czech and English must expose the same voice resource key set (translated values may differ).'
Assert-VoiceSourceContract ($voicePreview -match 'previewButton\.Content\s*=\s*Strings\.Get\("VoiceStopPreview"\)') 'The active preview button must use the dedicated runtime VoiceStopPreview key.'
Assert-VoiceSourceContract ($voicePreview -notmatch 'Strings\.Get\("[^"\r\n]*\.[^"\r\n]*"\)') 'Do not request XAML property resources such as StopVoiceButton.Content through ResourceLoader.GetString.'

Assert-VoiceSourceContract ($voicePreview -match '_voicePreview\s+is\s+not\s+null\)\s*\{\s*_voicePreview\.Cancel\(\);\s*return;\s*\}') 'Repeated activation of the preview button must stop the active preview.'
Assert-VoiceSourceContract ($voicePreview -match 'SpeakAsync\(text,\s*cancellation\.Token,\s*userInitiated:\s*true\)') 'An explicit preview must use the user-initiated speech policy.'
foreach ($voiceButton in @('RssVoicePreviewButton', 'PodcastVoicePreviewButton')) {
    $voiceEscapedButton = [regex]::Escape($voiceButton)
    Assert-VoiceSourceContract ($voicePreview -match ($voiceEscapedButton + '\.IsEnabled\s*=\s*ReferenceEquals\(previewButton,\s*' + $voiceEscapedButton + '\)')) "The initiating $voiceButton must remain enabled for Stop and preserve keyboard focus."
    Assert-VoiceSourceContract ($voicePreview -notmatch ($voiceEscapedButton + '\.IsEnabled\s*=\s*(?:\w+\.IsEnabled\s*=\s*)*false\s*;')) 'Do not disable both preview buttons while speech is playing.'
}

$voiceTry = [regex]::Match($voicePreview, '\btry\s*\{')
$voiceFinally = [regex]::Match($voicePreview, '\bfinally\s*\{\s*_voicePreview\s*=\s*null\s*;')
Assert-VoiceSourceContract ($voiceTry.Success -and $voiceFinally.Success) 'Finally must first clear the shared preview CTS reference, even after a UI/resource failure.'
Assert-VoiceSourceContract ($voicePreview -match 'using\s+var\s+cancellation\s*=\s*new\s+CancellationTokenSource\(\)' -and $voicePreview -notmatch 'cancellation\.Dispose\(') 'Dispose the local CTS at method scope after finally has cleared the shared reference.'
$voiceFirstMutation = [regex]::Match($voicePreview, '\b(?:StopVoiceButton\.IsEnabled|previewButton\.Content|RssVoicePreviewButton\.IsEnabled|PodcastVoicePreviewButton\.IsEnabled)\s*=')
Assert-VoiceSourceContract ($voiceFirstMutation.Success -and $voiceFirstMutation.Index -gt $voiceTry.Index) 'UI state changes and resource lookups must be protected by try/finally.'
$voiceFirstLookup = [regex]::Match($voicePreview, '\bStrings\.Get\(')
Assert-VoiceSourceContract ($voiceFirstLookup.Success -and $voiceFirstLookup.Index -gt $voiceTry.Index) 'A failed resource lookup must not leave a disposed CTS in the shared field.'
Assert-VoiceSourceContract ($voicePreview -match 'previewButton\.Content\s*=\s*originalContent' -and $voicePreview -match 'RssVoicePreviewButton\.IsEnabled\s*=\s*PodcastVoicePreviewButton\.IsEnabled\s*=\s*true') 'Finally must restore the preview labels and availability.'

Assert-VoiceSourceContract ($voiceSessionQuery -match 'VoiceSessionPolicy\.CanSpeak\(result,\s*state,\s*userInitiated\)') 'Windows availability must use the tested VoiceSessionPolicy, including QUNS_APP and explicit previews.'
Assert-VoiceSourceContract ($voiceSpeak -match 'bool\s+userInitiated\s*=\s*false') 'Background speech must retain the non-user-initiated default.'
$voiceSessionChecks = [regex]::Matches($voiceSpeak, 'CanSpeakNow\(userInitiated\)')
Assert-VoiceSourceContract ($voiceSessionChecks.Count -eq 3 -and $voiceSpeak -notmatch 'CanSpeakNow\(\)') 'Carry the explicit-preview policy through initial, post-synthesis and ongoing session checks.'
Assert-VoiceSourceContract ($voicePageSource -match 'VoicePage_Unloaded\([^)]*\)\s*=>\s*_voicePreview\?\.Cancel\(\)') 'Leaving Settings must cancel the preview without changing saved monitoring preferences.'

Write-Host 'Voice preview source-contract checks passed: cs/en simple resource keys, enabled local Stop action, exception-safe CTS lifetime, explicit-preview session policy.'
Write-Host 'This is a source-wiring check, not runtime keyboard, UI Automation, NVDA, audio output, or background-delivery certification.'
