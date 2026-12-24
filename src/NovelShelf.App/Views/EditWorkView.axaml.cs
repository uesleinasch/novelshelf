using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NovelShelf.App.ViewModels;

namespace NovelShelf.App.Views;

public partial class EditWorkView : UserControl
{
    public EditWorkView() => InitializeComponent();

    private async void OnChooseCover(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not EditWorkViewModel vm || TopLevel.GetTopLevel(this) is not { } window)
            return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Escolher capa",
            FileTypeFilter = [new("Imagens") { Patterns = ["*.jpg", "*.JPG", "*.jpeg", "*.JPEG", "*.png", "*.PNG", "*.webp", "*.WEBP"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            await vm.ChooseCoverAsync(path);
    }
}
