/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;

namespace SiaDeskClient.Services;

/// Журнал программы. Пишем туда же, куда писала старая программа (template.log),
/// чтобы привычные записи и разборы не менялись.
public interface ILogger
{
    void Info(string message);
    void Error(string message, Exception? error = null);
}

/// Файловый журнал: Program.Log остаётся адаптером, сюда приходит только текст.
public sealed class FileLogger : ILogger
{
    public void Info(string message) => Program.Log(message);

    public void Error(string message, Exception? error = null)
        => Program.Log(error is null ? message : message + " — " + error.Message);
}