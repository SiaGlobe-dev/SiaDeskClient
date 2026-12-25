/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace SiaDeskClient.Controls.Behaviors;

/// Двойной щелчок по карточке вызывает команду ViewModel.
/// Нужен, чтобы View не держала обработчики с логикой: карточка просто говорит «открой меня».
public static class DoubleTapBehavior
{
    public static readonly AttachedProperty<ICommand?> CommandProperty =
        AvaloniaProperty.RegisterAttached<AttachedHolders, Control, ICommand?>("Command");

    public static void SetCommand(Control control, ICommand? value) => control.SetValue(CommandProperty, value);
    public static ICommand? GetCommand(Control control) => control.GetValue(CommandProperty);

    static DoubleTapBehavior()
    {
        CommandProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (e.NewValue is not ICommand) return;

            control.DoubleTapped += (_, args) =>
            {
                args.Handled = true;
                var command = GetCommand(control);
                if (command?.CanExecute(null) == true) command.Execute(null);
            };
        });
    }
}