/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Threading.Tasks;
using SiaDeskClient.Services;

namespace SiaDeskClient.ViewModels;

/// Обычная команда без асинхронности: «добавить папку», «копировать плитку».
public sealed class RelayCommand : System.Windows.Input.ICommand
{
    private readonly Action<object?> _run;
    private readonly Func<object?, bool>? _can;

    public RelayCommand(Action run, Func<bool>? canRun = null)
        : this(_ => run(), canRun is null ? null : _ => canRun())
    {
    }

    public RelayCommand(Action<object?> run, Func<object?, bool>? canRun = null)
    {
        _run = run;
        _can = canRun;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _can?.Invoke(parameter) ?? true;

    /// Команда сама уважает CanExecute: кнопка не нажмётся, если действие запрещено,
    /// и вызванная из кода команда тоже не сработает.
    public void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        _run(parameter);
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// Асинхронная команда: сама ловит исключения (чтобы не ронять окно из async void)
/// и держит IsRunning, пока работа идёт — по нему View гасит кнопку и показывает «идёт».
public sealed class AsyncRelayCommand : System.Windows.Input.ICommand
{
    private readonly Func<object?, Task> _run;
    private readonly Func<object?, bool>? _can;
    private readonly ILogger _log;
    private bool _busy;

    public AsyncRelayCommand(Func<Task> run, ILogger log, Func<bool>? canRun = null)
        : this(_ => run(), log, canRun is null ? null : _ => canRun())
    {
    }

    public AsyncRelayCommand(Func<object?, Task> run, ILogger log, Func<object?, bool>? canRun = null)
    {
        _run = run;
        _log = log;
        _can = canRun;
    }

    public event EventHandler? CanExecuteChanged;

    public bool IsRunning => _busy;

    public bool CanExecute(object? parameter) => !_busy && (_can?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (_busy || !CanExecute(parameter)) return;

        _busy = true;
        RaiseCanExecuteChanged();

        try
        {
            await _run(parameter);
        }
        catch (Exception ex)
        {
            _log.Error("команда: " + ex.Message, ex);
        }
        finally
        {
            _busy = false;
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}