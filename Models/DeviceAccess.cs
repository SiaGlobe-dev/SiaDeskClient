/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
namespace SiaDeskClient.Models;

/// Доступ к удалённому ПК: полный (мышь и клавиатура) или только просмотр.
/// Значение хранится в книге строкой "full" / "view" — формат не меняем.
public enum DeviceAccess
{
    Full,
    View
}