using System.Collections.ObjectModel;

namespace Main.ViewModels;

public sealed class AugmentOverlayViewModel : ObservableObject
{
    #region 属性
    public ObservableCollection<AugmentTierLabel> Labels { get; } = [];
    #endregion
    #region 命令
    #endregion
    #region 方法
    public void SetLabels(IReadOnlyList<AugmentTierLabel> labels)
    {
        // 保留集合和每个卡槽对象；刷新一张卡片只更新它的文字，不重建另外两张标签。
        for (var i = 0; i < labels.Count; i++)
        {
            if (i < Labels.Count) Labels[i].Update(labels[i]);
            else Labels.Add(labels[i]);
        }
        while (Labels.Count > labels.Count) Labels.RemoveAt(Labels.Count - 1);
    }
    #endregion
}

public sealed class AugmentTierLabel : ObservableObject
{
    public AugmentTierLabel(double left, double top, string text) : this(left, top, text, null, 76, 46)
    {
    }

    internal AugmentTierLabel(double left, double top, string text, MayhemOption? option, double width, double height)
    {
        _option = option;
        _width = width;
        _height = height;
        _left = left;
        _top = top;
        _text = text;
    }

    #region 属性
    private MayhemOption? _option;
    private double _width;
    private double _height;
    public double Width { get => _width; private set => Set(ref _width, value); }
    public double Height { get => _height; private set => Set(ref _height, value); }
    public MayhemOption? Option { get => _option; private set => Set(ref _option, value); }
    private double _left;
    private double _top;
    private string _text;
    public double Left { get => _left; private set => Set(ref _left, value); }
    public double Top { get => _top; private set => Set(ref _top, value); }
    public string Text { get => _text; private set => Set(ref _text, value); }
    #endregion
    #region 方法
    internal void Update(AugmentTierLabel value)
    {
        // 两个DIP以内的定位误差来自OCR边界抖动；累积位移超过阈值时仍更新，窗口移动由原生位置单独处理。
        if (Math.Abs(Left - value.Left) > 2) Left = value.Left;
        if (Math.Abs(Top - value.Top) > 2) Top = value.Top;
        Text = value.Text;
        Option = value.Option;
        Width = value.Width;
        Height = value.Height;
    }
    #endregion
}
