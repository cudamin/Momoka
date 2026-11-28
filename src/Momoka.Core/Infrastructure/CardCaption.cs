namespace Momoka.Infrastructure;

/// <summary>
/// 封面底下说明文字的对齐（设置 → 界面 → 「封面文字对齐」，2026-11-28 用户令「在设置中新增居中还是向左
/// 对齐的选项」）。
/// <para>
/// 存 id 而不是布尔：认不出来的值一律回向左对齐，和装机默认一致，也就没有「缺键旧文件读成什么」要另外解释。
/// 这里是纯 Core 的那一半 —— 取值归一与「现在是哪一档」由它回答；真正画到 TextBlock 上的那一半在
/// <c>CardItem.TitleAlignment</c>，卡片自己订阅 <see cref="Changed"/> 当场换排法。
/// </para>
public static class CardCaption
{
    /// <summary>居中：设置里「居中」那一个选项；2026-11-28 晚些时候按用户令不再作默认。</summary>
    public const string Center = "center";

    /// <summary>向左对齐：装机默认，也是 2026-11-28 之前所有封面卡的排法。</summary>
    public const string Left = "left";

    /// <summary>认不出来的写法（手改过的设置文件、还没写完整的值）都拨回这一档。</summary>
    public const string Default = Left;

    /// <summary>设置页改了、恢复默认或恢复配置之后喊一声：屏幕上那些卡片各自换排法。</summary>
    public static event Action? Changed;

    /// <summary>现在是不是向左对齐。默认 true，也就是装机默认那一档。</summary>
    public static bool LeftAligned { get; private set; } = true;

    public static string Normalize(string? value) =>
        string.Equals(value, Left, StringComparison.OrdinalIgnoreCase) ? Left
        : string.Equals(value, Center, StringComparison.OrdinalIgnoreCase) ? Center
        : Default;

    public static void Apply(string? value)
    {
        var left = Normalize(value) == Left;
        if (left == LeftAligned) return;
        LeftAligned = left;
        Changed?.Invoke();
    }
}
