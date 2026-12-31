using System.Security.Cryptography;
using System.Text;

namespace RdpManager.Core.Security;

/// <summary>
/// 恢复码：20 位 Crockford Base32（100 位随机熵），以 5 组 4 位显示（XXXX-XXXX-XXXX-XXXX-XXXX）。
/// 输入时忽略空格/连字符，不区分大小写，并把易混淆的 O→0、I/L→1 归一化。
/// </summary>
public static class RecoveryCode
{
    public const int Length = 20;
    public const int GroupSize = 4;
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>生成一个新的恢复码（带连字符的展示格式）。</summary>
    public static string Generate()
    {
        var chars = new char[Length];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return Format(new string(chars));
    }

    /// <summary>把归一化后的 20 位恢复码格式化为 5 组 4 位。</summary>
    public static string Format(string normalized)
    {
        if (normalized.Length != Length)
        {
            throw new ArgumentException($"恢复码必须为 {Length} 位。", nameof(normalized));
        }

        var sb = new StringBuilder(Length + (Length / GroupSize) - 1);
        for (var i = 0; i < normalized.Length; i++)
        {
            if (i > 0 && i % GroupSize == 0)
            {
                sb.Append('-');
            }

            sb.Append(normalized[i]);
        }

        return sb.ToString();
    }

    /// <summary>把用户输入归一化为 20 位无分隔恢复码；格式无效时返回 false。</summary>
    public static bool TryNormalize(string? input, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var sb = new StringBuilder(Length);
        foreach (var raw in input)
        {
            if (raw is '-' or ' ' or '\t' or '\r' or '\n' or '_')
            {
                continue;
            }

            var c = char.ToUpperInvariant(raw);
            if (c == 'O')
            {
                c = '0';
            }
            else if (c is 'I' or 'L')
            {
                c = '1';
            }

            if (Alphabet.IndexOf(c) < 0)
            {
                return false;
            }

            sb.Append(c);
            if (sb.Length > Length)
            {
                return false;
            }
        }

        if (sb.Length != Length)
        {
            return false;
        }

        normalized = sb.ToString();
        return true;
    }

    /// <summary>归一化恢复码；格式无效时抛出 <see cref="FormatException"/>。</summary>
    public static string Normalize(string? input)
    {
        if (!TryNormalize(input, out var normalized))
        {
            throw new FormatException("恢复码格式不正确，应为 20 位字母数字（可带连字符）。");
        }

        return normalized;
    }
}
