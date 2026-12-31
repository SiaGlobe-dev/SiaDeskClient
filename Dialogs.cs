/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Windows;

namespace SiaDeskClient;

/// Маленькие окна-вопросы: имя папки и подтверждение удаления.
internal static class Dialogs
{
    /// Спросить строку. null — отказ.
    public static async Task<string?> AskText(Window owner, string title, string label, string initial)
    {
        var window = new TextPromptDialog(title, label, initial);
        return await window.ShowDialog<string?>(owner);
    }

    /// Спросить подтверждение. true — да.
    public static async Task<bool> Confirm(Window owner, string title, string text, string yesText = "Удалить")
    {
        var window = new ConfirmDialog(title, text, yesText);
        var result = await window.ShowDialog<bool?>(owner);
        return result == true;
    }

    /// <summary>Показать предупреждение с одной кнопкой «ОК».</summary>
    public static async Task Warning(Window owner, string title, string text)
    {
        var window = new WarningDialog(title, text);
        await window.ShowDialog(owner);
    }

    /// Вызывающий код может передать уже готовую строку или ключ словаря.
    private static bool IsLocalizationKey(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return !string.Equals(Localizer.Instance[text], text, StringComparison.Ordinal);
    }

    /// Общая основа диалогов: шапка SiaFrameWindow, Primary/Ghost,
    /// закрытие по Esc и подтверждение по Enter.
    private abstract class DialogWindow : SiaFrameWindow
    {
        protected readonly Localizer L = Localizer.Instance;
        protected readonly Button PrimaryButton;
        protected readonly Button CancelButton;
        private readonly string? _primaryKey;

        protected DialogWindow(string title, string primaryTextOrKey, double width, double height)
            : base(SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
        {
            ConfigureDialogChrome();
            Width = width; Height = height; MinWidth = 420; MinHeight = 200;

            if (IsLocalizationKey(title)) SetHeaderKeys(title, null);
            else SetHeaderLiteral(title);

            _primaryKey = IsLocalizationKey(primaryTextOrKey)
                ? primaryTextOrKey
                : primaryTextOrKey == "Удалить" ? "dialog.delete" : null;
            var primaryText = _primaryKey is null ? primaryTextOrKey : L[_primaryKey];

            PrimaryButton = new Button { Content = primaryText }.Primary();
            CancelButton = new Button { Content = L["dialog.cancel"] }.Ghost();

            Localizer.Instance.PropertyChanged += OnLocaleChanged;
            Closed += (_, _) => Localizer.Instance.PropertyChanged -= OnLocaleChanged;

            AddHandler(InputElement.KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        }

        protected StackPanel ButtonRow()
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            row.Children.Add(CancelButton);
            row.Children.Add(PrimaryButton);
            return row;
        }

        protected abstract void AcceptDialog();
        protected abstract void CancelDialog();

        protected virtual void OnLanguageChanged()
        {
        }

        private void OnLocaleChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != "Language") return;
            Dispatcher.UIThread.Post(RefreshLocalizedTexts);
        }

        private void RefreshLocalizedTexts()
        {
            if (_primaryKey is not null) PrimaryButton.Content = L[_primaryKey];
            CancelButton.Content = L["dialog.cancel"];
            OnLanguageChanged();
        }

        private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                AcceptDialog();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelDialog();
            }
        }
    }

    private sealed class TextPromptDialog : DialogWindow
    {
        private readonly TextBox _box;
        private readonly TextBlock _label;
        private readonly string? _labelKey;

        public TextPromptDialog(string title, string label, string initial)
            : base(title, "dialog.ok", 540, 250)
        {
            _labelKey = IsLocalizationKey(label) ? label : null;
            _label = new TextBlock
            {
                Text = _labelKey is null ? label : L[_labelKey],
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            }.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
            _box = new TextBox { Text = initial };

            var panel = new StackPanel { Margin = new Thickness(24), Spacing = 14 };
            panel.Children.Add(_label);
            panel.Children.Add(_box);
            panel.Children.Add(ButtonRow());
            Body = panel;

            PrimaryButton.Click += (_, _) => AcceptDialog();
            CancelButton.Click += (_, _) => CancelDialog();
            Opened += (_, _) => { _box.Focus(); _box.SelectAll(); };
        }

        private string? Result() => string.IsNullOrWhiteSpace(_box.Text) ? null : _box.Text.Trim();

        protected override void AcceptDialog() => Close(Result());
        protected override void CancelDialog() => Close((string?)null);

        protected override void OnLanguageChanged()
        {
            if (_labelKey is not null) _label.Text = L[_labelKey];
        }
    }

    private sealed class ConfirmDialog : DialogWindow
    {
        private readonly TextBlock _message;
        private readonly string? _messageKey;

        public ConfirmDialog(string title, string text, string yesText)
            : base(title, yesText, 580, 260)
        {
            _messageKey = IsLocalizationKey(text) ? text : null;
            _message = new TextBlock
            {
                Text = _messageKey is null ? text : L[_messageKey],
                TextWrapping = TextWrapping.Wrap
            }.Themed(TextBlock.ForegroundProperty, "FlTextBrush");

            var panel = new StackPanel { Margin = new Thickness(24), Spacing = 18 };
            panel.Children.Add(_message);
            panel.Children.Add(ButtonRow());
            Body = panel;

            PrimaryButton.Click += (_, _) => AcceptDialog();
            CancelButton.Click += (_, _) => CancelDialog();
            Opened += (_, _) => PrimaryButton.Focus();
        }

        protected override void AcceptDialog() => Close(true);
        protected override void CancelDialog() => Close(false);

        protected override void OnLanguageChanged()
        {
            if (_messageKey is not null) _message.Text = L[_messageKey];
        }
    }

    private sealed class WarningDialog : DialogWindow
    {
        private readonly TextBlock _message;

        public WarningDialog(string title, string text)
            : base(title, "dialog.ok", 680, 320)
        {
            _message = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeight.SemiBold
            }.Themed(TextBlock.ForegroundProperty, "FlTextBrush");

            var panel = new StackPanel { Margin = new Thickness(24), Spacing = 18 };
            panel.Children.Add(_message);
            panel.Children.Add(PrimaryButton);
            Body = panel;

            PrimaryButton.HorizontalAlignment = HorizontalAlignment.Right;
            PrimaryButton.Click += (_, _) => Close();
            Opened += (_, _) => PrimaryButton.Focus();
        }

        protected override void AcceptDialog() => Close();
        protected override void CancelDialog() => Close();
    }
}
