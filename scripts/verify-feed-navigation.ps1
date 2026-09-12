[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repositoryDirectory = Split-Path -Parent $PSScriptRoot
$xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml"

function Assert-SourceContract {
    param([bool] $Condition, [string] $Message)

    if (-not $Condition) {
        throw "Feed navigation source contract: $Message"
    }
}

function Get-NamedElement {
    param([xml] $Document, [string] $Name)

    $matches = @($Document.SelectNodes("//*") | Where-Object {
        $_.GetAttribute("Name", $xamlNamespace) -ceq $Name
    })
    Assert-SourceContract ($matches.Count -eq 1) "Expected exactly one x:Name=$Name."
    return $matches[0]
}

function Get-MethodSource {
    param([string] $Source, [string] $Name)

    # This is intentionally a source-wiring guard, not a C# parser or a runtime
    # test. Match the project's method indentation, including expression bodies.
    $escapedName = [regex]::Escape($Name)
    $pattern = "(?ms)^    (?:private|internal|public|protected)\s+(?:(?:static|async|override|sealed)\s+)*(?:[\w<>,.?\[\]]+\s+)?$escapedName\s*\([^)]*\)\s*(?:=>[^;]*;|\{.*?^    \})"
    $matches = [regex]::Matches($Source, $pattern)
    Assert-SourceContract ($matches.Count -eq 1) "Expected one recognizable method $Name. Update this source guard if the method is intentionally refactored."
    return $matches[0].Value
}

$pages = @(
    @{ Name = "RssPage"; ContentGrid = "FeedContentGrid"; ItemList = "ArticleList"; Items = "Articles" },
    @{ Name = "PodcastsPage"; ContentGrid = "PodcastContentGrid"; ItemList = "EpisodeList"; Items = "Episodes" }
)

foreach ($page in $pages) {
    [xml] $document = Get-Content -LiteralPath (Join-Path $repositoryDirectory "Pages/$($page.Name).xaml") -Raw
    $source = Get-Content -LiteralPath (Join-Path $repositoryDirectory "Pages/$($page.Name).xaml.cs") -Raw
    $constructor = Get-MethodSource $source $page.Name
    $paritySource = Get-Content -LiteralPath (Join-Path $repositoryDirectory "Pages/$($page.Name).FeedParity.cs") -Raw
    $subscriptionList = Get-NamedElement $document "SubscriptionList"
    Assert-SourceContract ($subscriptionList.GetAttribute("ItemsSource") -ceq '{x:Bind VisibleSubscriptions}') "$($page.Name) must bind only the filtered projection."
    $save = Get-MethodSource $source "SaveAsync"
    Assert-SourceContract ($save -match 'Subscriptions\.Select\(' -and $save -notmatch 'VisibleSubscriptions') "$($page.Name) must save all subscriptions, including rows hidden by a filter."
    $filter = Get-MethodSource $paritySource "ApplyFeedFilter"
    Assert-SourceContract ($filter -match 'FeedPresentationPolicy\.Filter\(Subscriptions' -and $filter -notmatch '\b(?:Focus|SelectedOrFirst|TryFocusAsync)\(') "$($page.Name) filtering must project full data without moving keyboard focus."
    $order = Get-MethodSource $paritySource "ConfigureFilterOrder"
    Assert-SourceContract ($order -match 'FilterBeforeList' -and $order -match 'Children\.Insert' -and $order -match 'Grid\.SetRow') "$($page.Name) filter preference must update both visual and accessibility/tab order."
    $filterBox = Get-NamedElement $document "FeedFilterBox"
    Assert-SourceContract (-not $filterBox.HasAttribute("KeyDown") -and -not $filterBox.HasAttribute("PreviewKeyDown")) "$($page.Name) filter Backspace must keep ordinary text editing."

    foreach ($listName in @("SubscriptionList", $page.ItemList)) {
        $list = Get-NamedElement $document $listName
        Assert-SourceContract ($list.LocalName -ceq "ListView") "$($page.Name).$listName must remain a native ListView."
        Assert-SourceContract ($list.GetAttribute("IsTabStop") -ieq "True") "$($page.Name).$listName must remain focusable when empty."
        Assert-SourceContract ($list.GetAttribute("IsItemClickEnabled") -ieq "True") "$($page.Name).$listName must expose native item activation."
        Assert-SourceContract ($list.GetAttribute("SelectionMode") -ceq "Single") "$($page.Name).$listName must explicitly retain single selection."
        Assert-SourceContract ($list.GetAttribute("ItemClick") -ceq "${listName}_ItemClick") "$($page.Name).$listName must have one native ItemClick handler."
        Assert-SourceContract (-not $list.HasAttribute("KeyUp")) "$($page.Name).$listName must not activate again on key release."
        Assert-SourceContract ($constructor -match "ListFocus\.Configure\(\s*$listName\s*\)") "$($page.Name).$listName must install the repeated-key guard."
        $backTarget = if ($listName -ceq "SubscriptionList") { "FocusPrimaryNavigation" } else { "BackToSubscriptions" }
        Assert-SourceContract ($constructor -match "ListFocus\.ConfigureBackNavigation\(\s*$listName\s*,\s*$backTarget\s*\)") "$($page.Name).$listName must map Backspace to exactly its parent navigation level."

        if ($listName -cne "SubscriptionList") {
            Assert-SourceContract (-not $list.HasAttribute("KeyDown")) "$($page.Name).$listName must not duplicate native Enter activation."
            Assert-SourceContract (-not $list.HasAttribute("SelectionChanged")) "$($page.Name).$listName selection must not activate content."
        }
    }

    $selection = Get-MethodSource $source "SubscriptionList_SelectionChanged"
    Assert-SourceContract ($selection -match '\bCancelPendingLoad\(') "$($page.Name) selection must cancel superseded requests."
    Assert-SourceContract ($selection -notmatch '\b(?:LoadSelectedAsync|OpenArticleAsync|Play|Focus|SelectedOrFirst|TryFocusAsync)\(') "$($page.Name) selection must not open content or transfer focus."

    $subscriptionKeys = Get-MethodSource $source "SubscriptionList_KeyDown"
    Assert-SourceContract ($subscriptionKeys -notmatch '\bVirtualKey\.(?:Enter|Space)\b|\b(?:LoadSelectedAsync|Play|OpenArticleAsync)\(') "$($page.Name) keyboard selection handler must not duplicate item activation."

    $activation = Get-MethodSource $source "SubscriptionList_ItemClick"
    Assert-SourceContract ($activation -match '\be\.ClickedItem\b') "$($page.Name) must use the invoked item, not an earlier selection."
    $selectionPosition = $activation.IndexOf("SubscriptionList.SelectedItem =", [StringComparison]::Ordinal)
    $loadPosition = $activation.IndexOf("LoadSelectedAsync(", [StringComparison]::Ordinal)
    Assert-SourceContract ($selectionPosition -ge 0 -and $loadPosition -gt $selectionPosition) "$($page.Name) must select the clicked item before explicitly loading it."

    $backButton = Get-MethodSource $source "BackButton_Click"
    Assert-SourceContract ($backButton -match '=>\s*BackToSubscriptions\(\s*\)\s*;') "$($page.Name) visible Back and list Backspace must share one implementation."
    $back = Get-MethodSource $source "BackToSubscriptions"
    Assert-SourceContract ($back -match '\bCancelPendingLoad\(') "$($page.Name) Back must cancel pending feed content before returning."
    Assert-SourceContract ($back -match "$($page.Items)\.Clear\(\s*\)") "$($page.Name) Back must clear the opened feed's content."
    Assert-SourceContract ($back -notmatch 'SubscriptionList\.SelectedItem\s*=\s*null|SubscriptionList\.SelectedIndex\s*=\s*-1') "$($page.Name) Back must preserve the user's place."
    Assert-SourceContract ($back -match 'ListFocus\.SelectedOrFirst\(\s*SubscriptionList\s*\)') "$($page.Name) Back must restore focus to a channel row."
    $primaryBack = Get-MethodSource $source "FocusPrimaryNavigation"
    Assert-SourceContract ($primaryBack -match '\bCancelPendingLoad\(') "$($page.Name) leaving the channel list must cancel pending content that could steal focus."
    Assert-SourceContract ($primaryBack -match '\.FocusPrimaryNavigation\(\s*\)') "$($page.Name) channel-list Backspace must focus the window's primary navigation."
    Assert-SourceContract ($primaryBack -notmatch '\b(?:Navigate|LoadSelectedAsync|Play|OpenArticleAsync)\(') "$($page.Name) returning to primary navigation must not activate content."
    if ($page.Name -ceq "PodcastsPage") {
        Assert-SourceContract ($back -match '\bStopPlayback\(') "Podcast Backspace must stop playback through the same path as visible Back."
        Assert-SourceContract ($primaryBack -match '_pendingNotificationTarget\s*=\s*null\s*;') "Returning from podcasts to primary navigation must cancel deferred notification activation."
    }

    $loaded = Get-MethodSource $source "Page_Loaded"
    Assert-SourceContract ($loaded -match '_subscriptionsLoadTask\s*=\s*LoadSubscriptionsAsync\(') "$($page.Name) must expose its actual asynchronous subscription load to initial focus."
    $initialFocus = Get-MethodSource $source "FocusInitialControlAsync"
    Assert-SourceContract ($initialFocus -match 'var\s+loading\s*=\s*_subscriptionsLoadTask\s*;') "$($page.Name) initial focus must capture the current load operation."
    $awaitPosition = $initialFocus.IndexOf("await loading;", [StringComparison]::Ordinal)
    $focusPosition = $initialFocus.IndexOf("ListFocus.SelectedOrFirst(", [StringComparison]::Ordinal)
    Assert-SourceContract ($awaitPosition -ge 0 -and $focusPosition -gt $awaitPosition) "$($page.Name) initial row focus must wait for subscriptions, not only Page.Loaded."
    $afterLoad = $initialFocus.Substring($awaitPosition)
    Assert-SourceContract ($afterLoad -match '\bIsLoaded\b' -and $afterLoad -match 'ReferenceEquals\(\s*loading\s*,\s*_subscriptionsLoadTask\s*\)') "$($page.Name) must reject initial focus after the page or load operation changes."
    Assert-SourceContract ($afterLoad -match 'ReferenceEquals\(\s*previousFocus\s*,\s*FocusManager\.GetFocusedElement\(\s*XamlRoot\s*\)\s*\)') "$($page.Name) delayed initial focus must not overtake the user's changed focus."
    Assert-SourceContract ($initialFocus -notmatch '\bTask\.Delay\(') "$($page.Name) must coordinate initial focus with readiness, not an arbitrary delay."

    $content = Get-NamedElement $document $page.ContentGrid
    $addButton = Get-NamedElement $document "AddButton"
    $toolbar = $addButton.ParentNode.ParentNode
    Assert-SourceContract ($toolbar.LocalName -ceq "ScrollViewer") "$($page.Name) expected the accessible, horizontally scrollable toolbar."
    Assert-SourceContract ([object]::ReferenceEquals($content.ParentNode, $toolbar.ParentNode)) "$($page.Name) content and toolbar must share the page layout."
    Assert-SourceContract ($content.GetAttribute("Grid.Row") -ceq "1" -and $toolbar.GetAttribute("Grid.Row") -ceq "2") "$($page.Name) lists must be visually before the toolbar."
    $children = @($content.ParentNode.ChildNodes)
    Assert-SourceContract ([Array]::IndexOf($children, $content) -lt [Array]::IndexOf($children, $toolbar)) "$($page.Name) lists must also precede buttons in XAML reading/tab order."

    Write-Host "Verified $($page.Name) source wiring: explicit activation, level-by-level Backspace, preserved Back selection, lists before buttons, load-aware initial focus."
}

$focusSource = Get-Content -LiteralPath (Join-Path $repositoryDirectory "Services/ListFocus.cs") -Raw
Assert-SourceContract ($focusSource -match 'PreviewKeyDown\s*\+=') "ListFocus must guard keys in the preview phase, before native item activation."
Assert-SourceContract ($focusSource -match '\bKeyStatus\.WasKeyDown\b') "ListFocus must distinguish a held-key repeat from a fresh press."
Assert-SourceContract ($focusSource -match '\bVirtualKey\.Enter\b' -and $focusSource -match '\bVirtualKey\.Space\b') "ListFocus must guard both native activation keys."
Assert-SourceContract ($focusSource -match '\bHandled\s*=\s*true') "ListFocus must suppress repeated activation, not merely observe it."

$configureBack = Get-MethodSource $focusSource "ConfigureBackNavigation"
Assert-SourceContract ($configureBack -match 'list\.PreviewKeyDown\s*\+=') "Backspace must be handled on the configured list, before focus moves."
Assert-SourceContract ($configureBack -match 'e\.Handled\s*\|\|\s*e\.Key\s*!=\s*VirtualKey\.Back') "List Back must ignore already-handled and non-Backspace keys."
Assert-SourceContract ($configureBack -match 'HasKeyboardModifiers\(\s*\)' -and $configureBack -match '!IsNonEditingListFocus\(\s*list\s*\)') "List Back must exclude modifier chords and editing focus."
$consumePosition = $configureBack.IndexOf("e.Handled = true", [StringComparison]::Ordinal)
$callbackPosition = $configureBack.IndexOf("goBack()", [StringComparison]::Ordinal)
Assert-SourceContract ($consumePosition -ge 0 -and $callbackPosition -gt $consumePosition) "Backspace must be consumed before the callback changes focus."
Assert-SourceContract ($configureBack -match 'if\s*\(\s*!e\.KeyStatus\.WasKeyDown\s*\)\s*\{\s*goBack\(\s*\)\s*;\s*\}') "Holding Backspace must consume repeats without calling Back a second time."
$modifiers = Get-MethodSource $focusSource "HasKeyboardModifiers"
foreach ($key in @("Control", "Menu", "Shift", "LeftWindows", "RightWindows")) {
    Assert-SourceContract ($modifiers -match "IsKeyDown\(\s*VirtualKey\.$key\s*\)") "Backspace must leave $key modifier chords to their owner."
}
$keyState = Get-MethodSource $focusSource "IsKeyDown"
Assert-SourceContract ($keyState -match 'InputKeyboardSource\.GetKeyStateForCurrentThread\(\s*key\s*\)' -and $keyState -match 'CoreVirtualKeyStates\.Down') "Modifier filtering must inspect the current key-down state."
$listFocusCheck = Get-MethodSource $focusSource "IsNonEditingListFocus"
Assert-SourceContract ($listFocusCheck -match 'FocusManager\.GetFocusedElement\(\s*list\.XamlRoot\s*\)' -and $listFocusCheck -match 'VisualTreeHelper\.GetParent\(\s*element\s*\)') "Backspace must verify focused-element ancestry, not assume every routed event came from a list row."
foreach ($editor in @("TextBox", "PasswordBox", "RichEditBox", "AutoSuggestBox")) {
    Assert-SourceContract ($listFocusCheck -match "\b$editor\b") "List Back must preserve editing in $editor descendants."
}
Assert-SourceContract ($listFocusCheck -match 'ReferenceEquals\(\s*element\s*,\s*list\s*\)') "List Back must require focus inside this exact list."

$configure = Get-MethodSource $focusSource "Configure"
Assert-SourceContract ($configure -match 'ContainerContentChanging\s*\+=\s*NameItemContainer\s*;') "Every configured feed list must name new and recycled row containers."
$nameContainer = Get-MethodSource $focusSource "NameItemContainer"
Assert-SourceContract ($nameContainer -match '\bInRecycleQueue\b' -and $nameContainer -match '\bClearValue\(\s*AutomationProperties\.NameProperty\s*\)') "Recycling must clear the previous row's accessible name."
Assert-SourceContract ($nameContainer -match 'SetItemName\(\s*args\.ItemContainer\s*,\s*args\.Item\s*\)') "New containers must get the current data item's accessible name."
$setName = Get-MethodSource $focusSource "SetItemName"
Assert-SourceContract ($setName -match '\bIAccessibleListItem\b' -and $setName -match 'AutomationProperties\.SetName\(\s*row\s*,\s*accessible\.AccessibleName\s*\)') "A row name must come from its explicit presentation contract, not a runtime type name."
$focusRow = Get-MethodSource $focusSource "SelectedOrFirst"
$namePosition = $focusRow.IndexOf("SetItemName(row, selected)", [StringComparison]::Ordinal)
$selectPosition = $focusRow.IndexOf("list.SelectedItem = selected", [StringComparison]::Ordinal)
$rowFocusPosition = $focusRow.IndexOf("row.Focus(", [StringComparison]::Ordinal)
Assert-SourceContract ($namePosition -ge 0 -and $selectPosition -gt $namePosition -and $rowFocusPosition -gt $namePosition) "A row must receive its accessible name before selection or focus emits UIA events."

[xml] $windowDocument = Get-Content -LiteralPath (Join-Path $repositoryDirectory "MainWindow.xaml") -Raw
$navigation = Get-NamedElement $windowDocument "NavView"
Assert-SourceContract ($navigation.GetAttribute("ItemInvoked") -ceq "NavView_ItemInvoked") "NavigationView must navigate on explicit item invocation."
Assert-SourceContract (-not $navigation.HasAttribute("SelectionChanged")) "NavigationView selection synchronization must not navigate again."

$windowSource = Get-Content -LiteralPath (Join-Path $repositoryDirectory "MainWindow.xaml.cs") -Raw
$primaryFocus = Get-MethodSource $windowSource "FocusPrimaryNavigation"
Assert-SourceContract ($primaryFocus -match '\+\+_focusRequestId\s*;|_focusRequestId\+\+\s*;') "Returning to primary navigation must invalidate already queued page-focus work."
Assert-SourceContract ($primaryFocus -match '_focusPageAfterNavigation\s*=\s*false\s*;') "Returning to primary navigation must clear pending page-focus intent."
Assert-SourceContract ($primaryFocus -match 'NavView\.IsPaneOpen\s*=\s*true\s*;') "Primary navigation must be opened so it is reachable in narrow windows."
Assert-SourceContract ($primaryFocus -match 'NavView\.SelectedItem' -and $primaryFocus -match '\.Focus\(\s*FocusState\.Keyboard\s*\)') "Primary-navigation return must focus the selected navigation item."
Assert-SourceContract ($primaryFocus -notmatch '\b(?:Navigate|NavigatePrimary|GoBack|QueueFocusCurrentPage)\(') "Primary-navigation return must only move focus, without navigation or queued page refocus."
Assert-SourceContract ($windowSource -notmatch '\bVirtualKey\.Back\b') "Backspace must remain list-scoped, not a window-wide shortcut that steals editing keys."

Write-Host "Feed navigation source-contract checks passed. This does not certify keyboard, NVDA, Narrator, or UI Automation behavior; run docs/FEED_NAVIGATION_VERIFICATION.md on the built app."
