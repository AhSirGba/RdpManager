using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace RdpManager.App.Services;

/// <summary>
/// 轻量本地化（简体中文 / 繁體中文 / English）。字典以简体中文原文为键，
/// XAML 通过 <see cref="LocExtension"/> 绑定到当前语言，切换语言时界面实时刷新。
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public const string ZhCn = "zh-CN";
    public const string ZhTw = "zh-TW";
    public const string En = "en";

    public static Loc Instance { get; } = new();

    public static string CurrentLanguage { get; private set; } = ZhCn;

    public static event EventHandler? LanguageChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => T(LocalizationData.KeyToZh.TryGetValue(key, out var zh) ? zh : key);

    public static string Normalize(string? language) => language switch
    {
        ZhTw => ZhTw,
        En => En,
        _ => ZhCn,
    };

    public static string T(string zhHans)
    {
        if (string.IsNullOrEmpty(zhHans))
        {
            return zhHans;
        }

        return CurrentLanguage switch
        {
            ZhTw => LocalizationData.ZhToTw.TryGetValue(zhHans, out var tw) ? tw : zhHans,
            En => LocalizationData.ZhToEn.TryGetValue(zhHans, out var en) ? en : zhHans,
            _ => zhHans,
        };
    }

    public static string Format(string zhTemplate, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, T(zhTemplate), args);

    public static void SetLanguage(string? language)
    {
        var normalized = Normalize(language);
        if (normalized == CurrentLanguage)
        {
            return;
        }

        CurrentLanguage = normalized;
        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }
}

[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension()
    {
    }

    public LocExtension(string key) => Key = key;

    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding("[" + Key + "]")
        {
            Source = Loc.Instance,
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
