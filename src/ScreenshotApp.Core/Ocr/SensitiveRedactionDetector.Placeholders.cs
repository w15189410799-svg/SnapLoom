namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 敏感信息检测的占位符与代码表达式误报抑制逻辑（拦截 your_api_key / xxx / *** / null / true / false、模板变量及类型注解等）。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private static readonly HashSet<string> PlaceholderExactValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "null", "none", "nil", "true", "false", "empty", "undefined",
        "placeholder", "changeme", "change_me", "change-me",
        "redacted", "masked", "hidden",
        "secret", "password", "passwd", "pwd", "pass", "token",
        "apikey", "api_key", "api-key", "access_key", "secret_key", "client_secret",
        "example", "sample", "default", "todo", "tbd", "n/a", "na",
        "test", "demo", "dummy", "fake", "mock",
        "your_key", "your_token", "your_secret", "your_password",
        "your_api_key", "your-api-key", "your-token", "your-secret", "your-password",
        "your_password_here", "please_enter_code", "enter_password", "enter_your_password",
        "insert_here", "replace_me", "replace-me",
        "xxx", "xxxx", "xxxxx", "xxxxxx",
        "无", "空", "暂无", "未设置", "暂未设置", "尚未设置", "未配置", "未填写", "未启用",
        "已隐藏", "已加密", "已脱敏", "已打码", "已保护", "已设置", "已配置", "已禁用",
        "不显示", "默认", "默认值", "默认密码", "初始密码", "测试密码", "示例密码", "示例密钥", "测试密钥",
        "自动生成", "系统生成", "点击查看", "点击显示", "点击复制", "点击重置", "点击获取",
        "待填写", "待配置", "待设置", "见邮件", "见备注", "略"
    };

    private static readonly string[] PlaceholderPrefixes =
    [
        "your_", "your-", "<your",
        "replace_", "replace-",
        "placeholder",
        "example_", "example-",
        "dummy_", "dummy-",
        "fake_", "fake-",
        "sample_", "sample-",
        "请输入", "请填写", "请联系", "点击查看", "点击显示", "点击获取", "暂未", "示例", "此处"
    ];

    private static readonly HashSet<string> CodeTypeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "string", "int", "integer", "long", "short", "byte",
        "bool", "boolean", "number", "float", "double", "decimal",
        "object", "any", "void", "never", "unknown",
        "bytes", "byte[]", "char", "guid", "uuid", "datetime",
        "cancellationtoken", "string.empty", "env", "process.env"
    };

    private static readonly string[] CodeExpressionPrefixes =
    [
        "process.env.", "os.environ", "env.", "config.", "settings.",
        "this.", "self.", "args.", "req.", "request.", "ctx.", "string."
    ];

    private static bool IsKeyValueFalsePositive(string key, string value, bool isQuoted)
    {
        if (value.Equals("bearer", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IsObviousPlaceholder(value) || IsCodeTypeOrTemplate(value, isQuoted))
        {
            return true;
        }

        if (key.EndsWith("token", StringComparison.OrdinalIgnoreCase) && IsShortNumericOnly(value))
        {
            return true;
        }

        if (!isQuoted && LooksLikeFunctionCall(value))
        {
            return true;
        }

        return false;
    }

    internal static bool IsObviousPlaceholder(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        string trimmed = value.Trim();
        if (PlaceholderExactValues.Contains(trimmed))
        {
            return true;
        }

        if ((trimmed[0] == '<' && trimmed[^1] == '>') ||
            trimmed.Contains("${", StringComparison.Ordinal) ||
            trimmed.Contains("{{", StringComparison.Ordinal))
        {
            return true;
        }

        for (int i = 0; i < PlaceholderPrefixes.Length; i++)
        {
            if (trimmed.StartsWith(PlaceholderPrefixes[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (IsMaskCharactersOnly(trimmed))
        {
            return true;
        }

        return IsRepeatedSingleCharacter(trimmed);
    }

    private static bool IsCodeTypeOrTemplate(string value, bool isQuoted)
    {
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        if (value[0] is '$' or '%' or '<' or '{' or '[')
        {
            return true;
        }

        if (isQuoted)
        {
            return false;
        }

        if (CodeTypeNames.Contains(value))
        {
            return true;
        }

        for (int i = 0; i < CodeExpressionPrefixes.Length; i++)
        {
            if (value.StartsWith(CodeExpressionPrefixes[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LooksLikeFunctionCall(string value)
    {
        int parenIndex = value.IndexOf('(', StringComparison.Ordinal);
        return parenIndex > 0 && (char.IsAsciiLetterOrDigit(value[parenIndex - 1]) || value[parenIndex - 1] == '_');
    }

    private static bool IsShortNumericOnly(string value)
    {
        if (value.Length == 0 || value.Length > 6)
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            if (!char.IsAsciiDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsMaskCharactersOnly(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is not ('*' or '\u2022' or '\u25CF' or '#' or '\u00B7'))
            {
                return false;
            }
        }

        return value.Length > 0;
    }

    private static bool IsRepeatedSingleCharacter(string value)
    {
        char first = '\0';
        int significantCount = 0;

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '-' or '_' or '.')
            {
                continue;
            }

            char normalized = char.ToLowerInvariant(c);
            if (significantCount == 0)
            {
                first = normalized;
            }
            else if (normalized != first)
            {
                return false;
            }

            significantCount++;
        }

        return significantCount >= 3;
    }
}
