using System.Linq;

namespace RdpManager.Core.Security;

public enum PasswordStrengthLevel
{
    Empty,
    Weak,
    Fair,
    Good,
    Strong,
}

/// <summary>密码强度评估结果（用于解锁/设置界面的强度提示条与文案）。</summary>
public sealed record PasswordStrengthResult(PasswordStrengthLevel Level, string Label, string Hint, int Score)
{
    public bool IsAcceptable => Level is PasswordStrengthLevel.Fair or PasswordStrengthLevel.Good or PasswordStrengthLevel.Strong;
}

/// <summary>
/// 登录密码强度策略：长度不足 8 位直接视为弱；长度、字符种类加分；常见弱模式（纯重复、连续数字/字母、常见词）降分。
/// 规则仅用于界面提示，不阻止用户设置（唯一硬性要求是长度 8–256 位）。
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = VaultService.MinPasswordLength;
    public const int RecommendedLength = 12;

    public const string DefaultHint = "建议 12 位以上，混合大小写字母、数字和符号；避免生日、连续数字或常见单词。";

    private static readonly string[] CommonWords =
    {
        "password", "qwerty", "admin", "letmein", "welcome", "iloveyou", "abc123", "123456", "111111", "000000",
    };

    public static PasswordStrengthResult Evaluate(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return new PasswordStrengthResult(PasswordStrengthLevel.Empty, "", DefaultHint, 0);
        }

        var score = 0;
        if (password.Length >= MinLength)
        {
            score++;
        }

        if (password.Length >= RecommendedLength)
        {
            score++;
        }

        if (password.Length >= 16)
        {
            score++;
        }

        var hasLower = password.Any(char.IsLower);
        var hasUpper = password.Any(char.IsUpper);
        var hasDigit = password.Any(char.IsDigit);
        var hasSymbol = password.Any(c => !char.IsLetterOrDigit(c));
        var classes = (hasLower ? 1 : 0) + (hasUpper ? 1 : 0) + (hasDigit ? 1 : 0) + (hasSymbol ? 1 : 0);
        if (classes >= 2)
        {
            score++;
        }

        if (classes >= 3)
        {
            score++;
        }

        var lower = password.ToLowerInvariant();
        var weakPattern = IsMostlyRepeated(password)
            || ContainsSequentialRun(lower, 3)
            || CommonWords.Any(lower.Contains);

        if (weakPattern)
        {
            score = Math.Min(score, 1);
        }

        score = Math.Clamp(score, 0, 4);
        var level = score switch
        {
            <= 1 => PasswordStrengthLevel.Weak,
            2 => PasswordStrengthLevel.Fair,
            3 => PasswordStrengthLevel.Good,
            _ => PasswordStrengthLevel.Strong,
        };

        var label = level switch
        {
            PasswordStrengthLevel.Weak => "弱",
            PasswordStrengthLevel.Fair => "一般",
            PasswordStrengthLevel.Good => "强",
            _ => "很强",
        };

        var hint = level switch
        {
            PasswordStrengthLevel.Weak => "强度太弱：至少 " + MinLength + " 位，并避免连续数字、重复字符或常见词。",
            PasswordStrengthLevel.Fair => "强度一般：建议 " + RecommendedLength + " 位以上并混合大小写、数字与符号。",
            PasswordStrengthLevel.Good => "强度良好，可以再增加长度或符号。",
            _ => "强度很高。",
        };

        return new PasswordStrengthResult(level, label, hint, score);
    }

    private static bool IsMostlyRepeated(string password)
    {
        if (password.Length == 0)
        {
            return false;
        }

        var distinct = password.Distinct().Count();
        return distinct <= 2 && password.Length >= 4;
    }

    /// <summary>检测长度 >= runLength 的连续升序/降序片段（如 123、cba）。</summary>
    private static bool ContainsSequentialRun(string lower, int runLength)
    {
        if (lower.Length < runLength)
        {
            return false;
        }

        var ascending = 1;
        var descending = 1;
        for (var i = 1; i < lower.Length; i++)
        {
            var prev = lower[i - 1];
            var cur = lower[i];
            if (char.IsLetterOrDigit(prev) && char.IsLetterOrDigit(cur))
            {
                ascending = cur == prev + 1 ? ascending + 1 : 1;
                descending = cur == prev - 1 ? descending + 1 : 1;
            }
            else
            {
                ascending = 1;
                descending = 1;
            }

            if (ascending >= runLength || descending >= runLength)
            {
                return true;
            }
        }

        return false;
    }
}
