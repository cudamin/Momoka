// 生产分部 `PlayerViewModel.InputRecovery.cs` 带有 `[RelayCommand]`；这个夹具不引用 MVVM 源生成器，
// 只给特性类型一个同名空定义，让同一份源码在本工程直接编译。
namespace CommunityToolkit.Mvvm.Input
{
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class RelayCommandAttribute : Attribute
    {
    }
}
