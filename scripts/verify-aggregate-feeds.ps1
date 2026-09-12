[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
function Require([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw "Aggregate feed source guard: $Message" }
}
foreach ($page in @("RssPage", "PodcastsPage")) {
    $main = Get-Content -LiteralPath (Join-Path $repo "Pages/$page.xaml.cs") -Raw
    $projection = Get-Content -LiteralPath (Join-Path $repo "Pages/$page.FeedParity.cs") -Raw
    $aggregate = Get-Content -LiteralPath (Join-Path $repo "Pages/$page.Aggregate.cs") -Raw
    [xml] $xaml = Get-Content -LiteralPath (Join-Path $repo "Pages/$page.xaml") -Raw
    $namespaces = [Xml.XmlNamespaceManager]::new($xaml.NameTable)
    $namespaces.AddNamespace("x", "http://schemas.microsoft.com/winfx/2006/xaml")
    $subscriptionTemplate = $xaml.SelectSingleNode('//*[@x:Name="SubscriptionList"]/*[local-name()="ListView.ItemTemplate"]', $namespaces)
    Require ($null -ne $subscriptionTemplate) "$page must provide a subscription row template."
    $subscriptionBindings = @($subscriptionTemplate.SelectNodes('.//*[local-name()="TextBlock"]') | ForEach-Object { $_.GetAttribute("Text") })
    Require ($subscriptionBindings.Count -eq 1 -and $subscriptionBindings[0] -eq '{Binding DisplayTitle}') "$page subscription rows must bind DisplayTitle, shared by both real subscriptions and All."
    Require ($projection -match 'AggregateFeeds\.ShouldOffer\(Subscriptions\.Count\)' -and $projection -match 'projection\.Insert\(0, _allFeeds\)') "$page must offer All as the first projected row using the shared threshold."
    Require ($projection -match 'DirectorySearch\.Matches\(FeedFilterBox\.Text, _allFeeds\.DisplayTitle\)') "$page must filter All by its label, never silently change its membership."
    Require ($main -match 'ObservableCollection<SubscriptionView> Subscriptions' -and $projection -match 'ObservableCollection<object> VisibleSubscriptions') "$page must keep transient and persisted rows in separate collections."
    Require ($main -match 'ReferenceEquals\(SubscriptionList.SelectedItem, _allFeeds\)' -and $main -match 'await LoadAllAsync\(\)') "$page must explicitly activate the aggregate."
    Require ($main -match 'RemoveButton.IsEnabled = !value && SubscriptionList.SelectedItem is SubscriptionView') "$page must disable source deletion for All."
    Require ($aggregate -match 'AggregateFeeds.LoadAsync\(Subscriptions.Select\(view => view.Model\).ToArray\(\)' -and $aggregate -notmatch 'VisibleSubscriptions') "$page must aggregate all real subscriptions, not only filtered rows."
    Require ($aggregate -match 'row.Item, source: row.Source' -and $aggregate -match 'unknownDate: Strings.Get\("AggregateDateUnknown"\)') "$page must retain source identity and an explicit unknown-date label."
    Require ($aggregate -match 'RecordManualCheckpointBestEffortAsync\(loaded.Source.Url, loaded.Feed' -and $aggregate -match 'AggregateFeedPresentation.Status\(') "$page must checkpoint real successful sources and report partial failures."
    Require ($aggregate -match 'request.IsCurrent' -and $aggregate -match 'ReferenceEquals\(SubscriptionList.SelectedItem, _allFeeds\)') "$page must reject stale aggregate loads."
    if ($page -eq "PodcastsPage") {
        Require ($aggregate -match 'AggregateFeeds.Sort\(result.ItemsFor\(SubscriptionKind.Podcast\)') "$page must filter mixed feed entries to playable podcast episodes before sorting and display."
    }
    $itemList = if ($page -eq "RssPage") { "ArticleList" } else { "EpisodeList" }
    $itemTemplate = $xaml.SelectSingleNode("//*[@x:Name='$itemList']/*[local-name()='ListView.ItemTemplate']", $namespaces)
    Require ($null -ne $itemTemplate) "$page must provide a content row template."
    $bindings = @($itemTemplate.SelectNodes('.//*[local-name()="TextBlock"]') | ForEach-Object { $_.GetAttribute("Text") })
    $title = [Array]::IndexOf($bindings, '{Binding Title}')
    $source = [Array]::IndexOf($bindings, '{Binding SourceName}')
    $dateBinding = if ($page -eq "RssPage") { '{Binding Published}' } else { '{Binding Details}' }
    $date = [Array]::IndexOf($bindings, $dateBinding)
    Require ($title -ge 0 -and $source -gt $title -and $date -gt $source) "$page visible order must be title, source, date."
}
$keySets = @()
foreach ($locale in @("cs-CZ", "en-US")) {
    [xml] $resources = Get-Content -LiteralPath (Join-Path $repo "Strings/$locale/Resources.resw") -Raw
    $keys = @($resources.root.data | ForEach-Object { $_.name })
    Require (($keys | Select-Object -Unique).Count -eq $keys.Count) "$locale must not have duplicate resource keys."
    foreach ($key in @("AllFeeds", "AggregateDateUnknown", "AggregateLoaded", "AggregateFailed", "AggregateSort_date", "AggregateSort_source", "RssAggregateSort.Header", "PodcastAggregateSort.Header")) {
        Require ($keys -contains $key) "$locale is missing $key."
    }
    $keySets += ,($keys | Sort-Object)
    Write-Host "$locale resource keys: $($keys.Count)"
}
Require (@(Compare-Object $keySets[0] $keySets[1]).Count -eq 0) "Czech and English resource key sets must match."
Write-Host "Aggregate source wiring passed. This does not replace actual keyboard/NVDA/UIA testing."
