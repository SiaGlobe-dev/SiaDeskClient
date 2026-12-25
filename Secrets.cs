/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SiaDeskClient;

/// Пароли подключений в книге лежат как "dpapi:<hex>" — шифр Windows DPAPI
/// (область пользователя) с ДОПОЛНИТЕЛЬНОЙ ЭНТРОПИЕЙ программы.
///
/// Энтропия — второй секрет: без неё дампер DPAPI или чужой скрипт в той же учётной
/// записи прочитает файл через Unprotect(bytes, null, CurrentUser). Со своей солью
/// секрет SiaDeskClient не расшифрует даже другая программа того же пользователя.
///
/// Старые записи (без соли) читаются как есть и при старте перешифровываются.
internal static class Secrets
{
    private const string Prefix = "dpapi:";
    private const int UiForbidden = 1;   // без окон и запросов

    /// Соль программы. Менять нельзя: с ней не прочитаются уже записанные пароли.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SiaDeskClient/connections/v1");

    /// Соль для ключей устройств — своя, отдельно от паролей.
    /// Ключ тоже секрет: в книге он лежит шифром, а не открытым текстом.
    private static readonly byte[] KeyEntropy = Encoding.UTF8.GetBytes("SiaDeskClient/keys/v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description,
        IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description,
        IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    /// Пароль из книги в открытом виде. Не «dpapi:» — возвращаем как есть.
    public static string Decrypt(string stored) => DecryptWith(stored, Entropy);

    /// Зашифровать пароль так, как его ждёт книга: "dpapi:<hex>" со своей солью.
    public static string Encrypt(string plain) => EncryptWith(plain, Entropy);

    /// Ключ устройства из книги в открытом виде — по своей соли.
    public static string DecryptKey(string stored) => DecryptWith(stored, KeyEntropy);

    /// Зашифровать ключ устройства: "dpapi:<hex>" со своей солью.
    public static string EncryptKey(string plain) => EncryptWith(plain, KeyEntropy);

    private static string DecryptWith(string stored, byte[] entropy)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return stored;

        var blob = HexToBytes(stored.Substring(Prefix.Length));
        if (blob.Length == 0) return "";

        // Сначала своя соль, потом без неё — так читаются старые записи.
        var plain = Unprotect(blob, entropy) ?? Unprotect(blob, null);
        return plain is null ? "" : Encoding.UTF8.GetString(plain);
    }

    private static string EncryptWith(string plain, byte[] entropy)
    {
        if (string.IsNullOrEmpty(plain)) return "";

        var enc = Protect(Encoding.UTF8.GetBytes(plain), entropy);
        return enc is null ? "" : Prefix + Convert.ToHexString(enc).ToLowerInvariant();
    }

    /// Запись сделана старым способом — без соли? (тогда её надо перешифровать)
    public static bool IsLegacy(string stored, byte[]? entropy = null)
    {
        if (string.IsNullOrEmpty(stored)) return false;
        if (!stored.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var blob = HexToBytes(stored.Substring(Prefix.Length));
        if (blob.Length == 0) return false;

        if (Unprotect(blob, entropy ?? Entropy) is not null) return false;

        return Unprotect(blob, null) is not null;
    }

    private static byte[]? Protect(byte[] data, byte[]? entropy)
    {
        IntPtr dataPtr = IntPtr.Zero;
        IntPtr entropyDataPtr = IntPtr.Zero;
        IntPtr entropyBlobPtr = IntPtr.Zero;
        DataBlob output = default;

        try
        {
            dataPtr = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, dataPtr, data.Length);

            var input = new DataBlob { Size = (uint)data.Length, Data = dataPtr };
            var entropyPtr = EntropyBlob(entropy, out entropyDataPtr, out entropyBlobPtr);

            if (!CryptProtectData(ref input, "SiaDesk", entropyPtr, IntPtr.Zero, IntPtr.Zero,
                    UiForbidden, ref output))
                return null;

            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, (int)output.Size);
            return result;
        }
        catch (Exception ex)
        {
            Program.Log("пароль: " + ex.Message);
            return null;
        }
        finally
        {
            if (dataPtr != IntPtr.Zero) Marshal.FreeHGlobal(dataPtr);
            FreeEntropy(entropyDataPtr, entropyBlobPtr);
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
        }
    }

    private static byte[]? Unprotect(byte[] blob, byte[]? entropy)
    {
        IntPtr dataPtr = IntPtr.Zero;
        IntPtr entropyDataPtr = IntPtr.Zero;
        IntPtr entropyBlobPtr = IntPtr.Zero;
        DataBlob output = default;

        try
        {
            dataPtr = Marshal.AllocHGlobal(blob.Length);
            Marshal.Copy(blob, 0, dataPtr, blob.Length);

            var input = new DataBlob { Size = (uint)blob.Length, Data = dataPtr };
            var entropyPtr = EntropyBlob(entropy, out entropyDataPtr, out entropyBlobPtr);

            if (!CryptUnprotectData(ref input, IntPtr.Zero, entropyPtr, IntPtr.Zero, IntPtr.Zero,
                    UiForbidden, ref output))
                return null;

            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, (int)output.Size);
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (dataPtr != IntPtr.Zero) Marshal.FreeHGlobal(dataPtr);
            FreeEntropy(entropyDataPtr, entropyBlobPtr);
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
        }
    }

    /// DPAPI ждёт не «сырые байты», а указатель на структуру DATA_BLOB с солью.
    private static IntPtr EntropyBlob(byte[]? entropy, out IntPtr dataPtr, out IntPtr blobPtr)
    {
        dataPtr = IntPtr.Zero;
        blobPtr = IntPtr.Zero;

        if (entropy is not { Length: > 0 }) return IntPtr.Zero;

        dataPtr = Marshal.AllocHGlobal(entropy.Length);
        Marshal.Copy(entropy, 0, dataPtr, entropy.Length);

        var blob = new DataBlob { Size = (uint)entropy.Length, Data = dataPtr };
        blobPtr = Marshal.AllocHGlobal(Marshal.SizeOf<DataBlob>());
        Marshal.StructureToPtr(blob, blobPtr, false);

        return blobPtr;
    }

    private static void FreeEntropy(IntPtr dataPtr, IntPtr blobPtr)
    {
        if (blobPtr != IntPtr.Zero) Marshal.FreeHGlobal(blobPtr);
        if (dataPtr != IntPtr.Zero) Marshal.FreeHGlobal(dataPtr);
    }

    private static byte[] HexToBytes(string hex)
    {
        if (hex.Length == 0 || hex.Length % 2 != 0) return Array.Empty<byte>();

        var result = new byte[hex.Length / 2];
        for (var i = 0; i < result.Length; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out result[i]))
                return Array.Empty<byte>();
        }
        return result;
    }

    /// Перевести пароли в книге подключений в вид "dpapi:<hex>" со своей солью:
    /// открытый текст — зашифровать, старые записи без соли — перешифровать.
    /// Возвращает число изменённых записей.
    public static int MigrateFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return 0;

            var text = File.ReadAllText(path);
            var hasPassword = text.IndexOf("\"password\"", StringComparison.OrdinalIgnoreCase) >= 0;
            var hasKey = text.IndexOf("\"key\"", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!hasPassword && !hasKey) return 0;

            var root = System.Text.Json.Nodes.JsonNode.Parse(text) as System.Text.Json.Nodes.JsonObject;
            if (root?["connections"] is not System.Text.Json.Nodes.JsonArray list) return 0;

            var changed = 0;

            foreach (var item in list)
            {
                if (item is not System.Text.Json.Nodes.JsonObject connection) continue;

                changed += MigrateField(connection, "password", Entropy);
                changed += MigrateField(connection, "key", KeyEntropy);
            }

            if (changed > 0)
            {
                File.WriteAllText(path, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                Program.Log("книга подключений: секретов переведено на DPAPI со своей солью — " + changed);
            }

            return changed;
        }
        catch (Exception ex)
        {
            Program.Log("книга подключений: " + ex.Message);
            return 0;
        }
    }

    /// Одно поле секрета: открытый текст — шифруем, старый шифр без соли — перешифровываем,
    /// свой шифр со солью — не трогаем. 1 — поле изменено.
    private static int MigrateField(System.Text.Json.Nodes.JsonObject connection, string field, byte[] entropy)
    {
        var stored = connection[field]?.ToString() ?? "";
        if (stored.Length == 0) return 0;

        var needsWork = !stored.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || IsLegacy(stored, entropy);
        if (!needsWork) return 0;

        var plain = DecryptWith(stored, entropy);
        if (plain.Length == 0) return 0;

        var encrypted = EncryptWith(plain, entropy);
        if (encrypted.Length == 0) return 0;

        connection[field] = encrypted;
        return 1;
    }
}
