using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using NovelShelf.App.ViewModels;

namespace NovelShelf.App.Views;

public partial class LibraryView : UserControl
{
    private LibraryViewModel? _viewModel;

    public LibraryView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel.ConfirmResend = null;
        }
        _viewModel = DataContext as LibraryViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelChanged;
            _viewModel.ConfirmResend = ConfirmResendAsync;
        }
        ApplyLayout();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.IsGridView))
            ApplyLayout();
    }

    private void ApplyLayout() =>
        Root.ColumnDefinitions = ColumnDefinitions.Parse(_viewModel?.IsGridView == true ? "*,440" : "320,*");

    private static readonly FilePickerFileType BackupFile = new("Backup do NovelShelf") { Patterns = ["*.zip"] };

    private async void OnImportFile(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } vm || TopLevel.GetTopLevel(this) is not { } window)
            return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar arquivo",
            FileTypeFilter = [new("Livro em texto") { Patterns = ["*.txt", "*.TXT"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            await vm.ImportFileAsync(path);
    }

    private async void OnExportBackup(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } vm || TopLevel.GetTopLevel(this) is not { } window)
            return;
        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar backup",
            SuggestedFileName = $"novelshelf-backup-{DateTime.Now:yyyy-MM-dd}.zip",
            DefaultExtension = "zip",
            FileTypeChoices = [BackupFile],
        });
        if (file?.TryGetLocalPath() is { } path)
            await vm.ExportBackupAsync(path);
    }

    private async void OnRestoreBackup(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } vm || TopLevel.GetTopLevel(this) is not { } window)
            return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Restaurar backup",
            FileTypeFilter = [BackupFile],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return;
        var dialog = new FAContentDialog
        {
            Title = "Substituir a biblioteca atual?",
            Content = new TextBlock
            {
                Text = "As obras, capas e configurações deste PC serão trocadas pelas do backup. Uma cópia da biblioteca atual fica salva na pasta de dados.\n\n"
                    + "As páginas de mangás e HQs não vão no backup: o que não estiver neste PC precisa ser baixado de novo.\n\n"
                    + "O app vai fechar; abra de novo para concluir.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                MaxWidth = 420,
            },
            PrimaryButtonText = "Substituir e fechar",
            CloseButtonText = "Cancelar",
            DefaultButton = FAContentDialogButton.Close,
        };
        if (await dialog.ShowAsync(window) == FAContentDialogResult.Primary)
            await vm.RestoreBackupAsync(path);
    }

    private async Task<bool> ConfirmResendAsync(ResendViewModel resend)
    {
        var dialog = new FAContentDialog
        {
            Title = "Reenviar ao Kindle",
            Content = new ResendView { DataContext = resend },
            PrimaryButtonText = "Marcar para reenviar",
            CloseButtonText = "Cancelar",
            DefaultButton = FAContentDialogButton.Primary,
            IsPrimaryButtonEnabled = resend.CanApply,
        };
        void Sync(object? sender, PropertyChangedEventArgs e) => dialog.IsPrimaryButtonEnabled = resend.CanApply;
        resend.PropertyChanged += Sync;
        try
        {
            return await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary;
        }
        finally
        {
            resend.PropertyChanged -= Sync;
        }
    }
}
