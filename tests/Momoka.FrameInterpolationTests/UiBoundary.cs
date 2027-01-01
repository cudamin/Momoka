using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Configuration;

// Only the absent UI/persistence/parent-owner boundaries are substitutes. Choice/number selection,
// after callbacks, stable section merging and the new card execute current production source.
namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }

    public readonly struct GridLength(double pixels)
    {
        public double Value { get; } = pixels;
    }

    /// <summary>
    /// 生产 <see cref="Momoka.Shell.ViewModels.SettingRow.DividerThickness"/> 的返回类型，也是行模板
    /// <c>BorderThickness</c> 绑定的那个值。真类型在 WinUI 里，这个项目不引 Windows App SDK，只能替身；
    /// 值语义照着来（struct、四个只读边、两个构造、按四边相等），否则抽取出来的生产判断在这边量不到同一件事。
    /// 2026-10-27 精简模式行间画线之前，这个边界只需要 <see cref="Visibility"/>。
    /// </summary>
    public readonly struct Thickness : IEquatable<Thickness>
    {
        public Thickness(double uniformLength)
            : this(uniformLength, uniformLength, uniformLength, uniformLength)
        {
        }

        public Thickness(double left, double top, double right, double bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public double Left { get; }

        public double Top { get; }

        public double Right { get; }

        public double Bottom { get; }

        public bool Equals(Thickness other) =>
            Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;

        public override bool Equals(object? obj) => obj is Thickness other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Left, Top, Right, Bottom);

        public static bool operator ==(Thickness left, Thickness right) => left.Equals(right);

        public static bool operator !=(Thickness left, Thickness right) => !left.Equals(right);

        public override string ToString() => $"{Left},{Top},{Right},{Bottom}";
    }
}

namespace Microsoft.UI.Xaml.Media
{
    // Brush allocation is the platform boundary; the choice and its lazy ownership are production code.
    public sealed class SolidColorBrush(Momoka.Theming.ThemeColor color)
    {
        public Momoka.Theming.ThemeColor Color { get; } = color;
    }
}

namespace Momoka.Shell
{
    internal static class ThemeHost
    {
        internal static Momoka.Theming.ThemeColor ToColor(Momoka.Theming.ThemeColor color) => color;
    }
}

namespace Momoka.Shell.ViewModels
{
    public sealed partial class SettingsViewModel
    {
        private const string VideoCategory = "视频输出";
        private const string NextPlayback = "自动保存，下次播放生效。";
        internal AppSettings Settings { get; } = new();
        internal ObservableCollection<SettingSection> Sections { get; } = [];
        internal int SaveCount { get; private set; }
        internal int BackendRefreshCount { get; private set; }
        private void Save() => SaveCount++;
        private void RefreshVideoBackend()
        {
            BackendRefreshCount++;
            if (BackendRefreshCount > 50) throw new InvalidOperationException("刷新发生递归");
            // Simulate the exact parent contract: backend refresh calls our row-only refresh.
            RefreshFrameInterpolationRows();
        }
        internal SettingSection BuildCard()
        {
            var card = FrameInterpolationCard();
            Sections.Add(card);
            return card;
        }
        internal void RefreshCard() => RefreshFrameInterpolationRows();
    }
}
