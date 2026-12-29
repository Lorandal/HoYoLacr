using System.Globalization;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class PublicContent
{
    // Some official titles contain only a name. Require a labelled interval
    // in those notices, so dates in an FAQ or maintenance notice do not qualify.
    private static bool HasEventWindow(string title, string article)
    {
        if (Participates.IsMatch(title)) return true;
        foreach (Match label in Regex.Matches(article, @"(?:活动|参与|投稿|征集)时间[〓】\s：:]*", RegexOptions.None, Rx))
        {
            int at = label.Index + label.Length;
            var interval = Times.Match(article, at, Math.Min(128, article.Length - at));
            if (interval.Success && interval.Index == at) return true;
        }
        return false;
    }

    private const string ActivityPrefix = @"\A【(?:有奖活动|官方活动|活动|征集)】";

    private static string ActivityKey(EventInfo item)
    {
        string key = Regex.Replace(item.title, ActivityPrefix, "", RegexOptions.None, Rx);
        key = Regex.Replace(key, @"[！!~～\s·丨｜|\-]", "", RegexOptions.None, Rx);
        key = Regex.Replace(key, @"(?:现已|正式|已)开启\z", "", RegexOptions.None, Rx);
        // The announcement and the forum sometimes list the prizes in reverse order.
        int prizes = key.LastIndexOf('赢') + 1;
        if (prizes > 1 && key.AsSpan(prizes).Contains('、'))
            key = key[..prizes] + string.Join('、', key[prizes..].Split('、').Order(StringComparer.Ordinal));
        return key.Length == 0 ? item.title : key;
    }

    private static bool SameDay(EventInfo a, EventInfo b) =>
        a.start.Length >= 10 && b.start.Length >= 10 && a.start.AsSpan(0, 10).SequenceEqual(b.start.AsSpan(0, 10));

    private static bool Overlaps(EventInfo a, EventInfo b) =>
        string.CompareOrdinal(a.start, b.end) < 0 && string.CompareOrdinal(b.start, a.end) < 0;

    private static bool RelatedNotice(EventInfo a, EventInfo b)
    {
        // A labelled cross-post can be published a few days after submissions open.
        // This fallback is only used for a single pair, never a recurring series.
        return a.category == b.category && a.category.Contains("征集", StringComparison.Ordinal) &&
            (Regex.IsMatch(a.title, ActivityPrefix, RegexOptions.None, Rx) ||
             Regex.IsMatch(b.title, ActivityPrefix, RegexOptions.None, Rx)) &&
            DateTimeOffset.TryParse(a.start, CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) &&
            DateTimeOffset.TryParse(b.start, CultureInfo.InvariantCulture, DateTimeStyles.None, out var second) &&
            Math.Abs((first - second).TotalDays) <= 4;
    }

    private static EventInfo WithParticipationWindow(EventInfo notice, EventInfo post)
    {
        // The forum may keep the post active until judging or prize distribution.
        // Prefer an explicit submission window and keep the official forum link.
        bool explicitWindow = Regex.IsMatch(notice.text, @"投稿(?:期|时间|征集阶段)|征集(?:期|时间|阶段)|参与时间|活动时间",
            RegexOptions.None, Rx);
        var merged = post with { image = post.image ?? notice.image, link = post.link ?? notice.link };
        if (!explicitWindow) return merged;
        string start = notice.start;
        // Fill a date-only start, but do not mistake an explicit 00:00 for a missing time.
        var interval = Times.Match(notice.text);
        if (interval.Success && !interval.Groups["begin"].Value.Contains(':') && SameDay(notice, post) &&
            start.EndsWith("T00:00:00+08:00", StringComparison.Ordinal) && notice.startNote == null &&
            string.CompareOrdinal(post.start, notice.end) < 0) start = post.start;
        return merged with
        {
            start = start, end = notice.end, startNote = notice.startNote, text = notice.text
        };
    }

    internal static List<EventInfo> MergeEvents(IEnumerable<EventInfo> game, IEnumerable<EventInfo> community, DateTime now)
    {
        var notices = game.DistinctBy(e => (e.title, e.start, e.end, e.outside)).ToList();
        var posts = community.DistinctBy(e => (e.title, e.start, e.end, e.outside)).ToList();
        var byTitle = notices.Where(e => e.outside).ToLookup(ActivityKey);
        var taken = new HashSet<EventInfo>();
        List<EventInfo> result = [];
        foreach (var group in posts.GroupBy(ActivityKey))
        {
            var sameTitle = byTitle[group.Key].ToList();
            foreach (var post in group)
            {
                var candidates = sameTitle.Where(n => Overlaps(n, post) && SameDay(n, post)).ToList();
                EventInfo? match = null;
                if (candidates.Count == 1 && group.Count(p => SameDay(p, post)) == 1)
                    match = candidates[0];
                else if (candidates.Count == 0 && group.Count() == 1 && sameTitle.Count == 1 &&
                         Overlaps(sameTitle[0], post) && RelatedNotice(sameTitle[0], post))
                    match = sameTitle[0];
                result.Add(match != null && taken.Add(match) ? WithParticipationWindow(match, post) : post);
            }
        }
        string stamp = Stamp(now);
        return result.Concat(notices.Where(n => !taken.Contains(n)))
            .OrderBy(e => string.CompareOrdinal(e.end, stamp) <= 0 ? 2 : string.CompareOrdinal(e.start, stamp) > 0 ? 1 : 0)
            .ThenBy(e => e.outside).ThenBy(e => e.end, StringComparer.Ordinal).ToList();
    }
}
