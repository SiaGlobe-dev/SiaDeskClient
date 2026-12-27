/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Settings;

namespace SiaDeskClient;

/// <summary>
/// Одноразовое дополнение legacy-импорта ядра: старые ui_theme/ui_language лежат
/// в config.json с префиксом ui_, а show_instance_ids — в config.json → tiles.
/// Канонический ui.json после миграции больше не перезаписывается старыми полями.
/// </summary>
internal static class ClientUiMigration
{
    public static bool IsCanonicalState(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("schema", out JsonElement schema)
                   && schema.ValueKind == JsonValueKind.String
                   && string.Equals(schema.GetString(), SiaUiState.CurrentSchema, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    public static void Apply(SiaUiRuntime runtime, bool wasCanonical)
    {
        if (wasCanonical) return;
        try
        {
            string configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
            if (!File.Exists(configPath)) return;
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(configPath));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (root.TryGetProperty("ui_theme", out JsonElement theme) && theme.ValueKind == JsonValueKind.String)
            {
                string? id = theme.GetString();
                if (!string.IsNullOrWhiteSpace(id)) runtime.SetTheme(id);
            }
            if (root.TryGetProperty("ui_language", out JsonElement language) && language.ValueKind == JsonValueKind.String)
            {
                string? code = language.GetString();
                if (!string.IsNullOrWhiteSpace(code)) runtime.SetLanguage(code);
            }

            if (!runtime.State.Options.ContainsKey("showInstanceIds"))
            {
                bool show = true;
                if (root.TryGetProperty("tiles", out JsonElement tiles)
                    && tiles.ValueKind == JsonValueKind.Object
                    && tiles.TryGetProperty("show_instance_ids", out JsonElement value)
                    && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    show = value.GetBoolean();
                }
                runtime.SetOptionValue("showInstanceIds", JsonValue.Create(show));
            }
        }
        catch (Exception error)
        {
            Program.Log("UI-миграция config.json: " + error.Message);
        }
    }
}
