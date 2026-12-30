using System.Windows.Input;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Core.Commands;

/// <summary>
/// Polecenie, które może dostać pliki jako parametr (upuszczone na kafelek centrum narzędzi). Bez parametru pyta o nie samo, jak ze wstążki.
/// </summary>
public sealed class FilesCommand : ICommand
{
    private readonly Func<IReadOnlyList<string>, Task> _run;
    private readonly Func<IDialogService?> _dialogs;
    private bool _running;

    public FilesCommand(Func<IReadOnlyList<string>, Task> run, Func<IDialogService?> dialogs)
    {
        _run = run;
        _dialogs = dialogs;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => !_running;

    public async void Execute(object? parameter)
    {
        if (_running) return;
        _running = true;
        CommandManager.InvalidateRequerySuggested();
        try { await _run(parameter as IReadOnlyList<string> ?? Array.Empty<string>()); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _dialogs()?.ShowError(ex); }
        finally
        {
            _running = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
