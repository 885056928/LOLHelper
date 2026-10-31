using System.Windows;
using System.Windows.Controls;
using Main.Assets;

namespace Main.Views;

public partial class GameIcon : UserControl
{
    public GameIcon()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public static readonly DependencyProperty CategoryProperty = DependencyProperty.Register(nameof(Category), typeof(string), typeof(GameIcon), new PropertyMetadata("champions", OnChanged));
    public static readonly DependencyProperty IconIdProperty = DependencyProperty.Register(nameof(IconId), typeof(object), typeof(GameIcon), new PropertyMetadata(null, OnChanged));
    private static readonly DependencyPropertyKey IconPathPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IconPath), typeof(string), typeof(GameIcon), new PropertyMetadata(null));
    private static readonly DependencyPropertyKey IconHintPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IconHint), typeof(string), typeof(GameIcon), new PropertyMetadata("尚未提供图标"));
    private static readonly DependencyPropertyKey FallbackPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Fallback), typeof(string), typeof(GameIcon), new PropertyMetadata("—"));
    public string Category { get => (string)GetValue(CategoryProperty); set => SetValue(CategoryProperty, value); }
    public object? IconId { get => GetValue(IconIdProperty); set => SetValue(IconIdProperty, value); }
    public string? IconPath => (string?)GetValue(IconPathPropertyKey.DependencyProperty);
    public string IconHint => (string)GetValue(IconHintPropertyKey.DependencyProperty);
    public string Fallback => (string)GetValue(FallbackPropertyKey.DependencyProperty);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        GameIconCatalog.Changed += OnCatalogChanged;
        OnChanged(this, new DependencyPropertyChangedEventArgs());
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => GameIconCatalog.Changed -= OnCatalogChanged;
    private void OnCatalogChanged(object? sender, EventArgs e) => OnChanged(this, new DependencyPropertyChangedEventArgs());
    private void OnImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        // 文件被移除或损坏时保留可识别的占位，不让图片错误终止界面。
        System.Diagnostics.Debug.WriteLine("本地图标读取失败：" + e.ErrorException.GetType().Name);
        SetValue(IconPathPropertyKey, null);
        SetValue(FallbackPropertyKey, "?");
        SetValue(IconHintPropertyKey, $"本地图标无法读取 · ID {IconId}");
    }
    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var control = (GameIcon)sender;
        var icon = GameIconCatalog.Find(control.Category, control.IconId);
        var id = control.IconId?.ToString();
        control.SetValue(IconPathPropertyKey, icon?.ImagePath);
        control.SetValue(IconHintPropertyKey, icon?.TooltipText ?? (string.IsNullOrWhiteSpace(id) || id == "0" ? "空槽 / 尚未选择" : $"图标未收录 · ID {id}"));
        control.SetValue(FallbackPropertyKey, icon is null && !string.IsNullOrWhiteSpace(id) && id != "0" ? "?" : "—");
    }
}
