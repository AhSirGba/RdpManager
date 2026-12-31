using System.Security.Cryptography;
using System.Text;
using RdpManager.Core.Models;

namespace RdpManager.Core.Transfer;

/// <summary>CSV 导入解析结果。</summary>
public sealed class ConnectionParseResult
{
    public List<ConnectionProfile> Profiles { get; } = new();
    public List<string> Errors { get; } = new();
    public int DataRows { get; set; }

    /// <summary>文件是加密备份格式（密码列为密文）。</summary>
    public bool IsEncryptedBackup { get; set; }

    /// <summary>文件需要备份密码但本次未提供。</summary>
    public bool NeedsBackupPassphrase { get; set; }

    /// <summary>已提供备份密码，但校验失败（密码错误或文件损坏/被篡改）。</summary>
    public bool BackupPassphraseInvalid { get; set; }
}

/// <summary>CSV 导入去重结果：NewProfiles = 需要新增的条目；Duplicates = 与已有连接或 CSV 内前面某行完全相同的条目。</summary>
public sealed class ConnectionDedupeResult
{
    public List<ConnectionProfile> NewProfiles { get; } = new();
    public List<ConnectionProfile> Duplicates { get; } = new();
}

/// <summary>
/// 连接列表的 CSV 导出 / 批量导入（UTF-8，带表头）。
/// 模板列：名称,主机,端口,用户名,域,密码,分辨率,颜色,分组,备注,启用,
///         一键省内存,16位颜色深度,关闭位图缓存,关闭远程视觉特效,关闭外设重定向
/// 普通导出不写密码；加密备份使用独立备份密码（PBKDF2-SHA256 + AES-256-GCM）加密密码列，
/// 文件头以 # RDP-MANAGER-BACKUP 注释行标识加密参数，导入时自动识别明文模板或加密备份。
/// 分辨率格式 "1920x1080"；启用/性能开关 "是"/"否"。
/// 颜色支持 #RRGGBB（可省略 #）或预设色名（蓝/紫/粉/橙/绿/青/红/灰）。
/// 导入时：各性能项单独填写的值优先；“一键省内存”会在单项留空时套用到全部 4 项；
/// 单项与“一键省内存”都留空则沿用新连接的默认值（仅默认关闭远程视觉特效）。
/// </summary>
public static class ConnectionTransfer
{
    public const int BackupKdfIterations = 600_000;
    public const int BackupMinPassphraseLength = 8;
    private const int BackupMinIterations = 10_000;
    private const int BackupMaxIterations = 10_000_000;
    private const int BackupSaltSize = 16;
    private const int BackupKeySize = 32;
    private const int BackupNonceSize = 12;
    private const int BackupTagSize = 16;
    private const string BackupMarkerPrefix = "# RDP-MANAGER-BACKUP";
    private const string BackupFormatVersion = "v1";
    private const string BackupCipherName = "AES-256-GCM";
    private const string BackupKdfName = "PBKDF2-SHA256";
    private const string EncryptedPasswordPrefix = "ENC1:";

    public static readonly string[] Headers =
    {
        "名称", "主机", "端口", "用户名", "域", "密码", "分辨率", "颜色", "分组", "备注", "启用",
        "一键省内存", "16位颜色深度", "关闭位图缓存", "关闭远程视觉特效", "关闭外设重定向",
    };

    private static readonly string[] HostAliases = { "主机", "主机地址", "地址", "host", "hostname", "address", "server" };

    private static readonly Dictionary<string, string> ColorAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["蓝"] = "#4C8DFF", ["蓝色"] = "#4C8DFF", ["blue"] = "#4C8DFF",
        ["紫"] = "#8B5CF6", ["紫色"] = "#8B5CF6", ["purple"] = "#8B5CF6",
        ["粉"] = "#EC4899", ["粉色"] = "#EC4899", ["pink"] = "#EC4899",
        ["橙"] = "#F59E0B", ["橙色"] = "#F59E0B", ["orange"] = "#F59E0B",
        ["绿"] = "#10B981", ["绿色"] = "#10B981", ["green"] = "#10B981",
        ["青"] = "#06B6D4", ["青色"] = "#06B6D4", ["cyan"] = "#06B6D4",
        ["红"] = "#EF4444", ["红色"] = "#EF4444", ["red"] = "#EF4444",
        ["灰"] = "#94A3B8", ["灰色"] = "#94A3B8", ["gray"] = "#94A3B8", ["grey"] = "#94A3B8",
    };

    public static string BuildTemplate()
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Headers));
        sb.AppendLine(string.Join(",", new[]
        {
            "办公电脑", "192.168.1.10", "3389", "administrator", "", "", "1920x1080", "#4C8DFF", "办公", "示例行，可删除", "是",
            "是", "是", "是", "是", "是",
        }));
        sb.AppendLine(string.Join(",", new[]
        {
            "测试服务器", "192.168.1.20", "3389", "test", "CORP", "", "1280x800", "#F59E0B", "测试", "", "是",
            "否", "否", "否", "否", "否",
        }));
        return sb.ToString();
    }

    /// <summary>导出普通连接列表 CSV：不写任何密码（密码列为空），可编辑后再次导入或作为模板使用。</summary>
    public static string Export(IEnumerable<ConnectionProfile> profiles)
    {
        return BuildCsv(profiles, _ => "");
    }

    /// <summary>
    /// 导出加密备份 CSV：密码列使用独立备份密码加密为 AES-256-GCM 密文，
    /// 文件头注释行保存 KDF/盐/校验值，导入时需要相同备份密码。
    /// </summary>
    public static string ExportEncryptedBackup(
        IEnumerable<ConnectionProfile> profiles,
        string backupPassphrase,
        int iterations = BackupKdfIterations)
    {
        var error = ValidateBackupPassphrase(backupPassphrase);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(backupPassphrase));
        }

        if (iterations < BackupMinIterations || iterations > BackupMaxIterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                $"备份加密迭代次数必须在 {BackupMinIterations}–{BackupMaxIterations} 之间。");
        }

        var salt = RandomNumberGenerator.GetBytes(BackupSaltSize);
        var (key, macKey) = DeriveBackupKeys(backupPassphrase, salt, iterations);
        try
        {
            var saltText = EncodeBase64Url(salt);
            var checkText = EncodeBase64Url(ComputeBackupCheck(macKey, saltText));
            var marker = $"{BackupMarkerPrefix} {BackupFormatVersion}; cipher={BackupCipherName}; kdf={BackupKdfName}; " +
                         $"iter={iterations}; salt={saltText}; check={checkText}";
            return BuildCsv(profiles, p => string.IsNullOrEmpty(p.Password)
                ? ""
                : EncryptPasswordCell(p.Password, p.Host, p.Port, p.UserName, p.Domain, key), marker);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(macKey);
        }
    }

    /// <summary>校验导出加密备份时设置的独立备份密码；通过返回 null，否则返回错误提示。</summary>
    public static string? ValidateBackupPassphrase(string? backupPassphrase)
    {
        if (string.IsNullOrEmpty(backupPassphrase))
        {
            return "请输入备份密码。";
        }

        if (backupPassphrase.Length < BackupMinPassphraseLength)
        {
            return $"备份密码至少 {BackupMinPassphraseLength} 位。";
        }

        if (backupPassphrase.Length > 256)
        {
            return "备份密码不能超过 256 位。";
        }

        return null;
    }

    private static string BuildCsv(
        IEnumerable<ConnectionProfile> profiles,
        Func<ConnectionProfile, string> passwordFor,
        string? markerLine = null)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(markerLine))
        {
            sb.AppendLine(markerLine);
        }

        sb.AppendLine(string.Join(",", Headers));
        foreach (var p in profiles)
        {
            var allOptimized = p.PerfColorDepth16 && p.PerfDisableBitmapCache && p.PerfDisableVisualEffects && p.PerfDisableRedirection;
            var fields = new[]
            {
                p.DisplayName,
                p.Host,
                p.Port.ToString(),
                p.UserName,
                p.Domain,
                passwordFor(p),
                p.DesktopWidth + "x" + p.DesktopHeight,
                p.Color,
                p.Group,
                p.Notes,
                p.Enabled ? "是" : "否",
                allOptimized ? "是" : "否",
                p.PerfColorDepth16 ? "是" : "否",
                p.PerfDisableBitmapCache ? "是" : "否",
                p.PerfDisableVisualEffects ? "是" : "否",
                p.PerfDisableRedirection ? "是" : "否",
            };
            sb.AppendLine(string.Join(",", fields.Select(Escape)));
        }

        return sb.ToString();
    }

    private static string Escape(string? value)
    {
        value ??= "";
        if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }

    /// <summary>导出普通 CSV 的默认文件名：年月日-时分秒（如 rdp-connections-20261227-153045.csv；不含冒号，Windows 合法）。</summary>
    public static string SuggestExportFileName(DateTime now) => "rdp-connections-" + now.ToString("yyyyMMdd-HHmmss") + ".csv";

    /// <summary>导出加密备份的默认文件名：rdp-backup-年月日-时分秒.csv。</summary>
    public static string SuggestBackupFileName(DateTime now) => "rdp-backup-" + now.ToString("yyyyMMdd-HHmmss") + ".csv";

    /// <summary>
    /// 判断导入条目与已有条目是否“完全一样”（用于导入时自动跳过相同条目）。
    /// 比较基础字段：名称、主机、端口、用户名、域、密码、分辨率、颜色、分组、备注、启用；
    /// 忽略 Id、时间戳与每主机性能/内存选项（避免同一连接仅因优化项不同被重复导入）。
    /// 规则：导入条目中为空的“密码”或“颜色”视为“未指定”，不参与比较（因此导出时不含密码的 CSV 再次导入可识别为同一条）；
    /// 填写了密码/颜色则必须与已有条目一致。主机、用户名、域、颜色不区分大小写，其余文本区分大小写。
    /// </summary>
    public static bool AreSameEntry(ConnectionProfile existing, ConnectionProfile incoming)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        return SameText(existing.DisplayName, incoming.DisplayName)
               && SameText(existing.Host, incoming.Host, ignoreCase: true)
               && existing.Port == incoming.Port
               && SameText(existing.UserName, incoming.UserName, ignoreCase: true)
               && SameText(existing.Domain, incoming.Domain, ignoreCase: true)
               && (string.IsNullOrEmpty(incoming.Password) || SameText(existing.Password, incoming.Password))
               && existing.DesktopWidth == incoming.DesktopWidth
               && existing.DesktopHeight == incoming.DesktopHeight
               && (string.IsNullOrEmpty(incoming.Color) || SameText(existing.Color, incoming.Color, ignoreCase: true))
               && SameText(existing.Group, incoming.Group)
               && SameText(existing.Notes, incoming.Notes)
               && existing.Enabled == incoming.Enabled;
    }

    /// <summary>
    /// 把 CSV 解析出的条目分成“需要新增”和“重复跳过”两组：
    /// 与现有连接完全一样，或与 CSV 内前面已接受的某行完全一样 → 跳过（Duplicates）；其余 → NewProfiles。
    /// </summary>
    public static ConnectionDedupeResult SplitDuplicates(IEnumerable<ConnectionProfile> incoming, IEnumerable<ConnectionProfile> existing)
    {
        var result = new ConnectionDedupeResult();
        var accepted = new List<ConnectionProfile>(existing ?? Enumerable.Empty<ConnectionProfile>());
        foreach (var p in incoming ?? Enumerable.Empty<ConnectionProfile>())
        {
            if (accepted.Any(e => AreSameEntry(e, p)))
            {
                result.Duplicates.Add(p);
                continue;
            }

            result.NewProfiles.Add(p);
            accepted.Add(p);
        }

        return result;
    }

    private static bool SameText(string? a, string? b, bool ignoreCase = false) =>
        string.Equals((a ?? "").Trim(), (b ?? "").Trim(), ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static ConnectionParseResult Parse(string csv) => Parse(csv, null);

    /// <summary>
    /// 解析 CSV：普通模板/列表（密码列为明文），或加密备份（密码列为密文，需要提供备份密码）。
    /// 通过文件头 # RDP-MANAGER-BACKUP 注释行自动识别加密备份。
    /// </summary>
    public static ConnectionParseResult Parse(string csv, string? backupPassphrase)
    {
        var result = new ConnectionParseResult();
        var rows = ParseCsvRows(csv ?? "");
        var hasBackupHeader = TryReadBackupHeader(rows, out var backupHeader, out var headerError);
        if (hasBackupHeader)
        {
            result.IsEncryptedBackup = true;
            if (headerError is not null)
            {
                result.Errors.Add(headerError);
                return result;
            }
        }

        byte[]? backupKey = null;
        byte[]? backupMacKey = null;
        try
        {
            if (backupHeader is not null)
            {
                if (string.IsNullOrEmpty(backupPassphrase))
                {
                    result.NeedsBackupPassphrase = true;
                    result.Errors.Add("这是加密备份文件，请输入导出时设置的备份密码。");
                    return result;
                }

                (backupKey, backupMacKey) = DeriveBackupKeys(backupPassphrase, backupHeader.Salt, backupHeader.Iterations);
                var actualCheck = ComputeBackupCheck(backupMacKey, EncodeBase64Url(backupHeader.Salt));
                if (!CryptographicOperations.FixedTimeEquals(actualCheck, backupHeader.Check))
                {
                    result.BackupPassphraseInvalid = true;
                    result.Errors.Add("备份密码错误，或备份文件已损坏/被篡改。");
                    return result;
                }
            }

            var filtered = new List<List<string>>();
            foreach (var r in rows)
            {
                if (r.All(string.IsNullOrWhiteSpace))
                {
                    continue;
                }

                if (r.Count > 0 && r[0].TrimStart().StartsWith('#'))
                {
                    continue;
                }

                filtered.Add(r);
            }

            if (filtered.Count == 0)
            {
                result.Errors.Add("文件为空，未找到任何数据行。");
                return result;
            }

            var header = filtered[0];
            var hasHostColumn = header.Any(h => HostAliases.Contains(NormalizeHeader(h)));
            if (!hasHostColumn)
            {
                result.Errors.Add("未找到“主机”列，请使用「生成导入模板」得到的模板填写后再导入。");
                return result;
            }

            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Count; i++)
            {
                index[NormalizeHeader(header[i])] = i;
            }

            for (var rowNo = 1; rowNo < filtered.Count; rowNo++)
            {
                var row = filtered[rowNo];
                result.DataRows++;

                string Get(params string[] names)
                {
                    foreach (var n in names)
                    {
                        if (index.TryGetValue(NormalizeHeader(n), out var i) && i < row.Count)
                        {
                            return row[i].Trim();
                        }
                    }

                    return "";
                }

                var host = Get(HostAliases);
                if (host.Length == 0)
                {
                    result.Errors.Add("第 " + (rowNo + 1) + " 行：主机为空，已跳过。");
                    continue;
                }

                var port = 3389;
                var portText = Get("端口", "port");
                if (portText.Length > 0 && (!int.TryParse(portText, out port) || port < 1 || port > 65535))
                {
                    result.Errors.Add("第 " + (rowNo + 1) + " 行：端口“" + portText + "”无效（应为 1–65535），已跳过。");
                    continue;
                }

                var width = 1280;
                var height = 800;
                var resolutionText = Get("分辨率", "resolution");
                if (resolutionText.Length > 0 && !TryParseResolution(resolutionText, out width, out height))
                {
                    result.Errors.Add("第 " + (rowNo + 1) + " 行：分辨率“" + resolutionText + "”格式无效（示例：1920x1080），已使用默认 1280x800。");
                    width = 1280;
                    height = 800;
                }

                var enabledText = Get("启用", "enabled");
                var enabled = !(enabledText.Equals("否", StringComparison.OrdinalIgnoreCase)
                                || enabledText.Equals("false", StringComparison.OrdinalIgnoreCase)
                                || enabledText.Equals("no", StringComparison.OrdinalIgnoreCase)
                                || enabledText.Equals("off", StringComparison.OrdinalIgnoreCase)
                                || enabledText == "0"
                                || enabledText == "关闭"
                                || enabledText == "禁用");

                var oneClickText = Get("一键省内存", "一键优化内存", "省内存", "优化内存", "lowmemory", "memoryoptimization");
                var perfColorText = Get("16位颜色深度", "16位颜色", "16位色", "16位色深", "colordepth16", "16bitcolor");
                var perfCacheText = Get("关闭位图缓存", "位图缓存", "disablebitmapcache", "bitmapcache");
                var perfVisualText = Get("关闭远程视觉特效", "关闭视觉特效", "视觉特效", "disablevisualeffects", "visualeffects");
                var perfRedirText = Get("关闭外设重定向", "关闭重定向", "外设重定向", "disableredirection", "redirection");
                var oneClickSpecified = false;
                var oneClickValue = false;
                if (oneClickText.Length > 0)
                {
                    if (TryParseToggle(oneClickText, out oneClickValue))
                    {
                        oneClickSpecified = true;
                    }
                    else
                    {
                        result.Errors.Add("第 " + (rowNo + 1) + " 行：“一键省内存”值“" + oneClickText + "”无法识别（请填 是/否），已忽略。");
                    }
                }

                var perfDefaults = new ConnectionProfile();
                bool ResolvePerf(string label, string text, bool defaultValue)
                {
                    if (text.Length == 0)
                    {
                        return oneClickSpecified ? oneClickValue : defaultValue;
                    }

                    if (TryParseToggle(text, out var value))
                    {
                        return value;
                    }

                    result.Errors.Add("第 " + (rowNo + 1) + " 行：" + label + "值“" + text + "”无法识别（请填 是/否），已使用默认值。");
                    return oneClickSpecified ? oneClickValue : defaultValue;
                }

                var userName = Get("用户名", "用户", "username", "user");
                var domain = Get("域", "domain");
                var password = Get("密码", "password");
                if (backupHeader is not null && password.Length > 0)
                {
                    if (!password.StartsWith(EncryptedPasswordPrefix, StringComparison.Ordinal))
                    {
                        result.Errors.Add("第 " + (rowNo + 1) + " 行：加密备份中的密码列必须为密文，已跳过。");
                        continue;
                    }

                    try
                    {
                        password = DecryptPasswordCell(password, host, port, userName, domain, backupKey!);
                    }
                    catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
                    {
                        result.Errors.Add("第 " + (rowNo + 1) + " 行：密码密文无法解密（可能被篡改，或该行主机/端口/用户名/域被修改），已跳过。");
                        continue;
                    }
                }

                var profile = new ConnectionProfile
                {
                    Id = Guid.NewGuid().ToString("N"),
                    DisplayName = Get("名称", "显示名称", "name", "displayname"),
                    Host = host,
                    Port = port,
                    UserName = userName,
                    Domain = domain,
                    Password = password,
                    DesktopWidth = width,
                    DesktopHeight = height,
                    Color = NormalizeColor(Get("颜色", "color")),
                    Group = Get("分组", "组", "group"),
                    Notes = Get("备注", "notes", "remark"),
                    Enabled = enabled,
                    PerfColorDepth16 = ResolvePerf("16位颜色深度", perfColorText, perfDefaults.PerfColorDepth16),
                    PerfDisableBitmapCache = ResolvePerf("关闭位图缓存", perfCacheText, perfDefaults.PerfDisableBitmapCache),
                    PerfDisableVisualEffects = ResolvePerf("关闭远程视觉特效", perfVisualText, perfDefaults.PerfDisableVisualEffects),
                    PerfDisableRedirection = ResolvePerf("关闭外设重定向", perfRedirText, perfDefaults.PerfDisableRedirection),
                };

                if (profile.Validate() is { } error)
                {
                    result.Errors.Add("第 " + (rowNo + 1) + " 行：" + error + "，已跳过。");
                    continue;
                }

                result.Profiles.Add(profile);
            }

            return result;
        }
        finally
        {
            if (backupKey is not null)
            {
                CryptographicOperations.ZeroMemory(backupKey);
            }

            if (backupMacKey is not null)
            {
                CryptographicOperations.ZeroMemory(backupMacKey);
            }
        }
    }

    /// <summary>判断 CSV 是否包含加密备份文件头标记。</summary>
    public static bool IsEncryptedBackup(string csv)
    {
        foreach (var row in ParseCsvRows(csv ?? ""))
        {
            if (row.Count > 0 && row[0].TrimStart().StartsWith(BackupMarkerPrefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record BackupFileHeader(int Iterations, byte[] Salt, byte[] Check);

    /// <summary>读取并校验加密备份注释行；未找到返回 false；找到但参数无效时 error 非空。</summary>
    private static bool TryReadBackupHeader(List<List<string>> rows, out BackupFileHeader? header, out string? error)
    {
        header = null;
        error = null;
        foreach (var row in rows)
        {
            if (row.Count == 0)
            {
                continue;
            }

            var text = row[0].Trim();
            if (!text.StartsWith(BackupMarkerPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var segments = text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var parts = segments[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3
                || !parts[1].Equals("RDP-MANAGER-BACKUP", StringComparison.Ordinal)
                || parts[2] != BackupFormatVersion)
            {
                error = "加密备份文件版本不受支持或文件头已损坏。";
                return true;
            }

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < segments.Length; i++)
            {
                var pair = segments[i].Split('=', 2);
                if (pair.Length == 2)
                {
                    values[pair[0].Trim()] = pair[1].Trim();
                }
            }

            if (!values.TryGetValue("cipher", out var cipher) || !cipher.Equals(BackupCipherName, StringComparison.OrdinalIgnoreCase)
                || !values.TryGetValue("kdf", out var kdf) || !kdf.Equals(BackupKdfName, StringComparison.OrdinalIgnoreCase)
                || !values.TryGetValue("iter", out var iterText) || !int.TryParse(iterText, out var iterations)
                || iterations < BackupMinIterations || iterations > BackupMaxIterations
                || !values.TryGetValue("salt", out var saltText) || !values.TryGetValue("check", out var checkText))
            {
                error = "加密备份文件头缺少必要参数或参数不受支持，无法导入。";
                return true;
            }

            try
            {
                var salt = DecodeBase64Url(saltText);
                var check = DecodeBase64Url(checkText);
                if (salt.Length != BackupSaltSize || check.Length != 32)
                {
                    error = "加密备份文件头参数无效。";
                    return true;
                }

                header = new BackupFileHeader(iterations, salt, check);
                return true;
            }
            catch (FormatException)
            {
                error = "加密备份文件头参数编码无效。";
                return true;
            }
        }

        return false;
    }

    private static (byte[] Key, byte[] MacKey) DeriveBackupKeys(string passphrase, byte[] salt, int iterations)
    {
        var derived = Rfc2898DeriveBytes.Pbkdf2(
            passphrase,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            BackupKeySize * 2);
        var key = derived.AsSpan(0, BackupKeySize).ToArray();
        var macKey = derived.AsSpan(BackupKeySize, BackupKeySize).ToArray();
        CryptographicOperations.ZeroMemory(derived);
        return (key, macKey);
    }

    private static byte[] ComputeBackupCheck(byte[] macKey, string saltText)
    {
        var data = Encoding.UTF8.GetBytes("rdpmanager-csv-backup-check|" + BackupFormatVersion + "|" + saltText);
        return HMACSHA256.HashData(macKey, data);
    }

    private static byte[] BuildPasswordAad(string host, int port, string userName, string domain)
    {
        return Encoding.UTF8.GetBytes(
            $"rdpmanager-csv-password|{BackupFormatVersion}|" +
            $"{host.Trim().ToLowerInvariant()}|{port}|" +
            $"{userName.Trim().ToLowerInvariant()}|{domain.Trim().ToLowerInvariant()}");
    }

    private static string EncryptPasswordCell(string password, string host, int port, string userName, string domain, byte[] key)
    {
        var nonce = RandomNumberGenerator.GetBytes(BackupNonceSize);
        var plaintext = Encoding.UTF8.GetBytes(password);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[BackupTagSize];
        try
        {
            using var aes = new AesGcm(key, BackupTagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, BuildPasswordAad(host, port, userName, domain));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        var payload = new byte[BackupNonceSize + BackupTagSize + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, BackupNonceSize);
        Buffer.BlockCopy(tag, 0, payload, BackupNonceSize, BackupTagSize);
        Buffer.BlockCopy(ciphertext, 0, payload, BackupNonceSize + BackupTagSize, ciphertext.Length);
        return EncryptedPasswordPrefix + EncodeBase64Url(payload);
    }

    private static string DecryptPasswordCell(string cell, string host, int port, string userName, string domain, byte[] key)
    {
        var payload = DecodeBase64Url(cell[EncryptedPasswordPrefix.Length..]);
        if (payload.Length < BackupNonceSize + BackupTagSize)
        {
            throw new FormatException("密码密文长度无效。");
        }

        var nonce = payload.AsSpan(0, BackupNonceSize).ToArray();
        var tag = payload.AsSpan(BackupNonceSize, BackupTagSize).ToArray();
        var ciphertext = payload.AsSpan(BackupNonceSize + BackupTagSize).ToArray();
        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(key, BackupTagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, BuildPasswordAad(host, port, userName, domain));
        try
        {
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static string EncodeBase64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] DecodeBase64Url(string text)
    {
        var value = text.Trim().Replace('-', '+').Replace('_', '/');
        switch (value.Length % 4)
        {
            case 0:
                break;
            case 2:
                value += "==";
                break;
            case 3:
                value += "=";
                break;
            default:
                throw new FormatException("Base64Url 长度无效。");
        }

        return Convert.FromBase64String(value);
    }

    private static string NormalizeHeader(string header) => header.Trim().Replace(" ", "").ToLowerInvariant();

    /// <summary>解析 是/否 类开关（兼容 true/false、yes/no、on/off、1/0 等写法）。</summary>
    private static bool TryParseToggle(string text, out bool value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "是":
            case "true":
            case "yes":
            case "y":
            case "on":
            case "1":
            case "开启":
            case "启用":
            case "打勾":
            case "√":
            case "✓":
                value = true;
                return true;
            case "否":
            case "false":
            case "no":
            case "n":
            case "off":
            case "0":
            case "关闭":
            case "禁用":
            case "不":
            case "×":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    /// <summary>颜色支持预设色名（蓝/紫/粉/橙/绿/青/红/灰）与 #RRGGBB（可省略 #），统一为大写十六进制。</summary>
    private static string NormalizeColor(string text)
    {
        var value = text.Trim();
        if (value.Length == 0)
        {
            return "";
        }

        if (ColorAliases.TryGetValue(value, out var alias))
        {
            return alias;
        }

        var hex = value.StartsWith('#') ? value[1..] : value;
        return hex.Length == 6 && hex.All(Uri.IsHexDigit) ? "#" + hex.ToUpperInvariant() : value;
    }

    private static bool TryParseResolution(string text, out int width, out int height)
    {
        width = 1280;
        height = 800;
        var parts = text.ToLowerInvariant().Replace("×", "x").Replace("*", "x").Split('x');
        if (parts.Length != 2)
        {
            return false;
        }

        if (!int.TryParse(parts[0].Trim(), out width) || !int.TryParse(parts[1].Trim(), out height))
        {
            width = 1280;
            height = 800;
            return false;
        }

        return width >= 640 && width <= 7680 && height >= 480 && height <= 4320;
    }

    /// <summary>简化版 RFC 4180 解析：支持引号包裹、双引号转义、字段内逗号/换行、CRLF 与 BOM。</summary>
    internal static List<List<string>> ParseCsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var i = 0;
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            i = 1;
        }

        for (; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch == '\r')
            {
                // 忽略，遇到 \n 时换行
            }
            else if (ch == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else
            {
                field.Append(ch);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
