using System.Windows.Input;

namespace Main.ViewModels;

public sealed class RelayCommand(Action<object?> execute) : ICommand
{
    #region 属性
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    #endregion
    #region 方法
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
    #endregion
}
