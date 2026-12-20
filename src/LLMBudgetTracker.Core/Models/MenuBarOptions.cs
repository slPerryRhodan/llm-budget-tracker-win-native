using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.Core.Models;

public enum MenuBarDisplayMode
{
    Dollar,
    Percentage
}

public enum MenuBarIconStyle
{
    Bar,
    Ring,
    Dot,
    TextOnly,
    Line,
    ColoredText
}

public enum MenuBarLinePosition
{
    Below,
    Above
}

public static class MenuBarDisplayModeExtensions
{
    public static string ToStorageValue(this MenuBarDisplayMode mode) => mode switch
    {
        MenuBarDisplayMode.Dollar => "dollar",
        MenuBarDisplayMode.Percentage => "percentage",
        _ => "dollar"
    };

    public static string Label(this MenuBarDisplayMode mode) => mode switch
    {
        MenuBarDisplayMode.Dollar => "Amount",
        MenuBarDisplayMode.Percentage => "Percent",
        _ => "Amount"
    };

    public static MenuBarDisplayMode ParseDisplayMode(string? storedValue) => storedValue switch
    {
        "percentage" => MenuBarDisplayMode.Percentage,
        "dollar" => MenuBarDisplayMode.Dollar,
        _ => MenuBarDisplayMode.Dollar
    };
}

public static class MenuBarIconStyleExtensions
{
    public static string ToStorageValue(this MenuBarIconStyle style) => style switch
    {
        MenuBarIconStyle.Bar => "bar",
        MenuBarIconStyle.Ring => "ring",
        MenuBarIconStyle.Dot => "dot",
        MenuBarIconStyle.TextOnly => "textOnly",
        MenuBarIconStyle.Line => "line",
        MenuBarIconStyle.ColoredText => "coloredText",
        _ => "bar"
    };

    public static string Label(this MenuBarIconStyle style) => style switch
    {
        MenuBarIconStyle.Bar => "Bar",
        MenuBarIconStyle.Ring => "Ring",
        MenuBarIconStyle.Dot => "Dot",
        MenuBarIconStyle.TextOnly => "Text only",
        MenuBarIconStyle.Line => "Line",
        MenuBarIconStyle.ColoredText => "Colored text",
        _ => "Bar"
    };

    public static MenuBarIconStyle ParseIconStyle(string? storedValue) => storedValue switch
    {
        "bar" => MenuBarIconStyle.Bar,
        "ring" => MenuBarIconStyle.Ring,
        "dot" => MenuBarIconStyle.Dot,
        "textOnly" => MenuBarIconStyle.TextOnly,
        "line" => MenuBarIconStyle.Line,
        "coloredText" => MenuBarIconStyle.ColoredText,
        _ => MenuBarIconStyle.Bar
    };

    public static MenuBarIconStyle Load(ISettingsStore store) =>
        ParseIconStyle(store.GetString(StorageKeys.App.IconStyle));

    public static void Save(this MenuBarIconStyle style, ISettingsStore store) =>
        store.SetString(StorageKeys.App.IconStyle, style.ToStorageValue());
}

public static class MenuBarLinePositionExtensions
{
    public static string ToStorageValue(this MenuBarLinePosition position) => position switch
    {
        MenuBarLinePosition.Below => "below",
        MenuBarLinePosition.Above => "above",
        _ => "below"
    };

    public static string Label(this MenuBarLinePosition position) => position switch
    {
        MenuBarLinePosition.Below => "Below",
        MenuBarLinePosition.Above => "Above",
        _ => "Below"
    };

    public static MenuBarLinePosition ParseLinePosition(string? storedValue) => storedValue switch
    {
        "above" => MenuBarLinePosition.Above,
        "below" => MenuBarLinePosition.Below,
        _ => MenuBarLinePosition.Below
    };

    public static MenuBarLinePosition Load(ISettingsStore store) =>
        ParseLinePosition(store.GetString(StorageKeys.App.LinePosition));

    public static void Save(this MenuBarLinePosition position, ISettingsStore store) =>
        store.SetString(StorageKeys.App.LinePosition, position.ToStorageValue());
}
