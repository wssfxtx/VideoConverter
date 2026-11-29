using Avalonia.Controls;
using Avalonia.Controls.Templates;
using VideoConverter.ViewModels;
using VideoConverter.Views;

namespace VideoConverter;

public class ViewLocator : IDataTemplate
{
    public Control? Build(object? param)
    {
        return param switch
        {
            MainViewModel => new MainView(),
            _ => new TextBlock { Text = $"Not Found: {param?.GetType().Name}" }
        };
    }

    public bool Match(object? data) => data is ViewModelBase;
}
