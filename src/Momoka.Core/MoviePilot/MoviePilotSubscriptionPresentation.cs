namespace Momoka.MoviePilot;

/// <summary>封面上的更新时间和内嵌头像；空数据不伪造下载事实。</summary>
public static class MoviePilotSubscriptionPresentation
{
    /// <summary>订阅卡和侧栏预览共用海报地址，只认绝对的 http(s) 地址，其余按缺图处理。</summary>
    public static string? PosterUrl(MoviePilotSubscription subscription) =>
        Uri.TryCreate(subscription.Media.PosterUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"
            ? url.AbsoluteUri
            : null;

    public static string Updated(string value, DateTimeOffset now) => Updated(value, now, null);

    public static string Updated(string value, DateTimeOffset now, Func<string, string>? translate)
    {
        if (string.IsNullOrWhiteSpace(value) || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out var time)) return "";
        var span = now - time;
        var seconds = Math.Round(Math.Abs(span.TotalSeconds), MidpointRounding.AwayFromZero);
        var minutes = Math.Round(Math.Abs(span.TotalMinutes), MidpointRounding.AwayFromZero);
        var hours = Math.Round(Math.Abs(span.TotalHours), MidpointRounding.AwayFromZero);
        var days = Math.Round(Math.Abs(span.TotalDays), MidpointRounding.AwayFromZero);
        // 与网页 dayjs 的秒、分、时、日阈值一致；长期订阅继续按天显示，便于比较下载间隔。
        var future = span < TimeSpan.Zero;
        string Text(string key) => translate?.Invoke(key) ?? key;
        string Format(string key, double count) => string.Format(CultureInfo.CurrentCulture, Text(key), count);
        if (seconds <= 44) return Text(future ? "几秒内" : "几秒前");
        if (minutes <= 44) return Format(future ? "{0}分钟内" : "{0}分钟前", seconds <= 89 ? 1 : minutes);
        if (hours <= 21) return Format(future ? "{0}小时内" : "{0}小时前", minutes <= 89 ? 1 : hours);
        return Format(future ? "{0}天内" : "{0}天前", hours <= 35 ? 1 : days);
    }

    public static byte[] AvatarBytes(string value)
    {
        // MoviePilot 上传接口保存 data:image/ico;base64；内容类型也可能是 png/jpeg。
        if (!value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) || value.Length > 3_000_000) return [];
        var separator = value.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase);
        if (separator < 0) return [];
        try { return Convert.FromBase64String(value[(separator + 8)..]); }
        catch (FormatException) { return []; }
    }
}
