/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using Avalonia.Threading;

namespace SiaDeskClient.Services;

/// Переход в поток интерфейса одной строкой: сервисы и ViewModel не создают окон,
/// но должны вернуть результат в UI-поток. Тесты подставляют синхронный вариант.
public interface IUiDispatcher
{
    void Post(Action action);
}

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
}
