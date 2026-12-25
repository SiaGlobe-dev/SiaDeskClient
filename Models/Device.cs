/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SiaDeskClient.Models;

/// Одно подключение к ПК. Пароль тут всегда в том виде, в каком он лежит в книге
/// ("dpapi:<hex>" или открытый текст в старых книгах): расшифровывает его ISecretStore
/// в момент подключения, в памяти открытый пароль не живёт.
public sealed class Device : INotifyPropertyChanged
{
    private string _id = "";
    private string _name = "";
    private string _host = "";
    private int _port = 48803;
    private string _note = "";
    private DeviceAccess _access = DeviceAccess.Full;
    private string _login = "";
    private string _encryptedPassword = "";
    private string _deviceKey = "";
    private string _group = "";
    private string _folderId = "";

    /// Уникальный номер подключения из книги (по нему переносим, копируем, пингуем).
    public string Id { get => _id; set => Set(ref _id, value); }

    public string Name { get => _name; set => Set(ref _name, value); }

    public string Host { get => _host; set => Set(ref _host, value); }

    public int Port { get => _port; set => Set(ref _port, value); }

    /// Строка адреса как её видит человек: "host:port".
    public string Address => Host + ":" + Port;

    /// Свободная подпись из книги (у папки — описание, у устройства — адрес в старой книге).
    public string Note { get => _note; set => Set(ref _note, value); }

    public DeviceAccess Access { get => _access; set => Set(ref _access, value); }

    public string Login { get => _login; set => Set(ref _login, value); }

    public string EncryptedPassword { get => _encryptedPassword; set => Set(ref _encryptedPassword, value); }

    /// Ключ устройства (доверенного устройства) — в книге шифром, как пароль:
    /// "dpapi:<hex>" со своей солью. Пустой — вход без ключа: в доверенной локалке
    /// служба его не требует, а снаружи — попросит.
    public string EncryptedDeviceKey { get => _deviceKey; set => Set(ref _deviceKey, value); }

    /// Папка, в которой лежит подключение (пустая строка — корень книги).
    /// Имя остаётся только для показа и для старых копий программы.
    public string Group { get => _group; set => Set(ref _group, value); }

    /// Номер папки, в которой лежит подключение (пустая строка — корень книги).
    /// Это источник истины: имя папки можно поменять, номер — нет.
    public string FolderId { get => _folderId; set => Set(ref _folderId, value); }

    // Настройки трансляции конкретного ПК: лежат в книге у каждой записи.
    // Читаются и пишутся репозиторием; значения по умолчанию — как у новых записей.
    public int Fps { get; set; } = 18;
    public int Quality { get; set; } = 90;
    public double Scale { get; set; } = 1;

    /// Растянуть кадр по ширине окна при подключении именно к этому ПК:
    /// у каждого подключения своё — где-то удобно, где-то нет.
    public bool Stretch { get; set; }
    public string Mode { get; set; } = "high";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}