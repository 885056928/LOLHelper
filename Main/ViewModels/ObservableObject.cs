using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Main.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    #region 属性
    public event PropertyChangedEventHandler? PropertyChanged;
    #endregion

    #region 方法
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    #endregion
}
