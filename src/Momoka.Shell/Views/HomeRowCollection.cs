using System.Collections.ObjectModel;

namespace Momoka.Shell.Views;

// ShelfRepeater 对混合模板的 Move 不会重绑原索引。仅在这里拆成它能处理的一对通知，
// 保留货架对象和其他行的容器，避免设置换序后媒体库仍出现在订阅位置。
internal sealed class HomeRowCollection : ObservableCollection<object>
{
    protected override void MoveItem(int oldIndex, int newIndex)
    {
        if ((uint)oldIndex >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(oldIndex));
        if ((uint)newIndex >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(newIndex));
        if (oldIndex == newIndex) return;
        var row = this[oldIndex];
        RemoveAt(oldIndex);
        Insert(newIndex, row);
    }
}
