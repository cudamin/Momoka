namespace Momoka.Shell.Presentation;

// RadioButton 的互斥选择与交互由两个状态组驱动。ToggleButton 模板只有一个 CommonStates 组。
internal static class RadioChoiceState
{
    internal static string Resolve(bool selected, bool enabled, bool pressed, bool pointerOver)
    {
        if (!enabled) return selected ? "CheckedDisabled" : "Disabled";
        if (pressed) return selected ? "CheckedPressed" : "Pressed";
        if (pointerOver) return selected ? "CheckedPointerOver" : "PointerOver";
        return selected ? "Checked" : "Normal";
    }
}
