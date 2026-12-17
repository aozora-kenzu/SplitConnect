using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SplitConnect.App.Views;

public sealed partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public ConfirmDialog(string title, string message, string confirmLabel = "Delete", bool isDanger = true)
        : this()
    {
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmLabel;

        if (!isDanger)
        {
            ConfirmButton.Classes.Remove("danger");
            ConfirmButton.Classes.Add("primary");
            TitleIcon.StrokeHex = "#58a6ff";
            TitleIcon.NameIcon = "information-circle";
        }
        else
        {
            TitleIcon.StrokeHex = "#f85149";
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);
}
