using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using NovelShelf.App.ViewModels;
using NovelShelf.Core.Library;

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
            _viewModel.ConfirmSeries = null;
            _viewModel.ChooseReplacement = null;
            _viewModel.EditDetails = null;
        }
        _viewModel = DataContext as LibraryViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelChanged;
            _viewModel.ConfirmResend = ConfirmResendAsync;
            _viewModel.ConfirmSeries = ConfirmSeriesAsync;
            _viewModel.ChooseReplacement = ChooseReplacementAsync;
            _viewModel.EditDetails = EditDetailsAsync;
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
            AllowMultiple = true,
            FileTypeFilter = [new("Livros e quadrinhos") { Patterns = ["*.txt", "*.TXT", "*.epub", "*.EPUB", "*.docx", "*.DOCX", "*.doc", "*.DOC", "*.cbz", "*.CBZ", "*.cbr", "*.CBR", "*.pdf", "*.PDF"] }],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0)
            await vm.ImportFilesAsync(paths);
    }

    private async Task<bool> ConfirmSeriesAsync(IReadOnlyList<SeriesChoice> choices)
    {
        var panel = new StackPanel { Spacing = 12, MaxWidth = 460 };
        panel.Children.Add(new TextBlock
        {
            Text = "Os arquivos com o mesmo nome de série viram uma obra só. Se a série já estiver na biblioteca como arquivo local, eles entram nela.\n\nPDF como texto vira livro, um por arquivo. Escaneado ou HQ vai melhor como páginas.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        foreach (var choice in choices)
        {
            var name = new TextBox { Text = choice.Name };
            name.TextChanged += (_, _) => choice.Name = name.Text;
            Avalonia.Automation.AutomationProperties.SetName(name, "Nome da série");
            var item = new StackPanel { Spacing = 4 };
            if (choice.IsPdf)
            {
                var mode = new ComboBox { ItemsSource = new[] { "Como texto", "Como páginas" }, SelectedIndex = choice.AsText ? 0 : 1 };
                name.IsVisible = !choice.AsText;
                mode.SelectionChanged += (_, _) =>
                {
                    choice.AsText = mode.SelectedIndex == 0;
                    name.IsVisible = !choice.AsText;
                };
                Avalonia.Automation.AutomationProperties.SetName(mode, $"Como importar {choice.Summary}");
                item.Children.Add(mode);
            }
            item.Children.Add(name);
            item.Children.Add(new TextBlock { Text = choice.Summary, Opacity = 0.7, MaxLines = 3, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            panel.Children.Add(item);
        }
        var dialog = new FAContentDialog
        {
            Title = "Conferir antes de importar",
            Content = new ScrollViewer { Content = panel, MaxHeight = 420 },
            PrimaryButtonText = "Importar",
            CloseButtonText = "Cancelar",
            DefaultButton = FAContentDialogButton.Primary,
        };
        return await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary;
    }

    private async Task<bool> EditDetailsAsync(EditWorkViewModel edit)
    {
        var dialog = new FAContentDialog
        {
            Title = "Editar detalhes",
            Content = new EditWorkView { DataContext = edit },
            PrimaryButtonText = "Salvar",
            CloseButtonText = "Cancelar",
            DefaultButton = FAContentDialogButton.Primary,
        };
        return await dialog.ShowAsync(TopLevel.GetTopLevel(this)) == FAContentDialogResult.Primary;
    }

    private async Task<string?> ChooseReplacementAsync(LibraryNovel work)
    {
        if (TopLevel.GetTopLevel(this) is not { } window)
            return null;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Trocar o arquivo de {work.Title}",
            FileTypeFilter = [new("Livros") { Patterns = ["*.txt", "*.TXT", "*.epub", "*.EPUB", "*.docx", "*.DOCX", "*.doc", "*.DOC", "*.pdf", "*.PDF"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return null;
        var dialog = new FAContentDialog
        {
            Title = "Trocar arquivo?",
            Content = new TextBlock
            {
                Text = $"O texto de {work.Title} será trocado pelo de {System.IO.Path.GetFileName(path)}, e a cópia do arquivo antigo será apagada do app.\n\n"
                    + "Título, autor, capa, estilo do livro e divisão em volumes continuam os mesmos."
                    + (work.SentAt is null ? "" : " No próximo envio, o livro novo substitui o que está no Kindle. Se o texto mudou muito, a posição de leitura pode cair em outro trecho."),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                MaxWidth = 420,
            },
            PrimaryButtonText = "Trocar",
            CloseButtonText = "Cancelar",
            DefaultButton = FAContentDialogButton.Close,
        };
        return await dialog.ShowAsync(window) == FAContentDialogResult.Primary ? path : null;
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
                    + "As páginas de mangás e HQs não vão no backup: o que não estiver neste PC precisa ser baixado de novo. As imagens de livros importados também ficam de fora: importe o arquivo de novo para repor.\n\n"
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
