namespace Main.ViewModels;

public sealed class AugmentOverlayViewModel : ObservableObject
{
    #region 属性
    private IReadOnlyList<AugmentTierLabel> _labels = [];
    public IReadOnlyList<AugmentTierLabel> Labels { get => _labels; private set => Set(ref _labels, value); }
    #endregion
    #region 命令
    #endregion
    #region 方法
    public void SetLabels(IReadOnlyList<AugmentTierLabel> labels) => Labels = labels;
    #endregion
}

public sealed record AugmentTierLabel(double Left, double Top, string Text);
