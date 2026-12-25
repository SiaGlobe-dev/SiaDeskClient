/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;

namespace SiaDeskClient.Models;

/// Этап сканирования: сначала обход сетки, потом поиск камер и регистраторов (SADP).
/// Indeterminate — этап без известного конца (ждём ответы по мультикасту).
public readonly record struct ScanProgress(string Phase, int Done, int Total, bool Indeterminate);

public sealed record LanHost
{
    public required string Ip { get; init; }

    /// MAC-адрес из ARP-таблицы (после пинга), пусто — не удалось узнать.
    public string Mac { get; init; } = "";

    /// Имя ПК: обратный DNS или NetBIOS-имя.
    public string HostName { get; init; } = "";

    /// «ПК», «Принтер», «Роутер», «Веб-устройство»…
    public string Kind { get; init; } = "устройство";

    /// Открытые порты через запятую.
    public string Ports { get; init; } = "";

    /// На этом ПК работает служба SiaDesk.
    public bool IsSiaDesk { get; init; }

    /// Это шлюз по умолчанию (роутер).
    public bool IsGateway { get; init; }

    /// Отклик, мс (0 — не мерили).
    public long Rtt { get; init; }

    /// Производитель по первым байтам MAC, если известен.
    public string Vendor { get; init; } = "";

    /// Модель устройства (для камер и регистраторов Hikvision — из SADP).
    public string Model { get; init; } = "";

    /// Серийный номер (SADP).
    public string Serial { get; init; } = "";

    /// Устройство активировано (заведён пароль).
    public bool Activated { get; init; } = true;

    /// Готовые подписи для таблицы.
    public string KindText => Kind + (IsSiaDesk ? " · SiaDesk" : "");

    public string RttText => Rtt > 0 ? Rtt + " мс" : "—";

    public string HostText => HostName.Length > 0 ? HostName : "—";

    public string MacText => Mac.Length > 0 ? Mac : "—";

    public string VendorText => Vendor.Length > 0 ? Vendor : "—";

    /// «DS-2CD2143G2-IU · SN 123456789» — для колонки «Модель».
    public string ModelText
    {
        get
        {
            var text = Model.Length > 0 ? Model : "";
            if (Serial.Length > 0) text = (text.Length > 0 ? text + " · SN " : "SN ") + Serial;
            if (!Activated) text = (text.Length > 0 ? text + " · " : "") + "не активировано";
            return text.Length > 0 ? text : "—";
        }
    }
}
