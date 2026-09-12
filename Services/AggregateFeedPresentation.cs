using ARSS.Core.Feeds;

namespace ARSS.Services;

internal static class AggregateFeedPresentation
{
    internal static string Status(AggregateFeedResult result, int count)
    {
        var status = Strings.Format("AggregateLoaded", count, result.Loaded.Count, result.Loaded.Count + result.Failed.Count);
        if (result.Failed.Count == 0) return status;
        var failed = string.Join(", ", result.Failed.Take(5).Select(AggregateFeeds.SourceTitle));
        if (result.Failed.Count > 5) failed += "…";
        return status + " " + Strings.Format("AggregateFailed", result.Failed.Count, failed);
    }
}
