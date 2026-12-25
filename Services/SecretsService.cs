/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
namespace SiaDeskClient.Services;

/// Шифрование паролей подключений. Формат "dpapi:<hex>" с энтропией программы
/// менять нельзя — иначе перестанут читаться уже записанные книги.
public interface ISecretStore
{
    string Encrypt(string plain);
    string Decrypt(string stored);

    /// Ключ устройства — тоже секрет: своя соль, тот же формат "dpapi:<hex>".
    string EncryptKey(string plain);
    string DecryptKey(string stored);

    /// Перевести старые открытые пароли и ключи книги в "dpapi:<hex>". Возвращает число правок.
    int MigrateFile(string path);
}

/// Боевая реализация поверх Windows DPAPI. Формат и соль живут в Secrets.cs —
/// этот класс только прячет статику за интерфейсом, чтобы ViewModel не знала про crypt32.
public sealed class DpapiSecretStore : ISecretStore
{
    public string Encrypt(string plain) => Secrets.Encrypt(plain);

    public string Decrypt(string stored) => Secrets.Decrypt(stored);

    public string EncryptKey(string plain) => Secrets.EncryptKey(plain);

    public string DecryptKey(string stored) => Secrets.DecryptKey(stored);

    public int MigrateFile(string path) => Secrets.MigrateFile(path);
}