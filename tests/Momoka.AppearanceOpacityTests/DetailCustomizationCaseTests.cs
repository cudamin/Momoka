using Momoka.Emby;
using Momoka.Shell;
using Momoka.Theming;

internal static class DetailCustomizationCaseTests
{
    internal static void Run(Action<string, Action> check)
    {
        check("详情旧染色设置不能换图、多发请求或挪动头部", () =>
        {
            var image = new object();
            if (!DetailCustomizationProbeCases.SamePicture(image, image, 3, 3, 426, 426.25))
                throw new InvalidOperationException("同图同请求数的有效读数被拒绝");
            foreach (var accepted in new[]
            {
                DetailCustomizationProbeCases.SamePicture(null, null, 3, 3, 426, 426),
                DetailCustomizationProbeCases.SamePicture(image, new object(), 3, 3, 426, 426),
                DetailCustomizationProbeCases.SamePicture(image, image, 3, 4, 426, 426),
                DetailCustomizationProbeCases.SamePicture(image, image, 0, 0, 426, 426),
                DetailCustomizationProbeCases.SamePicture(image, image, 3, 3, 426, 426.5),
                DetailCustomizationProbeCases.SamePicture(image, image, 3, 3, double.NaN, 426)
            })
                if (accepted) throw new InvalidOperationException("错图、请求变化或失效高度没有被拦截");
        });
        check("详情自定义分区完整保留三类型并仅电影执行公共尾部", () =>
        {
            var expected = new[] { EmbyItemType.Series, EmbyItemType.Episode, EmbyItemType.Movie };
            if (!DetailCustomizationProbeCases.Types.SequenceEqual(expected)) throw new InvalidOperationException("类型集合丢失或重排");
            var items = expected.Select(type => new EmbyItem { Type = type }).ToArray();
            foreach (var type in expected)
            {
                var selected = DetailCustomizationProbeCases.Select(items, type).ToArray();
                if (selected.Length != 1 || selected[0].Type != type) throw new InvalidOperationException("跨类型检查或漏类型");
                if (DetailCustomizationProbeCases.IncludesShared(type) != (type == EmbyItemType.Movie)) throw new InvalidOperationException("公共尾部不只运行一次");
            }
        });
        check("详情自定义分区拒绝未知空类型及缺失样本", () =>
        {
            foreach (var type in new[] { null!, "", "unknown", EmbyItemType.Season })
                Reject(() => DetailCustomizationProbeCases.Select([], type));
            Reject(() => DetailCustomizationProbeCases.Select([], EmbyItemType.Movie));
            Reject(() => DetailCustomizationProbeCases.Select(
                [new EmbyItem { Type = EmbyItemType.Movie }, new EmbyItem { Type = EmbyItemType.Movie }], EmbyItemType.Movie));
        });
        check("详情自定义按实测页宽区分单集紧凑布局与电影、剧、季的常驻双栏，拒绝相反的卡面状态", () =>
        {
            foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Episode })
                foreach (var width in new[] { 760d, 819d, 819.2d, 820d, 921.5d, 1100d })
                    foreach (var compact in new[] { true, false })
                        foreach (var card in new[] { true, false })
                        {
                            var narrowEpisode = type == EmbyItemType.Episode && width is 760d or 819d;
                            var accepted = DetailCustomizationProbeCases.MatchesStoreLayout(type, width, compact, card);
                            if (accepted != (compact == narrowEpisode && card != narrowEpisode))
                                throw new InvalidOperationException($"{type}/{width} 紧凑 {compact} 与卡面布局 {card} 的判断错误");
                        }
            foreach (var width in new[] { 0d, -1d, double.NaN, double.PositiveInfinity })
                if (DetailCustomizationProbeCases.MatchesStoreLayout(EmbyItemType.Movie, width, false, true))
                    throw new InvalidOperationException("缺失实测宽度却被接受");
            if (DetailCustomizationProbeCases.MatchesStoreLayout(EmbyItemType.Video, 1100, false, true))
                throw new InvalidOperationException("普通视频被当成四类商店详情");
        });
        check("阅读前景就绪需要队列排空、实际颜色及至少一个可见读数", () =>
        {
            if (!DetailCustomizationProbeCases.Ready(false, true, true, [true, true])) throw new InvalidOperationException("真实就绪被拒绝");
            foreach (var state in new[]
            {
                DetailCustomizationProbeCases.Ready(true, true, true, [true]),
                DetailCustomizationProbeCases.Ready(false, false, true, [true]),
                DetailCustomizationProbeCases.Ready(false, true, false, [true]),
                DetailCustomizationProbeCases.Ready(false, true, true, [false]),
                DetailCustomizationProbeCases.Ready(false, true, true, [])
            })
                if (state) throw new InvalidOperationException("旧队列、旧图、空控件或错色被当作就绪");
        });
        check("详情自定义按实际系统深浅校色，普通浅色区分题材与正文，高对比度交回平台", () =>
        {
            var light = UiThemes.System(false);
            var dark = UiThemes.System(true);
            foreach (var field in new[] { "ScoreText", "CriticScoreText", "HeroFacts", "Overview", "DetailVideoText", "GenreLine" })
            {
                var expected = field == "GenreLine" ? ThemeColor.Parse("#34373B") : ThemeColor.Parse("#15181D");
                if (DetailCustomizationProbeCases.LightReading(light, false, field) != expected
                    || DetailCustomizationProbeCases.LightReading(dark, false, field) is not null
                    || DetailCustomizationProbeCases.LightReading(light, true, field) is not null
                    || DetailCustomizationProbeCases.LightReading(dark, true, field) is not null)
                    throw new InvalidOperationException($"{field} 阅读色角色错误，或覆盖了平台高对比度");
            }
        });
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("缺失/未知类型被当成成功");
    }
}
