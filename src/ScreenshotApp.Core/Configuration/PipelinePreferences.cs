using System.Diagnostics.CodeAnalysis;
using System.Text;
using ScreenshotApp.Core.Pipeline;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 自定义本地 CLI 动作的触发作用域。
/// </summary>
public enum CustomActionTargetScope
{
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Persisted domain enum name for single-image scope.")]
    Single,
    Queue,
    Both
}

/// <summary>
/// 自定义本地 CLI 动作适用的媒体类型作用域（默认 ImageOnly，确保现有配置 100% 向后兼容）。
/// </summary>
public enum CustomActionMediaScope
{
    ImageOnly = 0,
    RecordingOnly = 1,
    All = 2
}

/// <summary>
/// 单条自定义本地 CLI 后处理动作配置（强结构化参数列表，严禁存储整串 Shell 命令）。
/// </summary>
public sealed record CustomActionConfig
{
    public const int MaxNameLength = 48;
    public const int DefaultTimeoutSeconds = 15;
    public const int MinTimeoutSeconds = 5;
    public const int MaxTimeoutSeconds = 120;
    public const int MaxArgumentsCount = 64;

    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public bool Enabled { get; init; } = true;

    public string Executable { get; init; } = string.Empty;

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    public CustomActionTargetScope TargetScope { get; init; } = CustomActionTargetScope.Both;

    public CustomActionMediaScope MediaScope { get; init; } = CustomActionMediaScope.ImageOnly;

    public bool CopyStdoutToClipboard { get; init; } = true;

    public bool TrimTrailingNewlines { get; init; } = true;

    public CustomActionOutputEncoding OutputEncoding { get; init; } = CustomActionOutputEncoding.Utf8;

    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;

    public bool SupportsSingle => TargetScope is CustomActionTargetScope.Single or CustomActionTargetScope.Both;

    public bool SupportsQueue => TargetScope is CustomActionTargetScope.Queue or CustomActionTargetScope.Both;

    public bool SupportsImage => MediaScope is CustomActionMediaScope.ImageOnly or CustomActionMediaScope.All;

    public bool SupportsRecording => MediaScope is CustomActionMediaScope.RecordingOnly or CustomActionMediaScope.All;

    public bool MatchesScope(CustomActionTargetScope requestedScope)
    {
        return requestedScope switch
        {
            CustomActionTargetScope.Single => SupportsSingle,
            CustomActionTargetScope.Queue => SupportsQueue,
            CustomActionTargetScope.Both => true,
            _ => false
        };
    }

    /// <summary>
    /// 校验当前动作是否可用于录屏（MP4/GIF）交付：
    /// 凡包含任何 OCR 占位符（RequiresOcr == true），无论 MediaScope 为何值一律强制屏蔽，绝不把视频/动图喂给 OCR。
    /// </summary>
    public bool MatchesRecording()
    {
        return SupportsRecording && !CustomActionPlaceholders.RequiresOcr(this);
    }

    /// <summary>
    /// 与 <see cref="MatchesRecording"/> 等价的显式语义别名：判断动作是否支持录屏媒体且不依赖 OCR。
    /// </summary>
    public bool CanRunOnRecording()
    {
        return MatchesRecording();
    }

    public CustomActionConfig Normalize()
    {
        string normalizedId = SanitizeSingleLine(Id);
        if (string.IsNullOrEmpty(normalizedId))
        {
            normalizedId = Guid.NewGuid().ToString("N")[..12];
        }

        string normalizedName = TruncateCodeUnitsSafe(SanitizeSingleLine(Name), MaxNameLength);
        string normalizedExecutable = SanitizeSingleLine(Executable);
        string? normalizedWorkingDir = NormalizeWorkingDirectory(WorkingDirectory);
        string[] normalizedArgs = NormalizeArguments(Arguments);

        return new CustomActionConfig
        {
            Id = normalizedId,
            Name = normalizedName,
            Enabled = Enabled,
            Executable = normalizedExecutable,
            Arguments = normalizedArgs,
            WorkingDirectory = normalizedWorkingDir,
            TargetScope = Enum.IsDefined(TargetScope) ? TargetScope : CustomActionTargetScope.Both,
            MediaScope = Enum.IsDefined(MediaScope) ? MediaScope : CustomActionMediaScope.ImageOnly,
            CopyStdoutToClipboard = CopyStdoutToClipboard,
            TrimTrailingNewlines = TrimTrailingNewlines,
            OutputEncoding = Enum.IsDefined(OutputEncoding) ? OutputEncoding : CustomActionOutputEncoding.Utf8,
            TimeoutSeconds = Math.Clamp(TimeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds)
        };
    }

    public bool Equals(CustomActionConfig? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return string.Equals(Id, other.Id, StringComparison.Ordinal)
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && Enabled == other.Enabled
            && string.Equals(Executable, other.Executable, StringComparison.Ordinal)
            && SequenceEqualsOrdinal(Arguments, other.Arguments)
            && string.Equals(WorkingDirectory, other.WorkingDirectory, StringComparison.Ordinal)
            && TargetScope == other.TargetScope
            && MediaScope == other.MediaScope
            && CopyStdoutToClipboard == other.CopyStdoutToClipboard
            && TrimTrailingNewlines == other.TrimTrailingNewlines
            && OutputEncoding == other.OutputEncoding
            && TimeoutSeconds == other.TimeoutSeconds;
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Id, StringComparer.Ordinal);
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(Enabled);
        hash.Add(Executable, StringComparer.Ordinal);
        if (Arguments is not null)
        {
            for (int i = 0; i < Arguments.Count; i++)
            {
                hash.Add(Arguments[i], StringComparer.Ordinal);
            }
        }

        hash.Add(WorkingDirectory, StringComparer.Ordinal);
        hash.Add(TargetScope);
        hash.Add(MediaScope);
        hash.Add(CopyStdoutToClipboard);
        hash.Add(TrimTrailingNewlines);
        hash.Add(OutputEncoding);
        hash.Add(TimeoutSeconds);
        return hash.ToHashCode();
    }

    private static string? NormalizeWorkingDirectory(string? raw)
    {
        string sanitized = SanitizeSingleLine(raw);
        return string.IsNullOrEmpty(sanitized) ? null : sanitized;
    }

    private static string[] NormalizeArguments(IReadOnlyList<string>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return [];
        }

        int limit = Math.Min(arguments.Count, MaxArgumentsCount);
        List<string> result = new(limit);
        for (int i = 0; i < limit; i++)
        {
            string? item = arguments[i];
            if (item is null)
            {
                continue;
            }

            // 仅剔除空字节，保留参数自身合法空格（如格式化分隔符或含空格参数值）。
            result.Add(item.Contains('\0') ? item.Replace("\0", string.Empty, StringComparison.Ordinal) : item);
        }

        return result.Count == 0 ? [] : [.. result];
    }

    internal static string SanitizeSingleLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        StringBuilder sb = new(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!char.IsControl(c))
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Trim();
    }

    internal static string TruncateCodeUnitsSafe(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        int cut = maxLength;
        if (cut > 0 && char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return value[..cut].TrimEnd();
    }

    private static bool SequenceEqualsOrdinal(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        int leftCount = left?.Count ?? 0;
        int rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (int i = 0; i < leftCount; i++)
        {
            if (!string.Equals(left![i], right![i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// 本地后处理管道偏好设置（默认空列表，对默认用户零视觉噪音）。
/// </summary>
public sealed record PipelinePreferences
{
    public const int MaxActionsCount = 32;

    public IReadOnlyList<CustomActionConfig> CustomActions { get; init; } = [];

    public IReadOnlyList<CustomActionConfig> GetEnabledActionsFor(CustomActionTargetScope scope)
    {
        if (CustomActions is null || CustomActions.Count == 0)
        {
            return [];
        }

        List<CustomActionConfig>? matched = null;
        for (int i = 0; i < CustomActions.Count; i++)
        {
            CustomActionConfig? action = CustomActions[i];
            if (action is not null && action.Enabled && action.SupportsImage && action.MatchesScope(scope))
            {
                matched ??= [];
                matched.Add(action);
            }
        }

        return matched is null ? [] : matched;
    }

    public bool HasEnabledActionsFor(CustomActionTargetScope scope)
    {
        if (CustomActions is null || CustomActions.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < CustomActions.Count; i++)
        {
            CustomActionConfig? action = CustomActions[i];
            if (action is not null && action.Enabled && action.SupportsImage && action.MatchesScope(scope))
            {
                return true;
            }
        }

        return false;
    }

    public IReadOnlyList<CustomActionConfig> GetEnabledActionsForRecording()
    {
        if (CustomActions is null || CustomActions.Count == 0)
        {
            return [];
        }

        List<CustomActionConfig>? matched = null;
        for (int i = 0; i < CustomActions.Count; i++)
        {
            CustomActionConfig? action = CustomActions[i];
            if (action is not null && action.Enabled && action.MatchesRecording())
            {
                matched ??= [];
                matched.Add(action);
            }
        }

        return matched is null ? [] : matched;
    }

    public bool HasEnabledActionsForRecording()
    {
        if (CustomActions is null || CustomActions.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < CustomActions.Count; i++)
        {
            CustomActionConfig? action = CustomActions[i];
            if (action is not null && action.Enabled && action.MatchesRecording())
            {
                return true;
            }
        }

        return false;
    }

    public PipelinePreferences Normalize()
    {
        if (CustomActions is null || CustomActions.Count == 0)
        {
            return new PipelinePreferences { CustomActions = [] };
        }

        int limit = Math.Min(CustomActions.Count, MaxActionsCount);
        List<CustomActionConfig> normalized = new(limit);
        HashSet<string> usedIds = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < limit; i++)
        {
            CustomActionConfig? raw = CustomActions[i];
            if (raw is null)
            {
                continue;
            }

            CustomActionConfig item = raw.Normalize();
            if (!usedIds.Add(item.Id))
            {
                string uniqueId;
                do
                {
                    uniqueId = Guid.NewGuid().ToString("N")[..12];
                }
                while (!usedIds.Add(uniqueId));

                item = item with { Id = uniqueId };
            }

            normalized.Add(item);
        }

        return new PipelinePreferences
        {
            CustomActions = normalized.Count == 0 ? [] : [.. normalized]
        };
    }

    public bool Equals(PipelinePreferences? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        int leftCount = CustomActions?.Count ?? 0;
        int rightCount = other.CustomActions?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (int i = 0; i < leftCount; i++)
        {
            if (!Equals(CustomActions![i], other.CustomActions![i]))
            {
                return false;
            }
        }

        return true;
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        if (CustomActions is not null)
        {
            for (int i = 0; i < CustomActions.Count; i++)
            {
                hash.Add(CustomActions[i]);
            }
        }

        return hash.ToHashCode();
    }
}
