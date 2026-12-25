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

    /// Вызывающий код может передать уже готовую строку или ключ словаря.
    private static bool IsLocalizationKey(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return !string.Equals(Localizer.Instance[text], text, StringComparison.Ordinal);
    }

    /// Общая основа кастомных диалогов: шапка StandardWindow, Primary/Ghost,
    /// закрытие по Esc и подтверждение по Enter.
    private abstract class DialogWindow : StandardWindow
    {
        protected readonly Localizer L = Localizer.Instance;
        protected readonly Button PrimaryButton;
        protected readonly Button CancelButton;
        private readonly string? _primaryKey;

        protected DialogWindow(string title, string primaryTextOrKey, double width, double height)
        {
            CanResize = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetFormSize(width, height, 420, 200);

            // В диалоге нужны кастомная шапка и крестик, а не кнопки сворачивания/разворота.
            if (this.FindControl<Button>("MinimizeButton") is { } minimize) minimize.IsVisible = false;
            if (this.FindControl<Button>("MaximizeButton") is { } maximize) maximize.IsVisible = false;

            if (IsLocalizationKey(title)) ConfigureHeader(title);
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
            SetBody(panel);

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
            SetBody(panel);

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
}
