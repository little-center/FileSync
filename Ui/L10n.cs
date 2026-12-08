using System;
using System.Windows;
using FileSync.Core;

namespace FileSync.Ui;

/// <summary>
/// 界面多语言支持。语言字典合并到应用程序资源中，XAML 里的 DynamicResource 会在切换时自动刷新；
/// 代码中动态设置的文本用 <see cref="Get"/> 取值。
/// </summary>
internal static class L10n
{
    public const string Chinese = "zh-CN";

    public const string English = "en-US";

    public const string Japanese = "ja-JP";

    public const string Korean = "ko-KR";

    public const string German = "de-DE";

    public const string French = "fr-FR";

    public const string Arabic = "ar-SA";

    /// <summary>支持的语言，顺序决定语言菜单中的排列。</summary>
    public static readonly string[] SupportedLanguages =
    {
        Chinese, English, Japanese, Korean, German, French, Arabic
    };

    private const string ResourcePrefix = "Strings.";

    /// <summary>当前语言代码。</summary>
    public static string Current { get; private set; } = Chinese;

    /// <summary>当前语言对应的排版方向；阿拉伯语等从右往左排，其余从左往右。</summary>
    public static FlowDirection LayoutDirection =>
        string.Equals(Current, Arabic, StringComparison.OrdinalIgnoreCase)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

    /// <summary>切换语言；传入无法识别的值时回退为中文。</summary>
    public static void Apply(string? language)
    {
        Current = Chinese;
        foreach (var supported in SupportedLanguages)
        {
            if (string.Equals(supported, language, StringComparison.OrdinalIgnoreCase))
            {
                Current = supported;
                break;
            }
        }

        var app = Application.Current;
        var resources = app?.Resources;
        if (app is null || resources is null)
        {
            return;
        }

        for (var i = resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            var source = resources.MergedDictionaries[i].Source?.OriginalString ?? string.Empty;
            if (source.Contains(ResourcePrefix, StringComparison.Ordinal))
            {
                resources.MergedDictionaries.RemoveAt(i);
            }
        }

        resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/FileSync;component/Ui/Strings.{Current}.xaml", UriKind.Relative)
        });

        // 切换语言时已经打开的窗口也要跟着切换排版方向。
        var direction = LayoutDirection;
        foreach (Window window in app.Windows)
        {
            window.FlowDirection = direction;
        }
    }

    /// <summary>读取当前语言的字符串。</summary>
    public static string Get(string key) => Application.Current?.TryFindResource(key) as string ?? key;

    /// <summary>描述一个端点，用于对话框标题；本地路径的类型名随语言切换。</summary>
    public static string DescribeEndpoint(EndpointConfig endpoint)
    {
        if (endpoint.Type == EndpointType.Sftp)
        {
            return $"SFTP {endpoint.Username}@{endpoint.Host}:{endpoint.Port}{endpoint.Root}";
        }

        return Get("EndpointLocalPrefix") + endpoint.Root;
    }
}