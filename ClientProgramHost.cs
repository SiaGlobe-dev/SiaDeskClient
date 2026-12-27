/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit.Contracts;

namespace SiaDeskClient;

/// <summary>Прикладной хост SiaGlobe.UI.Kit: паспорт сборки, локализация, счётчик API и SiaUpdater.</summary>
public sealed class ClientProgramHost : ISiaProgramHost
{
    private const string IpcPipeName = "sia.deskclient";

    public string ApplicationId => AppInfo.Name;
    public string Version => AppInfo.Version;
    public string BuildMode => AppInfo.Build;
    public string BuildTime => AppInfo.BuildTime;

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
        UpdaterLaunchResult result = Updater.TryStart(silent: false);
        if (result.Started) return Localizer.Instance["settings.update_started"];
        if (result.Missing) return Localizer.Instance["settings.updater_missing"];
        return Localizer.Instance.Format("settings.updater_failed", result.Error ?? "");
    }
}
