/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit.Contracts;

namespace SiaDeskClient;

/// <summary>Прикладной хост SiaGlobe.UI.Kit: паспорт сборки, локализация, счётчик API.</summary>
public sealed class ClientProgramHost : ISiaProgramHost
{
    private const string IpcPipeName = "sia.deskclient";

    public string ApplicationId => AppInfo.Name;
    public string Version => AppInfo.Version;
    public string BuildMode => AppInfo.Build;
    public string BuildTime => AppInfo.BuildTime;

    /// <summary>Предупреждение обновления для показа человеку: заголовок и полный текст.</summary>
    public event Action<string, string>? UpdateWarning;

    public string BookNumber
    {
        get
        {
            string raw = ClientConfig.BookNumber;
            if (raw.Length == 0) raw = ClientConfig.EnsureBookNumber();
            return TileSettings.Mask ? Masking.BookId(raw) : raw;
        }
    }

    public string GetText(string key) => Localizer.Instance[key];
    public string FormatText(string key, params object[] args) => Localizer.Instance.Format(key, args);
    public void SetLanguage(string language) => Localizer.Instance.SetLanguage(language, persist: false);
    public string PipeName => IpcPipeName;
    public int CommandCount => ApiServer.CommandCount;

    // API CommandCount меняется в рабочем потоке без уведомления; окно настроек
    // перечитывает его по своему таймеру, отдельное событие не требуется.
    public event Action<int>? CommandCountChanged { add { } remove { } }

    public string? ExecuteCommand(string command)
    {
        if (command != SiaBuiltInCommands.UpdatesCheck) return null;
        UpdaterLaunchResult result = Updater.TryStart();
        if (result.Started)
            return Localizer.Instance.Format("settings.update_started", result.SetupPath);
        if (result.Missing)
        {
            string message = Localizer.Instance.Format("settings.updater_missing", result.SetupPath);
            UpdateWarning?.Invoke(Localizer.Instance["settings.updater_missing_title"], message);
            return message;
        }
        string failed = Localizer.Instance.Format("settings.updater_failed", result.SetupPath, result.Error ?? "");
        UpdateWarning?.Invoke(Localizer.Instance["settings.updater_failed_title"], failed);
        return failed;
    }
}
