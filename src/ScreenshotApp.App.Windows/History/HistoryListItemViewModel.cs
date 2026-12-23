using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 历史快搜浮窗左侧列表单行轻量视图模型：
/// 持有单调递增 LoadGeneration 代数，用于在 VirtualizingStackPanel(Recycling) 容器复用或快速滚动时拦截过期异步缩略图回填防串图。
/// </summary>
public sealed class HistoryListItemViewModel : INotifyPropertyChanged
{
    private HistoryEntry _entry;
    private BitmapSource? _thumbnail;
    private long _loadGeneration;
    private int _isLoadingThumbnail;

    public HistoryListItemViewModel(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entry = entry;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public HistoryEntry Entry => _entry;

    public string EntryId => _entry.Id;

    public string ThumbnailCacheKey => HistoryThumbnailCache.BuildCacheKey(_entry.Id, _entry.ThumbnailFileName);

    public long LoadGeneration => Volatile.Read(ref _loadGeneration);

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value))
            {
                return;
            }

            _thumbnail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasThumbnail));
        }
    }

    public bool HasThumbnail => _thumbnail is not null;

    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_entry.SourceWindowTitle))
            {
                return _entry.SourceWindowTitle;
            }

            if (!string.IsNullOrWhiteSpace(_entry.SourceProcessName))
            {
                return _entry.SourceProcessName;
            }

            return "桌面截屏";
        }
    }

    public string SourceSubtitle
    {
        get
        {
            DateTimeOffset local = _entry.CapturedAtUtc.ToLocalTime();
            string timeText = local.Date == DateTimeOffset.Now.Date
                ? local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);

            if (string.IsNullOrWhiteSpace(_entry.SourceProcessName))
            {
                return timeText;
            }

            string trimmedTitle = _entry.SourceWindowTitle?.Trim() ?? string.Empty;
            string trimmedProcess = _entry.SourceProcessName.Trim();
            if (string.IsNullOrEmpty(trimmedTitle) ||
                string.Equals(trimmedTitle, trimmedProcess, StringComparison.OrdinalIgnoreCase))
            {
                return timeText;
            }

            return $"{trimmedProcess} · {timeText}";
        }
    }

    public string CapturedTimeFullText =>
        _entry.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string DimensionsAndSizeText =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{_entry.Width} × {_entry.Height} · {FormatByteSize(_entry.ImageBytesLength)}");

    public string DeliveryBadgesText => FormatDeliveryKinds(_entry.DeliveryKinds);

    public bool IsPinned => _entry.IsPinned;

    public bool IsRedacted => _entry.IsRedacted;

    public int RedactionCount => _entry.RedactionCount;

    public string RedactionBadgeText => _entry.RedactionCount > 0
        ? $"已脱敏 ({_entry.RedactionCount})"
        : "已脱敏";

    public bool HasOcrText => _entry.HasOcrText;

    public string OcrText => _entry.OcrText ?? string.Empty;

    public string OcrPreviewSnippet
    {
        get
        {
            if (!_entry.HasOcrText || string.IsNullOrWhiteSpace(_entry.OcrText))
            {
                return string.Empty;
            }

            string compact = _entry.OcrText
                .Replace("\r\n", " ", StringComparison.Ordinal)
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();

            return compact.Length <= 48 ? compact : $"{compact[..48]}…";
        }
    }

    public bool IsLoadingThumbnail => Volatile.Read(ref _isLoadingThumbnail) != 0;

    public long AdvanceLoadGeneration()
    {
        return Interlocked.Increment(ref _loadGeneration);
    }

    public bool TryBeginThumbnailLoad(out long generation)
    {
        if (_thumbnail is not null || Interlocked.CompareExchange(ref _isLoadingThumbnail, 1, 0) != 0)
        {
            generation = Volatile.Read(ref _loadGeneration);
            return false;
        }

        generation = Interlocked.Increment(ref _loadGeneration);
        return true;
    }

    public bool TryApplyThumbnail(long expectedGeneration, BitmapSource? thumbnail)
    {
        if (Volatile.Read(ref _loadGeneration) != expectedGeneration)
        {
            return false;
        }

        Volatile.Write(ref _isLoadingThumbnail, 0);
        if (thumbnail is not null)
        {
            Thumbnail = thumbnail;
        }

        return true;
    }

    public void ClearThumbnailAndInvalidate()
    {
        _ = Interlocked.Increment(ref _loadGeneration);
        Volatile.Write(ref _isLoadingThumbnail, 0);
        Thumbnail = null;
    }

    public void UpdateEntry(HistoryEntry updatedEntry)
    {
        ArgumentNullException.ThrowIfNull(updatedEntry);
        _entry = updatedEntry;
        OnPropertyChanged(string.Empty);
    }

    public static string FormatByteSize(long bytes)
    {
        long safeBytes = Math.Max(0L, bytes);
        if (safeBytes < 1024L)
        {
            return $"{safeBytes} B";
        }

        double kb = safeBytes / 1024.0;
        if (kb < 1024.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{kb:0.#} KB");
        }

        double mb = kb / 1024.0;
        if (mb < 1024.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{mb:0.#} MB");
        }

        double gb = mb / 1024.0;
        return string.Create(CultureInfo.InvariantCulture, $"{gb:0.##} GB");
    }

    public static string FormatDeliveryKinds(HistoryDeliveryKind kinds)
    {
        if (kinds == HistoryDeliveryKind.None)
        {
            return "本地记录";
        }

        List<string> labels = new(4);
        if ((kinds & HistoryDeliveryKind.Clipboard) != 0)
        {
            labels.Add("剪贴板");
        }

        if ((kinds & HistoryDeliveryKind.FileSave) != 0)
        {
            labels.Add("保存");
        }

        if ((kinds & HistoryDeliveryKind.Pin) != 0)
        {
            labels.Add("贴图");
        }

        if ((kinds & HistoryDeliveryKind.Queue) != 0)
        {
            labels.Add("连拍队列");
        }

        if ((kinds & HistoryDeliveryKind.Scrolling) != 0)
        {
            labels.Add("滚动长图");
        }

        if ((kinds & HistoryDeliveryKind.Beautify) != 0)
        {
            labels.Add("美化");
        }

        if ((kinds & HistoryDeliveryKind.CustomAction) != 0)
        {
            labels.Add("CLI");
        }

        if ((kinds & HistoryDeliveryKind.McpInteractive) != 0)
        {
            labels.Add("MCP");
        }

        return labels.Count == 0 ? "本地记录" : string.Join(" · ", labels);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
