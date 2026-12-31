using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RdpManager.Core.Models;

namespace RdpManager.Core.Security;

/// <summary>
/// 加密 Vault 的创建/解锁/读写。
/// Format 2（新格式）：随机 32 字节数据密钥（DEK）用 AES-256-GCM 加密内容；
///   登录密码经 PBKDF2-HMAC-SHA256 派生 KEK 后封装 DEK（PasswordKey）；
///   恢复码（20 位 Crockford Base32，100 位熵）经 PBKDF2-HMAC-SHA256 派生 KEK 后封装 DEK（RecoveryKey）。
///   忘记登录密码时可用恢复码解出 DEK，再用新密码重新封装 DEK；数据无需重新加密。
/// Format 1（旧格式，保持可读/可写）：PBKDF2(登录密码) 直接作为 AES-256-GCM 内容密钥，无恢复码。
/// 可选外层 = Windows DPAPI(CurrentUser) 包裹整个信封，使文件仅当前 Windows 用户可读。
/// 认证标签校验通过即代表密码/恢复码正确（无需另存密码哈希）。
/// </summary>
public sealed class VaultService
{
    public const string KdfName = "PBKDF2-SHA256";
    public const int LegacyFormat = 1;
    public const int CurrentFormat = 2;
    public const int DefaultIterations = 600_000;
    public const int MinIterations = 10_000;
    public const int MaxIterations = 10_000_000;
    public const int SaltSize = 16;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int KeySize = 32;
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 256;

    private const string PasswordSlotRole = "password";
    private const string RecoverySlotRole = "recovery";

    private static readonly JsonSerializerOptions EnvelopeJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public VaultService(string vaultPath, int iterations = DefaultIterations)
    {
        if (string.IsNullOrWhiteSpace(vaultPath))
        {
            throw new ArgumentException("Vault 路径不能为空。", nameof(vaultPath));
        }

        if (iterations < MinIterations || iterations > MaxIterations)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations), $"迭代次数必须在 {MinIterations}–{MaxIterations} 之间。");
        }

        VaultPath = Path.GetFullPath(vaultPath);
        Iterations = iterations;
    }

    public string VaultPath { get; }

    /// <summary>新建 Vault 时使用的 PBKDF2 迭代次数。</summary>
    public int Iterations { get; }

    public bool IsInitialized => File.Exists(VaultPath);

    /// <summary>当前磁盘上的 Vault 是否为 Format 2（含恢复码）；文件不存在或损坏时返回 false。</summary>
    public bool SupportsRecovery
    {
        get
        {
            try
            {
                if (!File.Exists(VaultPath))
                {
                    return false;
                }

                var json = File.ReadAllText(VaultPath, Encoding.UTF8);
                var file = JsonSerializer.Deserialize<VaultFile>(json, EnvelopeJson);
                return file?.Format == CurrentFormat;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>校验密码是否符合最低要求；通过返回 null，否则返回错误提示。</summary>
    public static string? ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return "请输入登录密码。";
        }

        if (password.Length < MinPasswordLength)
        {
            return $"登录密码至少 {MinPasswordLength} 位。";
        }

        if (password.Length > MaxPasswordLength)
        {
            return $"登录密码不能超过 {MaxPasswordLength} 位。";
        }

        return null;
    }

    /// <summary>
    /// 首次使用：用登录密码创建 Format 2 空 Vault，生成恢复码并返回已解锁会话。
    /// 恢复码明文只通过 <see cref="VaultSession.RecoveryCode"/> 返回一次，不会写入磁盘。
    /// </summary>
    public VaultSession Create(string password, VaultData? data = null, bool useDpapi = true)
    {
        var error = ValidatePassword(password);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(password));
        }

        if (File.Exists(VaultPath))
        {
            throw new InvalidOperationException("Vault 已存在，无法重复创建。");
        }

        data ??= new VaultData();
        data.Normalize();

        var recoveryCode = RecoveryCode.Generate();
        var normalizedRecoveryCode = RecoveryCode.Normalize(recoveryCode);

        var dek = RandomNumberGenerator.GetBytes(KeySize);
        try
        {
            var passwordSlot = CreateSlot(password, dek, Iterations, PasswordSlotRole);
            var recoverySlot = CreateSlot(normalizedRecoveryCode, dek, Iterations, RecoverySlotRole);
            var session = new VaultSession(this, dek, CurrentFormat, passwordSlot, recoverySlot, Iterations, data, recoveryCode);
            try
            {
                session.Save(ResolveDpapi(useDpapi));
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(dek);
            throw;
        }
    }

    /// <summary>用登录密码解锁 Vault（兼容 Format 1 / Format 2）；密码错误抛 <see cref="InvalidPasswordException"/>。</summary>
    public VaultSession Unlock(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new InvalidPasswordException();
        }

        if (!File.Exists(VaultPath))
        {
            throw new VaultCorruptedException("尚未初始化登录密码。");
        }

        var read = ReadVault();
        var envelope = read.Envelope;

        if (envelope.Format == LegacyFormat)
        {
            return UnlockLegacy(password, envelope);
        }

        var passwordSlot = ParseSlot(envelope.PasswordKey, "passwordKey");
        var kek = DeriveKey(password, passwordSlot.Salt, passwordSlot.Iterations);
        byte[] dek;
        try
        {
            dek = UnwrapKey(kek, passwordSlot, PasswordSlotRole);
        }
        catch (CryptographicException)
        {
            throw new InvalidPasswordException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }

        try
        {
            var data = DecryptData(envelope, dek);
            return new VaultSession(
                this,
                dek,
                CurrentFormat,
                passwordSlot.ToModel(),
                envelope.RecoveryKey!,
                passwordSlot.Iterations,
                data,
                recoveryCode: null);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(dek);
            throw;
        }
    }

    private VaultSession UnlockLegacy(string password, VaultEnvelope envelope)
    {
        var salt = SafeFromBase64(envelope.Salt ?? "", "salt");
        var nonce = SafeFromBase64(envelope.Nonce, "nonce");
        var tag = SafeFromBase64(envelope.Tag, "tag");
        var ciphertext = SafeFromBase64(envelope.Ciphertext, "ciphertext");

        if (salt.Length != SaltSize || nonce.Length != NonceSize || tag.Length != TagSize)
        {
            throw new VaultCorruptedException("Vault 头部参数长度无效，文件可能已被篡改。");
        }

        var key = DeriveKey(password, salt, envelope.Iterations);
        byte[] plaintext;
        try
        {
            plaintext = Decrypt(key, nonce, tag, ciphertext, BuildLegacyAad(envelope));
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidPasswordException();
        }

        VaultData data;
        try
        {
            data = DeserializeData(plaintext);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }

        return new VaultSession(this, key, LegacyFormat, null, null, envelope.Iterations, data, recoveryCode: null)
        {
            LegacySalt = salt,
        };
    }

    /// <summary>
    /// 用恢复码解锁 Format 2 Vault（不修改密码）。恢复码错误抛 <see cref="InvalidRecoveryCodeException"/>；
    /// Format 1 抛 <see cref="RecoveryNotAvailableException"/>。
    /// </summary>
    public VaultSession UnlockWithRecovery(string recoveryCode)
    {
        if (!File.Exists(VaultPath))
        {
            throw new VaultCorruptedException("尚未初始化登录密码。");
        }

        var read = ReadVault();
        var envelope = read.Envelope;
        if (envelope.Format != CurrentFormat)
        {
            throw new RecoveryNotAvailableException();
        }

        if (!RecoveryCode.TryNormalize(recoveryCode, out var normalized))
        {
            throw new InvalidRecoveryCodeException();
        }

        var recoverySlot = ParseSlot(envelope.RecoveryKey, "recoveryKey");
        var passwordSlot = ParseSlot(envelope.PasswordKey, "passwordKey");
        var kek = DeriveKey(normalized, recoverySlot.Salt, recoverySlot.Iterations);
        byte[] dek;
        try
        {
            dek = UnwrapKey(kek, recoverySlot, RecoverySlotRole);
        }
        catch (CryptographicException)
        {
            throw new InvalidRecoveryCodeException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }

        try
        {
            var data = DecryptData(envelope, dek);
            return new VaultSession(
                this,
                dek,
                CurrentFormat,
                passwordSlot.ToModel(),
                recoverySlot.ToModel(),
                passwordSlot.Iterations,
                data,
                recoveryCode: null);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(dek);
            throw;
        }
    }

    /// <summary>
    /// 使用恢复码重置登录密码：验证恢复码 → 解出 DEK → 用新密码创建新的 PasswordKey 槽并写回。
    /// 原恢复码槽保持不变（旧恢复码仍可用，直到用户主动“重新生成恢复码”）；旧登录密码立即失效。
    /// 新密码不符合要求抛 <see cref="ArgumentException"/>；恢复码错误抛 <see cref="InvalidRecoveryCodeException"/>。
    /// </summary>
    public VaultSession ResetPasswordWithRecovery(string recoveryCode, string newPassword, bool? useDpapi = null)
    {
        var error = ValidatePassword(newPassword);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(newPassword));
        }

        if (!File.Exists(VaultPath))
        {
            throw new VaultCorruptedException("尚未初始化登录密码。");
        }

        var read = ReadVault();
        var envelope = read.Envelope;
        if (envelope.Format != CurrentFormat)
        {
            throw new RecoveryNotAvailableException();
        }

        if (!RecoveryCode.TryNormalize(recoveryCode, out var normalized))
        {
            throw new InvalidRecoveryCodeException();
        }

        var recoverySlot = ParseSlot(envelope.RecoveryKey, "recoveryKey");
        var existingPasswordSlot = ParseSlot(envelope.PasswordKey, "passwordKey");
        var kek = DeriveKey(normalized, recoverySlot.Salt, recoverySlot.Iterations);
        byte[] dek;
        try
        {
            dek = UnwrapKey(kek, recoverySlot, RecoverySlotRole);
        }
        catch (CryptographicException)
        {
            throw new InvalidRecoveryCodeException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }

        try
        {
            var data = DecryptData(envelope, dek);
            var passwordSlot = CreateSlot(newPassword, dek, existingPasswordSlot.Iterations, PasswordSlotRole);
            var resolvedDpapi = (useDpapi ?? read.IsDpapi) && Dpapi.IsSupported;
            data.Settings.UseDpapi = resolvedDpapi;
            var session = new VaultSession(
                this,
                dek,
                CurrentFormat,
                passwordSlot,
                recoverySlot.ToModel(),
                passwordSlot.Iterations,
                data,
                recoveryCode: null);
            try
            {
                Write(session, resolvedDpapi && Dpapi.IsSupported);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(dek);
            throw;
        }
    }

    internal byte[] DeriveKey(string secret, byte[] salt, int iterations)
    {
        return Rfc2898DeriveBytes.Pbkdf2(secret, salt, iterations, HashAlgorithmName.SHA256, KeySize);
    }

    internal VaultKeySlot CreateSlot(string secret, byte[] keyToWrap, int iterations, string role)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var kek = DeriveKey(secret, salt, iterations);
        try
        {
            return WrapKey(kek, keyToWrap, salt, iterations, role);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    internal VaultKeySlot ReWrapSlot(string secret, byte[] keyToWrap, int iterations, string role, byte[]? existingSalt = null)
    {
        var salt = existingSalt ?? RandomNumberGenerator.GetBytes(SaltSize);
        if (salt.Length != SaltSize)
        {
            throw new ArgumentException("密钥槽盐长度无效。", nameof(existingSalt));
        }

        var kek = DeriveKey(secret, salt, iterations);
        try
        {
            return WrapKey(kek, keyToWrap, salt, iterations, role);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    internal VaultKeySlot WrapKeyWithKek(byte[] kek, byte[] keyToWrap, byte[] salt, int iterations, string role)
    {
        return WrapKey(kek, keyToWrap, salt, iterations, role);
    }

    internal VaultKeySlot WrapKey(byte[] kek, byte[] keyToWrap, byte[] salt, int iterations, string role)
    {
        if (keyToWrap.Length != KeySize)
        {
            throw new ArgumentException("待封装的数据密钥长度无效。", nameof(keyToWrap));
        }

        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var ciphertext = new byte[keyToWrap.Length];
        using (var aes = new AesGcm(kek, TagSize))
        {
            aes.Encrypt(nonce, keyToWrap, ciphertext, tag, BuildSlotAad(role, KdfName, iterations, salt));
        }

        return new VaultKeySlot
        {
            Kdf = KdfName,
            Iterations = iterations,
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ciphertext = Convert.ToBase64String(ciphertext),
        };
    }

    private byte[] UnwrapKey(byte[] kek, SlotMaterialData slot, string role)
    {
        var plaintext = new byte[KeySize];
        using var aes = new AesGcm(kek, TagSize);
        aes.Decrypt(slot.Nonce, slot.Ciphertext, slot.Tag, plaintext, BuildSlotAad(role, slot.Kdf, slot.Iterations, slot.Salt));
        if (plaintext.Length != KeySize)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new CryptographicException("解出的数据密钥长度无效。");
        }

        return plaintext;
    }

    internal void Write(VaultSession session, bool useDpapi)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(session.Data, PayloadJson);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var tag = new byte[TagSize];
            var ciphertext = new byte[plaintext.Length];

            var envelope = new VaultEnvelope
            {
                Format = session.Format,
                Kdf = KdfName,
                Iterations = session.Iterations,
                Nonce = Convert.ToBase64String(nonce),
            };

            if (session.Format == CurrentFormat)
            {
                var passwordSlot = session.PasswordSlot ?? throw new InvalidOperationException("Format 2 Vault 缺少密码密钥槽。");
                var recoverySlot = session.RecoverySlot ?? throw new InvalidOperationException("Format 2 Vault 缺少恢复码密钥槽。");
                envelope.PasswordKey = passwordSlot.ToModel();
                envelope.RecoveryKey = recoverySlot.ToModel();
                envelope.Iterations = passwordSlot.Iterations;
                envelope.Salt = null;

                using var aes = new AesGcm(session.Key, TagSize);
                aes.Encrypt(nonce, plaintext, ciphertext, tag, BuildFormat2DataAad(envelope));
            }
            else
            {
                if (session.LegacySalt is null)
                {
                    throw new InvalidOperationException("Format 1 Vault 缺少密码盐。");
                }

                envelope.Salt = Convert.ToBase64String(session.LegacySalt);
                using var aes = new AesGcm(session.Key, TagSize);
                aes.Encrypt(nonce, plaintext, ciphertext, tag, BuildLegacyAad(envelope));
            }

            envelope.Tag = Convert.ToBase64String(tag);
            envelope.Ciphertext = Convert.ToBase64String(ciphertext);

            var envelopeJson = JsonSerializer.SerializeToUtf8Bytes(envelope, EnvelopeJson);
            VaultFile file;
            if (useDpapi && Dpapi.IsSupported)
            {
                file = new VaultFile
                {
                    Format = session.Format,
                    Dpapi = Convert.ToBase64String(Dpapi.Protect(envelopeJson)),
                };
            }
            else
            {
                file = new VaultFile { Format = session.Format, Payload = envelope };
            }

            var fileJson = JsonSerializer.Serialize(file, EnvelopeJson);
            var directory = Path.GetDirectoryName(VaultPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 原子写入：先写临时文件再替换，避免写入中途断电导致 Vault 损坏
            var tempPath = VaultPath + ".tmp";
            File.WriteAllText(tempPath, fileJson, new UTF8Encoding(false));
            File.Move(tempPath, VaultPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private VaultReadResult ReadVault()
    {
        VaultFile? file;
        try
        {
            var json = File.ReadAllText(VaultPath, Encoding.UTF8);
            file = JsonSerializer.Deserialize<VaultFile>(json, EnvelopeJson);
        }
        catch (JsonException ex)
        {
            throw new VaultCorruptedException("Vault 文件格式无效或已损坏。", ex);
        }

        if (file is null)
        {
            throw new VaultCorruptedException("Vault 文件为空。");
        }

        if (file.Format != LegacyFormat && file.Format != CurrentFormat)
        {
            throw new VaultCorruptedException($"不支持的 Vault 格式版本：{file.Format}。");
        }

        var isDpapi = !string.IsNullOrEmpty(file.Dpapi);
        VaultEnvelope? envelope;
        if (isDpapi)
        {
            if (!Dpapi.IsSupported)
            {
                throw new VaultCorruptedException("该 Vault 受 Windows DPAPI 保护，只能在原 Windows 账户下打开。");
            }

            try
            {
                var inner = Dpapi.Unprotect(Convert.FromBase64String(file.Dpapi!));
                envelope = JsonSerializer.Deserialize<VaultEnvelope>(inner, EnvelopeJson);
            }
            catch (Exception ex) when (ex is FormatException or JsonException or System.ComponentModel.Win32Exception or CryptographicException)
            {
                throw new VaultCorruptedException("无法解开 Vault 的 DPAPI 外层（文件可能已损坏或不属于当前 Windows 用户）。", ex);
            }
        }
        else
        {
            envelope = file.Payload;
        }

        if (envelope is null)
        {
            throw new VaultCorruptedException("Vault 信封信息缺失。");
        }

        if (envelope.Format != file.Format)
        {
            throw new VaultCorruptedException("Vault 外层与信封的格式版本不一致，文件可能已被篡改。");
        }

        ValidateEnvelope(envelope);
        return new VaultReadResult(envelope, isDpapi);
    }

    private static void ValidateEnvelope(VaultEnvelope envelope)
    {
        if (!string.Equals(envelope.Kdf, KdfName, StringComparison.Ordinal))
        {
            throw new VaultCorruptedException($"不支持的密钥派生算法：{envelope.Kdf}。");
        }

        if (envelope.Format == LegacyFormat)
        {
            if (envelope.Iterations < MinIterations || envelope.Iterations > MaxIterations)
            {
                throw new VaultCorruptedException("Vault 的 KDF 迭代次数超出允许范围。");
            }

            if (envelope.PasswordKey is not null || envelope.RecoveryKey is not null)
            {
                throw new VaultCorruptedException("Format 1 Vault 不应包含密钥槽。");
            }

            return;
        }

        var passwordSlot = ParseSlot(envelope.PasswordKey, "passwordKey");
        var recoverySlot = ParseSlot(envelope.RecoveryKey, "recoveryKey");
        if (passwordSlot.Iterations < MinIterations || passwordSlot.Iterations > MaxIterations
            || recoverySlot.Iterations < MinIterations || recoverySlot.Iterations > MaxIterations)
        {
            throw new VaultCorruptedException("Vault 密钥槽的 KDF 迭代次数超出允许范围。");
        }

        var nonce = SafeFromBase64(envelope.Nonce, "nonce");
        var tag = SafeFromBase64(envelope.Tag, "tag");
        var ciphertext = SafeFromBase64(envelope.Ciphertext, "ciphertext");
        if (nonce.Length != NonceSize || tag.Length != TagSize || ciphertext.Length == 0)
        {
            throw new VaultCorruptedException("Vault 内容密文参数无效，文件可能已被篡改。");
        }
    }

    private static SlotMaterialData ParseSlot(VaultKeySlot? slot, string field)
    {
        if (slot is null)
        {
            throw new VaultCorruptedException($"Format 2 Vault 缺少 {field} 密钥槽。");
        }

        if (!string.Equals(slot.Kdf, KdfName, StringComparison.Ordinal))
        {
            throw new VaultCorruptedException($"密钥槽 {field} 使用了不支持的算法：{slot.Kdf}。");
        }

        if (slot.Iterations < MinIterations || slot.Iterations > MaxIterations)
        {
            throw new VaultCorruptedException($"密钥槽 {field} 的迭代次数超出允许范围。");
        }

        var salt = SafeFromBase64(slot.Salt, field + ".salt");
        var nonce = SafeFromBase64(slot.Nonce, field + ".nonce");
        var tag = SafeFromBase64(slot.Tag, field + ".tag");
        var ciphertext = SafeFromBase64(slot.Ciphertext, field + ".ciphertext");
        if (salt.Length != SaltSize || nonce.Length != NonceSize || tag.Length != TagSize || ciphertext.Length != KeySize)
        {
            throw new VaultCorruptedException($"密钥槽 {field} 的参数长度无效，文件可能已被篡改。");
        }

        return new SlotMaterialData(slot.Kdf, slot.Iterations, salt, nonce, tag, ciphertext);
    }

    private static VaultData DecryptData(VaultEnvelope envelope, byte[] dek)
    {
        var nonce = SafeFromBase64(envelope.Nonce, "nonce");
        var tag = SafeFromBase64(envelope.Tag, "tag");
        var ciphertext = SafeFromBase64(envelope.Ciphertext, "ciphertext");
        if (nonce.Length != NonceSize || tag.Length != TagSize)
        {
            throw new VaultCorruptedException("Vault 内容密文参数长度无效，文件可能已被篡改。");
        }

        byte[] plaintext;
        try
        {
            plaintext = Decrypt(dek, nonce, tag, ciphertext, BuildFormat2DataAad(envelope));
        }
        catch (CryptographicException ex)
        {
            throw new VaultCorruptedException("Vault 数据完整性校验失败，文件可能已被篡改。", ex);
        }

        try
        {
            return DeserializeData(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static VaultData DeserializeData(byte[] plaintext)
    {
        VaultData data;
        try
        {
            data = JsonSerializer.Deserialize<VaultData>(plaintext, PayloadJson) ?? new VaultData();
        }
        catch (JsonException ex)
        {
            throw new VaultCorruptedException("Vault 内容不是有效的 JSON。", ex);
        }

        data.Normalize();
        return data;
    }

    private static bool ResolveDpapi(bool requested) => requested && Dpapi.IsSupported;

    private static byte[] BuildLegacyAad(VaultEnvelope envelope)
    {
        return Encoding.UTF8.GetBytes($"rdpmanager-vault|{LegacyFormat}|{envelope.Kdf}|{envelope.Iterations}|{envelope.Salt}");
    }

    private static byte[] BuildFormat2DataAad(VaultEnvelope envelope)
    {
        var passwordSlot = envelope.PasswordKey ?? throw new VaultCorruptedException("Format 2 Vault 缺少 passwordKey。");
        var recoverySlot = envelope.RecoveryKey ?? throw new VaultCorruptedException("Format 2 Vault 缺少 recoveryKey。");
        return Encoding.UTF8.GetBytes(
            $"rdpmanager-vault|{CurrentFormat}|{envelope.Kdf}|{envelope.Iterations}|" +
            $"{passwordSlot.Kdf}|{passwordSlot.Iterations}|{passwordSlot.Salt}|" +
            $"{recoverySlot.Kdf}|{recoverySlot.Iterations}|{recoverySlot.Salt}");
    }

    private static byte[] BuildSlotAad(string role, string kdf, int iterations, byte[] salt)
    {
        return Encoding.UTF8.GetBytes($"rdpmanager-vault-key|{CurrentFormat}|{role}|{kdf}|{iterations}|{Convert.ToBase64String(salt)}");
    }

    private static byte[] Decrypt(byte[] key, byte[] nonce, byte[] tag, byte[] ciphertext, byte[] aad)
    {
        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return plaintext;
    }

    private static byte[] SafeFromBase64(string value, string field)
    {
        try
        {
            return Convert.FromBase64String(value ?? "");
        }
        catch (FormatException ex)
        {
            throw new VaultCorruptedException($"Vault 字段 {field} 的 Base64 编码无效。", ex);
        }
    }

    private sealed record VaultReadResult(VaultEnvelope Envelope, bool IsDpapi);

    internal sealed class SlotMaterialData
    {
        public SlotMaterialData(string kdf, int iterations, byte[] salt, byte[] nonce, byte[] tag, byte[] ciphertext)
        {
            Kdf = kdf;
            Iterations = iterations;
            Salt = salt;
            Nonce = nonce;
            Tag = tag;
            Ciphertext = ciphertext;
        }

        public string Kdf { get; }
        public int Iterations { get; }
        public byte[] Salt { get; }
        public byte[] Nonce { get; }
        public byte[] Tag { get; }
        public byte[] Ciphertext { get; }

        public static SlotMaterialData FromModel(VaultKeySlot slot) => new(
            slot.Kdf,
            slot.Iterations,
            Convert.FromBase64String(slot.Salt),
            Convert.FromBase64String(slot.Nonce),
            Convert.FromBase64String(slot.Tag),
            Convert.FromBase64String(slot.Ciphertext));

        public VaultKeySlot ToModel() => new()
        {
            Kdf = Kdf,
            Iterations = Iterations,
            Salt = Convert.ToBase64String(Salt),
            Nonce = Convert.ToBase64String(Nonce),
            Tag = Convert.ToBase64String(Tag),
            Ciphertext = Convert.ToBase64String(Ciphertext),
        };
    }

    /// <summary>保留给单元测试/诊断用：只加密不落盘。</summary>
    internal static byte[] EncryptForTest(byte[] key, byte[] nonce, byte[] plaintext, byte[] aad, out byte[] tag)
    {
        var ciphertext = new byte[plaintext.Length];
        tag = new byte[TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        return ciphertext;
    }
}

/// <summary>已解锁的 Vault 会话：持有数据密钥（DEK）与内存中的明文数据，负责保存、修改密码与重新生成恢复码。</summary>
public sealed class VaultSession : IDisposable
{
    private readonly VaultService _service;
    private byte[] _key;
    private VaultService.SlotMaterialData? _passwordSlot;
    private VaultService.SlotMaterialData? _recoverySlot;
    private bool _disposed;

    internal VaultSession(
        VaultService service,
        byte[] key,
        int format,
        VaultKeySlot? passwordSlot,
        VaultKeySlot? recoverySlot,
        int iterations,
        VaultData data,
        string? recoveryCode)
    {
        _service = service;
        _key = key;
        Format = format;
        _passwordSlot = passwordSlot is null ? null : VaultService.SlotMaterialData.FromModel(passwordSlot);
        _recoverySlot = recoverySlot is null ? null : VaultService.SlotMaterialData.FromModel(recoverySlot);
        Iterations = iterations;
        Data = data;
        RecoveryCode = recoveryCode;
    }

    public VaultData Data { get; }

    /// <summary>当前会话写入磁盘时使用的 Vault 格式（Format 1 或 Format 2）。</summary>
    public int Format { get; private set; }

    /// <summary>是否已启用恢复码（Format 2）。</summary>
    public bool HasRecoveryCode => Format == VaultService.CurrentFormat && _recoverySlot is not null;

    /// <summary>
    /// 仅创建 Vault 或调用 <see cref="RegenerateRecoveryCode"/> 后非空：本次生成的恢复码明文（带连字符）。
    /// 解锁得到的会话永远不会携带恢复码明文；磁盘上也只保存恢复码封装的密钥槽。
    /// </summary>
    public string? RecoveryCode { get; private set; }

    internal byte[] Key
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _key;
        }
    }

    internal byte[]? LegacySalt { get; set; }

    internal VaultService.SlotMaterialData? PasswordSlot => _passwordSlot;

    internal VaultService.SlotMaterialData? RecoverySlot => _recoverySlot;

    /// <summary>Format 1 为内容 KDF 的迭代次数；Format 2 为当前密码槽迭代次数。</summary>
    internal int Iterations { get; private set; }

    /// <summary>把当前内存数据加密写回磁盘（使用 Settings.UseDpapi 决定是否叠加 DPAPI 外层）。</summary>
    public void Save() => Save(Data.Settings.UseDpapi);

    public void Save(bool useDpapi)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Data.Settings.UseDpapi = useDpapi;
        _service.Write(this, useDpapi && Dpapi.IsSupported);
    }

    /// <summary>
    /// 修改登录密码：Format 2 仅重新生成密码槽（恢复码槽不变，旧恢复码继续有效）；
    /// Format 1 保持旧格式，重新生成盐并直接用新密码加密。
    /// </summary>
    public void ChangePassword(string newPassword)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var error = VaultService.ValidatePassword(newPassword);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(newPassword));
        }

        if (Format == VaultService.LegacyFormat)
        {
            var newSalt = RandomNumberGenerator.GetBytes(VaultService.SaltSize);
            var newKey = _service.DeriveKey(newPassword, newSalt, Iterations);
            CryptographicOperations.ZeroMemory(_key);
            _key = newKey;
            LegacySalt = newSalt;
            _service.Write(this, Data.Settings.UseDpapi && Dpapi.IsSupported);
            RecoveryCode = null;
            return;
        }

        if (_passwordSlot is null || _recoverySlot is null)
        {
            throw new InvalidOperationException("Format 2 Vault 密钥槽缺失。");
        }

        var previousPasswordSlot = _passwordSlot;
        var previousIterations = Iterations;
        var newPasswordSlot = _service.CreateSlot(newPassword, _key, _passwordSlot.Iterations, "password");
        _passwordSlot = VaultService.SlotMaterialData.FromModel(newPasswordSlot);
        Iterations = _passwordSlot.Iterations;
        try
        {
            _service.Write(this, Data.Settings.UseDpapi && Dpapi.IsSupported);
        }
        catch
        {
            _passwordSlot = previousPasswordSlot;
            Iterations = previousIterations;
            throw;
        }

        RecoveryCode = null;
    }

    /// <summary>
    /// 重新生成恢复码：旧恢复码立即失效；新恢复码明文仅通过返回值与 <see cref="RecoveryCode"/> 返回一次。
    /// 若当前是 Format 1（旧数据），会趁此机会安全迁移到 Format 2（生成随机 DEK，原密码仍有效）。
    /// </summary>
    public string RegenerateRecoveryCode()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var code = RdpManager.Core.Security.RecoveryCode.Generate();
        var normalized = RdpManager.Core.Security.RecoveryCode.Normalize(code);

        if (Format == VaultService.LegacyFormat)
        {
            var oldPasswordKek = _key;
            var oldSalt = LegacySalt ?? throw new InvalidOperationException("Format 1 Vault 缺少密码盐。");
            var iterations = Iterations;
            var newDek = RandomNumberGenerator.GetBytes(VaultService.KeySize);
            try
            {
                // 无需知道登录密码明文：当前 Format 1 的内容密钥正是 PBKDF2(密码, salt)，
                // 直接把它当作密码 KEK，用旧盐封装新的随机 DEK；下次解锁仍由密码派生同一 KEK。
                var passwordSlot = _service.WrapKeyWithKek(oldPasswordKek, newDek, oldSalt, iterations, "password");
                var recoverySlot = _service.CreateSlot(normalized, newDek, iterations, "recovery");
                _key = newDek;
                Format = VaultService.CurrentFormat;
                LegacySalt = null;
                Iterations = iterations;
                _passwordSlot = VaultService.SlotMaterialData.FromModel(passwordSlot);
                _recoverySlot = VaultService.SlotMaterialData.FromModel(recoverySlot);
                _service.Write(this, Data.Settings.UseDpapi && Dpapi.IsSupported);
            }
            catch
            {
                _key = oldPasswordKek;
                Format = VaultService.LegacyFormat;
                LegacySalt = oldSalt;
                Iterations = iterations;
                _passwordSlot = null;
                _recoverySlot = null;
                CryptographicOperations.ZeroMemory(newDek);
                throw;
            }

            CryptographicOperations.ZeroMemory(oldPasswordKek);
            RecoveryCode = code;
            return code;
        }

        if (_passwordSlot is null || _recoverySlot is null)
        {
            throw new InvalidOperationException("Format 2 Vault 密钥槽缺失。");
        }

        var recoveryIterations = _recoverySlot.Iterations;
        var newRecoverySlot = _service.CreateSlot(normalized, _key, recoveryIterations, "recovery");
        var previousRecoverySlot = _recoverySlot;
        _recoverySlot = VaultService.SlotMaterialData.FromModel(newRecoverySlot);
        try
        {
            _service.Write(this, Data.Settings.UseDpapi && Dpapi.IsSupported);
        }
        catch
        {
            _recoverySlot = previousRecoverySlot;
            throw;
        }

        RecoveryCode = code;
        return code;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CryptographicOperations.ZeroMemory(_key);
        _key = Array.Empty<byte>();
        RecoveryCode = null;
    }
}
