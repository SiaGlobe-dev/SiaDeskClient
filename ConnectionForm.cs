/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SiaDeskClient.Models;
using SiaDeskClient.Services;
using SiaDeskClient.Ui;

namespace SiaDeskClient;

/// Форма подключения — поля как в SiaDesk (siadesk_connections.json).
public sealed class ConnectionForm : StandardWindow
{
    // Настоящие значения: при включённой маске на экране заглушки, а в книгу пишем эти.
    private string _realHost = "";
    private string _realLogin = "";
    private int _realPort = 48803;

    private readonly TextBox _name = new();
    private readonly ComboBox _folder = new() { MinWidth = 240 };
    private readonly System.Collections.Generic.List<FolderChoice> _folderItems = new();
    private readonly TextBox _host = new();
    private readonly TextBox _port = new() { Text = "48803" };
    private readonly TextBox _login = new();
    private readonly TextBox _password = new() { PasswordChar = '•' };
    private readonly TextBox _key = new();
    private readonly Button _maskButton = new();
    private readonly Avalonia.Controls.Shapes.Path _maskGlyph = new();
    private readonly Button _clearKey = new();
    private readonly Grid _keyInput = new();
    private readonly StackPanel _buttons = new();
    private readonly Border _footer = new();
    private readonly ComboBox _access = new();
    // Старые поля книги подключений fps/quality/scale больше не показываем:
    // активный поток берёт частоту и цветность из общих настроек сеанса, а масштаб
    // всегда 1.0. Значения сохраняем без изменений ради совместимости книги.
    private int _legacyFps = 18;
    private int _legacyQuality = 90;
    private double _legacyScale = 1;

    /// Растягивать кадр по ширине окна при подключении к этому ПК.
    private readonly CheckBox _stretch = new() { VerticalAlignment = VerticalAlignment.Center };

    private readonly string _file;

    /// Книга подключений: форма не разбирает JSON сама.
    private readonly SiaDeskClient.Services.IConnectionRepository? _repo;

    private SiaDeskClient.Services.IConnectionRepository Repo => _repo
        ?? throw new InvalidOperationException("нет книги подключений");

    private TextBlock _status = null!;

    /// Прокрутка формы: при открытии возвращаемся к заголовку, а не к списку папок.
    private readonly ScrollViewer _scroll = new();

    /// Тексты и подписи, которые меняются вместе с языком.
    private readonly Dictionary<TextBlock, string> _textKeys = new();
    private readonly Dictionary<Button, string> _buttonKeys = new();
    private double _labelColumnWidth = 230;

    /// Признаки уже сохранённых секретов: от них зависит подсказка в пустом поле.
    private bool _passwordSaved;
    private bool _keySaved;
    private bool _keyCleared;
    /// Какое состояние маски сейчас реально показано в полях host/port/login.
    private bool _fieldsMasked = true;

    /// Текущее состояние строки статуса храним как ключ и аргументы, чтобы перевести его заново.
    private string? _statusKey;
    private object[]? _statusArgs;
    private string _statusTone = "FlMutedBrush";

    private readonly string _id;

    /// Папка, в которой человек стоял: новая плитка попадёт туда же.
    private readonly string _startFolderId = "";

    /// Прежний ключ устройства (шифром). Пустое поле в форме значит «оставить этот».
    private string _encryptedKey = "";

    /// Что сделать после сохранения или удаления: список плиток обновляет главная форма.
    private readonly Action? _changed;

    public ConnectionForm(string file, string id = "", string folderId = "", Action? changed = null)
    {
        _file = file;
        _repo = Program.Services?.GetService(typeof(SiaDeskClient.Services.IConnectionRepository))
            as SiaDeskClient.Services.IConnectionRepository;
        _id = id ?? "";
        _startFolderId = folderId ?? "";
        _changed = changed;
        // Шрифт окна — от общей настройки клиента, а не 15 px из шаблона StandardWindow.
        // База 20: поля, подписи и кнопки 20 px, заголовки секций 24 px, пояснение 16 px.
        // При увеличении настройки всё растёт от того же UiFonts.Base.
        var bodySize = UiFonts.Base;
        FontSize = bodySize;
        _labelColumnWidth = Math.Round(230 * Math.Max(1, bodySize / 20));
        _port.Width = Math.Round(112 * Math.Max(1, bodySize / 20));
        _key.FontSize = bodySize;

        // Крестик очистки ключа: очищает и уже сохранённый секрет (поле при этом
        // пустое), поэтому просто «стереть текст» недостаточно.
        var clearGlyph = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M6 6l12 12 M18 6L6 18"),
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.75,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round
        };
        clearGlyph.Themed(Avalonia.Controls.Shapes.Shape.StrokeProperty, "FlTextBrush");
        _clearKey.Content = new Viewbox { Width = 16, Height = 16, Child = clearGlyph };
        _clearKey.Width = 36;
        _clearKey.MinWidth = 36;
        _clearKey.Padding = new Thickness(0);
        _clearKey.Margin = new Thickness(4, 0, 0, 0);
        _clearKey.HorizontalAlignment = HorizontalAlignment.Right;
        _clearKey.VerticalAlignment = VerticalAlignment.Stretch;
        _clearKey.Classes.Add("ghost");
        _clearKey.IsVisible = false;
        _clearKey.Click += (_, _) => ClearDeviceKey();
        _keyInput.ColumnDefinitions = new ColumnDefinitions("*,Auto");
        _keyInput.Children.Add(_key);
        Grid.SetColumn(_key, 0);
        Grid.SetColumn(_clearKey, 1);
        _keyInput.Children.Add(_clearKey);
        _key.TextChanged += (_, _) => OnDeviceKeyTextChanged();

        // Тот же глазик стандарта, что в главном окне: одна кнопка с парными
        // состояниями ICON-004-1 (данные скрыты) ↔ ICON-004-2 (показаны).
        _maskGlyph.Width = 24;
        _maskGlyph.Height = 24;
        _maskGlyph.Stretch = Stretch.Uniform;
        _maskGlyph.StrokeThickness = 1.75;
        _maskGlyph.StrokeLineCap = PenLineCap.Round;
        _maskGlyph.StrokeJoin = PenLineJoin.Round;
        _maskGlyph.Fill = Brushes.Transparent;
        _maskButton.Content = new Viewbox
        {
            Width = 24,
            Height = 24,
            Child = new Canvas { Width = 24, Height = 24, Children = { _maskGlyph } }
        };
        _maskButton.Classes.Add("headerIcon");
        _maskButton.Classes.Add("maskToggle");
        _maskButton.VerticalAlignment = VerticalAlignment.Center;
        _maskButton.Click += (_, _) => ToggleMask();
        SetHeaderRight(_maskButton);

        ConfigureHeader(_id.Length > 0 ? "connection.edit_title" : "connection.new_title");
        SetFormSize(940, 820, 720, 560);
        RefreshAccessChoices("full");
        ApplyPlaceholders();

        var panel = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 16,
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        // Host и Port — одна строка: адрес занимает свободное место, порт
        // компактной колонкой стоит сразу справа от него.
        var hostPortRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var hostField = Field("connection.host_label", _host);
        var portField = Field("connection.port_label", _port,
            Math.Round(72 * Math.Max(1, bodySize / 20)));
        portField.Margin = new Thickness(14, 3, 0, 3);
        Grid.SetColumn(hostField, 0);
        Grid.SetColumn(portField, 1);
        hostPortRow.Children.Add(hostField);
        hostPortRow.Children.Add(portField);

        panel.Children.Add(MakeCard("connection.section_connection",
            Field("connection.name_label", _name),
            // Папку выбираем из книги: у папки номер — он и есть ключ.
            // Создаются и переименовываются папки в дереве слева, а не здесь.
            Field("connection.folder_label", _folder),
            hostPortRow,
            Field("connection.login_label", _login),
            Field("connection.password_label", _password),
            Field("connection.device_key_label", _keyInput)));

        var transferNote = new TextBlock
        {
            FontSize = Math.Max(16, bodySize - 4),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6)
        }.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");
        RegisterText(transferNote, "connection.transfer_note");

        panel.Children.Add(MakeCard("connection.section_transfer",
            transferNote,
            Field("connection.access_label", _access),
            Field("connection.stretch_label", _stretch)));

        _buttons.Orientation = Orientation.Horizontal;
        _buttons.Spacing = 10;
        _buttons.HorizontalAlignment = HorizontalAlignment.Right;

        _status = new TextBlock
        {
            FontSize = bodySize,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 20
        }.Themed(TextBlock.ForegroundProperty, _statusTone);
        var check = new Button { Content = Loc["connection.check_button"] }.Ghost();
        RegisterButton(check, "connection.check_button");
        check.Click += async (_, _) => await CheckAsync();

        var cancel = new Button { Content = Loc["connection.cancel_button"] }.Ghost();
        RegisterButton(cancel, "connection.cancel_button");
        cancel.Click += (_, _) => Close();

        var save = new Button { Content = Loc["connection.save_button"] }.Primary();
        RegisterButton(save, "connection.save_button");
        save.Click += (_, _) => Save();

        // Удаление настройки — только у существующего подключения, слева от остальных
        // кнопок: у нового удалять нечего.
        if (_id.Length > 0)
        {
            var remove = new Button { Content = Loc["connection.delete_button"] }
                .Ghost()
                .Themed(Button.ForegroundProperty, "FlAlarmBrush")
                .Themed(Button.BackgroundProperty, "FlAlarmSoftBrush")
                .Themed(Button.BorderBrushProperty, "FlAlarmBrush");
            RegisterButton(remove, "connection.delete_button");
            remove.Click += (_, _) => DeleteThis();
            _buttons.Children.Add(remove);
        }

        _buttons.Children.Add(check);
        _buttons.Children.Add(cancel);
        _buttons.Children.Add(save);

        _scroll.Content = panel;
        _scroll.HorizontalAlignment = HorizontalAlignment.Stretch;

        // Нижняя строка действий закреплена вне ScrollViewer: кнопки всегда видны,
        // даже когда карточки формы прокручены до середины или до конца.
        var footerContent = new StackPanel { Spacing = 8 };
        footerContent.Children.Add(_status);
        footerContent.Children.Add(_buttons);
        _footer.BorderThickness = new Thickness(0, 1, 0, 0);
        _footer.Padding = new Thickness(24, 10, 24, 16);
        _footer.Child = footerContent;
        _footer.Themed(Border.BorderBrushProperty, "FlLineBrush");

        var body = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(_scroll, 0);
        body.Children.Add(_scroll);
        Grid.SetRow(_footer, 1);
        body.Children.Add(_footer);
        SetBody(body);

        // Открываем с начала формы: фокус в имя, прокрутка сверху.
        Opened += (_, _) =>
        {
            _scroll.Offset = new Vector(0, 0);
            _name.Focus();
        };

        Localizer.Instance.PropertyChanged += OnLocalizerChanged;
        TileSettings.Changed += OnPrivacyChanged;
        Closed += (_, _) =>
        {
            Localizer.Instance.PropertyChanged -= OnLocalizerChanged;
            TileSettings.Changed -= OnPrivacyChanged;
        };

        FillFolders(_startFolderId);
        if (_id.Length > 0) LoadExisting();
        _fieldsMasked = TileSettings.Mask;
        OnPrivacyChanged();
    }

    /// Строка формы как в SiaBlank: подпись слева, поле справа.
    private Control Field(string labelKey, Control input, double? labelWidth = null)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions($"{(labelWidth ?? _labelColumnWidth).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)},*"),
            Margin = new Thickness(0, 3, 0, 3)
        };

        var text = new TextBlock
        {
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 0, 16, 0)
        }.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");
        RegisterText(text, labelKey);

        if (input is TemplatedControl templated)
        {
            templated.FontSize = UiFonts.Base;
            if (templated is not CheckBox) templated.HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        Grid.SetColumn(text, 0);
        Grid.SetColumn(input, 1);
        row.Children.Add(text);
        row.Children.Add(input);
        return row;
    }

    /// Карточка SiaBlank: токены темы задаёт глобальный класс card.
    private ThemeCard MakeCard(string titleKey, params Control[] rows)
    {
        var body = new StackPanel { Spacing = 4 };
        var title = new TextBlock
        {
            FontSize = UiFonts.Base + 4,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(0, 0, 0, 6)
        }.Accent();
        RegisterText(title, titleKey);
        body.Children.Add(title);
        foreach (var row in rows) body.Children.Add(row);

        var card = new ThemeCard { Padding = new Thickness(18, 16, 18, 16) };
        card.Classes.Add("card");
        card.Child = body;
        return card;
    }

    private void RegisterText(TextBlock block, string key)
    {
        block.Text = Loc[key];
        _textKeys[block] = key;
    }

    private void RegisterButton(Button button, string key)
    {
        button.Content = Loc[key];
        button.FontSize = UiFonts.Base;
        _buttonKeys[button] = key;
    }

    /// <summary>Живая диагностика типографики формы подключения: фактические
    /// размеры TextBlock/полей/кнопок, видимая область и прокрутка.</summary>
    public string TypographyStateJson()
    {
        JsonObject TextState(TextBlock block, string role) => new()
        {
            ["role"] = role,
            ["text"] = block.Text ?? "",
            ["font_size"] = block.FontSize,
            ["font_weight"] = block.FontWeight.ToString(),
            ["width"] = Math.Round(block.Bounds.Width, 2),
            ["height"] = Math.Round(block.Bounds.Height, 2)
        };
        var labels = new JsonObject();
        foreach (var pair in _textKeys) labels[pair.Value] = TextState(pair.Key, "label");
        var buttons = new JsonObject();
        foreach (var pair in _buttonKeys)
            buttons[pair.Value] = new JsonObject
            {
                ["role"] = "button",
                ["text"] = pair.Key.Content?.ToString() ?? "",
                ["font_size"] = pair.Key.FontSize,
                ["width"] = Math.Round(pair.Key.Bounds.Width, 2),
                ["height"] = Math.Round(pair.Key.Bounds.Height, 2),
                ["enabled"] = pair.Key.IsEnabled
            };
        var inputs = new JsonObject();
        foreach (var (name, input) in new (string, TemplatedControl)[]
                 {
                     ("name", _name), ("folder", _folder), ("host", _host), ("port", _port),
                     ("login", _login), ("password", _password), ("device_key", _key),
                     ("access", _access), ("stretch", _stretch)
                 })
            inputs[name] = new JsonObject
            {
                ["font_size"] = input.FontSize,
                ["width"] = Math.Round(input.Bounds.Width, 2),
                ["height"] = Math.Round(input.Bounds.Height, 2)
            };
        var pinned = _buttons.TranslatePoint(new Point(0, 0), this);
        var pinnedTop = pinned is null ? -1 : Math.Round(pinned.Value.Y, 2);
        var pinnedBottom = pinned is null ? -1 : Math.Round(pinned.Value.Y + _buttons.Bounds.Height, 2);
        return new JsonObject
        {
            ["ok"] = true,
            ["language"] = Localizer.Instance.Language,
            ["base_font_size"] = UiFonts.Base,
            ["window_font_size"] = FontSize,
            ["window_width"] = Math.Round(Bounds.Width, 2),
            ["window_height"] = Math.Round(Bounds.Height, 2),
            ["label_column_width"] = _labelColumnWidth,
            ["scroll_offset"] = Math.Round(_scroll.Offset.Y, 2),
            ["extent_height"] = Math.Round(_scroll.Extent.Height, 2),
            ["viewport_height"] = Math.Round(_scroll.Viewport.Height, 2),
            ["labels"] = labels,
            ["buttons"] = buttons,
            ["inputs"] = inputs,
            ["pinned_actions"] = new JsonObject
            {
                ["visible"] = _buttons.IsEffectivelyVisible,
                ["top"] = pinnedTop,
                ["bottom"] = pinnedBottom,
                ["window_height"] = Math.Round(Bounds.Height, 2),
                ["fully_inside_window"] = pinned is not null && pinnedTop >= 0 && pinnedBottom <= Bounds.Height + 0.5
            },
            ["key_clear"] = new JsonObject
            {
                ["visible"] = _clearKey.IsEffectivelyVisible,
                ["stored_key"] = _encryptedKey.Length > 0,
                ["typed_key"] = !string.IsNullOrWhiteSpace(_key.Text),
                ["cleared"] = _keyCleared,
                ["width"] = Math.Round(_clearKey.Bounds.Width, 2),
                ["height"] = Math.Round(_clearKey.Bounds.Height, 2)
            },
            ["privacy"] = new JsonObject
            {
                ["masked"] = TileSettings.Mask,
                ["button_visible"] = _maskButton.IsEffectivelyVisible,
                ["button_width"] = Math.Round(_maskButton.Bounds.Width, 2),
                ["button_height"] = Math.Round(_maskButton.Bounds.Height, 2),
                ["icon_code"] = StandardPrivacyIcons.Code(TileSettings.Mask),
                ["icon_key"] = StandardPrivacyIcons.Key(TileSettings.Mask),
                ["tooltip"] = ToolTip.GetTip(_maskButton)?.ToString() ?? "",
                ["host_shown_as_mask"] = _realHost.Length > 0 && _host.Text != _realHost,
                ["host_readonly"] = _host.IsReadOnly,
                ["port_readonly"] = _port.IsReadOnly,
                ["login_readonly"] = _login.IsReadOnly
            }
        }.ToJsonString();
    }

    /// <summary>Локальная диагностика: прокрутить содержимое, не трогая закреплённые кнопки.</summary>
    public void SetScrollForTest(double y)
    {
        var max = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        _scroll.Offset = new Vector(0, Math.Clamp(y, 0, max));
    }

    /// <summary>Локальная диагностика того же действия, что делает крестик поля ключа.</summary>
    public void ClearDeviceKeyForTest() => ClearDeviceKey();

    private void RefreshKeyClearVisibility()
    {
        _clearKey.IsVisible = !string.IsNullOrEmpty(_key.Text) || _keySaved || _encryptedKey.Length > 0;
    }

    private void OnDeviceKeyTextChanged()
    {
        RefreshKeyClearVisibility();
        if (_status is null) return;
        if (_statusKey == "connection.device_key_cleared" && !string.IsNullOrWhiteSpace(_key.Text))
        {
            _statusKey = null;
            _status.Text = "";
        }
    }

    /// <summary>Очистить и введённый, и уже сохранённый ключ; пустое поле при сохранении
    /// теперь означает именно удаление ключа, а не «оставить прежний».</summary>
    private void ClearDeviceKey()
    {
        _encryptedKey = "";
        _keySaved = false;
        _keyCleared = true;
        _key.Text = "";
        ApplyPlaceholders();
        RefreshKeyClearVisibility();
        SetStatus("connection.device_key_cleared", "FlMutedBrush");
        _key.Focus();
    }

    private void ApplyPlaceholders()
    {
        _name.PlaceholderText = Loc["connection.name_placeholder"];
        _host.PlaceholderText = Loc["connection.host_placeholder"];
        _login.PlaceholderText = Loc["connection.login_placeholder"];
        _password.PlaceholderText = _passwordSaved
            ? Loc["connection.saved_secret_placeholder"]
            : Loc["connection.password_placeholder"];
        _key.PlaceholderText = _keySaved
            ? Loc["connection.saved_secret_placeholder"]
            : _keyCleared
                ? Loc["connection.device_key_cleared_placeholder"]
                : Loc["connection.device_key_placeholder"];
        ToolTip.SetTip(_clearKey, Loc["connection.device_key_clear_tip"]);
        RefreshKeyClearVisibility();
    }

    /// <summary>Тот же переключатель, что у глазика главного окна: общий TileSettings.Mask.</summary>
    private void ToggleMask()
    {
        TileSettings.Mask = !TileSettings.Mask;
        TileSettings.Save();
        TileSettings.Changed?.Invoke();
        Program.Log("форма подключения: маска IP = " + (TileSettings.Mask ? "вкл" : "выкл"));
    }

    /// <summary>Пара ICON-004-1 ↔ ICON-004-2, активная тематическая подложка и парный tooltip.</summary>
    private void UpdateMaskButton()
    {
        bool hidden = TileSettings.Mask;
        _maskButton.Classes.Set("active", hidden);
        _maskGlyph.Data = StandardPrivacyIcons.Geometry(hidden);
        _maskGlyph.Themed(Avalonia.Controls.Shapes.Shape.StrokeProperty, hidden ? "FlAccentBrush" : "FlHeaderTextBrush");
        ToolTip.SetTip(_maskButton, Loc[hidden ? "main.privacy_show_tip" : "main.privacy_hide_tip"]);
    }

    /// <summary>Глазик переключили здесь или в главном окне — поля и значок меняются сразу.
    /// При скрытии сохраняем только что введённые реальные значения, при показе
    /// возвращаем их в поля; маскированные звёздочки никогда не попадают в книгу.</summary>
    private void OnPrivacyChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnPrivacyChanged);
            return;
        }
        bool masked = TileSettings.Mask;
        if (masked != _fieldsMasked)
        {
            if (masked)
            {
                _realHost = (_host.Text ?? "").Trim();
                _realLogin = (_login.Text ?? "").Trim();
                if (int.TryParse(_port.Text, out var typedPort)) _realPort = typedPort;
                _host.Text = Masking.Ip(_realHost);
                _port.Text = Masking.Port(_realPort);
                _login.Text = Masking.Hidden(_realLogin);
            }
            else
            {
                _host.Text = _realHost;
                _port.Text = _realPort.ToString();
                _login.Text = _realLogin;
            }
            _fieldsMasked = masked;
        }
        _host.IsReadOnly = masked;
        _port.IsReadOnly = masked;
        _login.IsReadOnly = masked;
        UpdateMaskButton();
    }

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != "Language") return;
        Dispatcher.UIThread.Post(ApplyLanguage);
    }

    /// Меняет только подписи и подсказки: введённые значения и выбор пользователя остаются на месте.
    private void ApplyLanguage()
    {
        foreach (var pair in _textKeys) pair.Key.Text = Loc[pair.Value];
        foreach (var pair in _buttonKeys) pair.Key.Content = Loc[pair.Value];
        ApplyPlaceholders();
        UpdateMaskButton();
        RefreshStatus();

        var folderId = SelectedFolderChoice().Id;
        _folder.ItemsSource = _folderItems.ToArray();
        SelectFolder(folderId);

        RefreshAccessChoices(SelectedAccessValue());
    }

    /// Состояние строки статуса: ключ + аргументы + тон, чтобы язык менялся на лету.
    private void SetStatus(string key, string tone, params object[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        _statusTone = tone;
        ApplyStatusText();
    }

    private void ApplyStatusText()
    {
        if (_status is null || _statusKey is null) return;
        _status.Text = _statusArgs is { Length: > 0 } ? Loc.Format(_statusKey, _statusArgs) : Loc[_statusKey];
        _status.Themed(TextBlock.ForegroundProperty, _statusTone);
    }

    private void RefreshStatus() => ApplyStatusText();

    /// Заполнить поля из существующего подключения.
    private void LoadExisting()
    {
        try
        {
            if (_id.Length == 0) return;

            var device = Repo.Find(_id);
            if (device is null) return;

            _name.Text = device.Name;

            // Папка — по номеру; старая книга без номеров спасается именем.
            var folderId = device.FolderId;
            if (folderId.Length == 0 && device.Group.Length > 0)
                folderId = _folderItems.Find(x => x.Title.Trim() == device.Group)?.Id ?? "";
            SelectFolder(folderId);
            _realHost = device.Host;
            _realLogin = device.Login;
            _realPort = device.Port;

            _host.Text = TileSettings.Mask ? Masking.Ip(device.Host) : device.Host;
            _port.Text = TileSettings.Mask ? Masking.Port(device.Port) : device.Port.ToString();
            _login.Text = TileSettings.Mask ? Masking.Hidden(device.Login) : device.Login;
            // Ключ на экран не возвращаем: он секрет. Пустое поле значит «оставить прежний».
            _key.Text = "";
            _encryptedKey = device.EncryptedDeviceKey;

            // Пароль на экран не возвращаем: пустое поле значит «оставить прежний».
            _password.Text = "";

            // Если секрет уже сохранён — в пустом поле видны точки: иначе кажется,
            // что пароля или ключа нет вовсе.
            _passwordSaved = device.EncryptedPassword.Length > 0;
            _keySaved = device.EncryptedDeviceKey.Length > 0;
            _keyCleared = false;
            ApplyPlaceholders();
            RefreshKeyClearVisibility();

            RefreshAccessChoices(device.Access == DeviceAccess.View ? "view" : "full");
            _legacyFps = device.Fps;
            _legacyQuality = device.Quality;
            _legacyScale = device.Scale;
            _stretch.IsChecked = device.Stretch;
        }
        catch (Exception ex) { Program.Log("форма: " + ex.Message); }
    }

    /// Папка в списке: «Без папки» (корень) и все папки книги с отступом по вложенности.
    private sealed record FolderChoice(string Id, string Title, bool IsRoot = false)
    {
        public override string ToString() => IsRoot ? Localizer.Instance["connection.folder_root"] : Title;
    }

    /// Пункт доступа: значение для книги остаётся full/view, а подпись переводится.
    private sealed record AccessChoice(string Value, string Key)
    {
        public override string ToString() => Localizer.Instance[Key];
    }

    private void RefreshAccessChoices(string selected)
    {
        var choices = new[]
        {
            new AccessChoice("full", "connection.access_full"),
            new AccessChoice("view", "connection.access_view")
        };
        _access.ItemsSource = choices;
        _access.SelectedItem = choices.FirstOrDefault(x => x.Value == selected) ?? choices[0];
    }

    private string SelectedAccessValue()
    {
        var selected = _access.SelectedItem as AccessChoice;
        return selected?.Value == "view" ? "view" : "full";
    }

    private void FillFolders(string selectId)
    {
        _folderItems.Clear();
        _folderItems.Add(new FolderChoice("", "", true));

        try
        {
            var book = Repo.Load();

            void Walk(Folder folder, int depth)
            {
                foreach (var child in folder.Children)
                {
                    _folderItems.Add(new FolderChoice(child.Id, new string(' ', depth * 4) + child.Name));
                    Walk(child, depth + 1);
                }
            }

            Walk(book.Root, 0);
        }
        catch (Exception ex) { Program.Log("форма: папки: " + ex.Message); }

        _folder.ItemsSource = _folderItems.ToArray();
        SelectFolder(selectId);
    }

    private void SelectFolder(string id)
    {
        var item = _folderItems.Find(x => x.Id == id) ?? _folderItems[0];
        _folder.SelectedItem = item;
    }

    private FolderChoice SelectedFolderChoice() =>
        _folder.SelectedItem as FolderChoice ?? _folderItems[0];

    /// Проверка связи с SiaDesk по адресу и порту из формы.
    private async System.Threading.Tasks.Task CheckAsync()
    {
        var masked = TileSettings.Mask;
        var host = masked ? _realHost : (_host.Text ?? "").Trim();
        var port = masked ? _realPort : (int.TryParse(_port.Text, out var p) ? p : 48803);
        if (host.Length == 0) { SetStatus("connection.status_no_host", "FlAlarmBrush"); return; }

        // Проверяем реальные адрес/порт, но в видимой строке статуса при
        // включённой маске оставляем только замаскированные значения.
        var shownHost = masked ? Masking.Ip(host) : host;
        var shownPort = masked ? Masking.Port(port) : port.ToString();
        SetStatus("connection.status_checking_fmt", "FlMutedBrush", shownHost, shownPort);
        try
        {
            // Связь проверяет сервис, а не своя копия HTTP-клиента в форме.
            var health = Program.Services?.GetService(typeof(SiaDeskClient.Services.IHealthService))
                as SiaDeskClient.Services.IHealthService;

            if (health is null)
            {
                SetStatus("connection.status_no_health_service", "FlAlarmBrush");
                return;
            }

            var alive = await health.PingAsync(host, port);
            if (alive)
                SetStatus("connection.status_ok_fmt", "FlGreenBrush", shownHost, shownPort);
            else
                SetStatus("connection.status_fail_fmt", "FlAlarmBrush", shownHost, shownPort);
        }
        catch (Exception ex)
        {
            SetStatus("connection.status_fail_detail_fmt", "FlAlarmBrush", ex.Message);
        }
    }

    /// Дописывает подключение в siadesk_connections.json.
    private void Save()
    {
        try
        {
            // В книгу пишем через репозиторий: он шифрует пароль (DPAPI), создаёт папку,
            // если её ещё нет, и сохраняет посторонние поля записи.
            var folder = SelectedFolderChoice();
            var plainKey = (_key.Text ?? "").Trim();

            var device = new Device
            {
                Id = _id,
                Name = (_name.Text ?? "").Trim(),
                Group = folder.Id.Length == 0 ? "" : folder.Title.Trim(),
                FolderId = folder.Id,
                Host = TileSettings.Mask ? _realHost : (_host.Text ?? "").Trim(),
                Port = TileSettings.Mask ? _realPort : (int.TryParse(_port.Text, out var port) ? port : 48803),
                Login = TileSettings.Mask ? _realLogin : (_login.Text ?? "").Trim(),
                EncryptedDeviceKey = plainKey.Length > 0
                    ? (Program.Services?.GetService(typeof(SiaDeskClient.Services.ISecretStore))
                        as SiaDeskClient.Services.ISecretStore)?.EncryptKey(plainKey) ?? plainKey
                    : _encryptedKey,
                Access = SelectedAccessValue() == "view" ? DeviceAccess.View : DeviceAccess.Full,
                Fps = _legacyFps,
                Quality = _legacyQuality,
                Scale = _legacyScale,
                Stretch = _stretch.IsChecked == true,
                Mode = "high"
            };

            Repo.Upsert(device, _password.Text ?? "");
            Program.Log("подключение сохранено: " + device.Name);
            _changed?.Invoke();
            Close();
        }
        catch (Exception ex)
        {
            SetStatus("connection.status_save_failed_fmt", "FlAlarmBrush", ex.Message);
            Program.Log("подключение: " + ex.Message);
        }
    }

    /// Удалить это подключение из книги — с вопросом, чтобы не стереть случайно.
    private async void DeleteThis()
    {
        if (_id.Length == 0) return;

        var name = (_name.Text ?? "").Trim();
        var text = name.Length > 0
            ? Loc.Format("connection.delete_confirm_named_fmt", name)
            : Loc["connection.delete_confirm_fmt"];

        if (!await Dialogs.Confirm(this, "connection.delete_title", text, "dialog.delete")) return;

        try
        {
            Repo.Delete(_id);
            Program.Log("настройка удалена: " + name);
            _changed?.Invoke();
            Close();
        }
        catch (Exception ex)
        {
            SetStatus("connection.status_delete_failed_fmt", "FlAlarmBrush", ex.Message);
            Program.Log("удаление настройки: " + ex.Message);
        }
    }
}
