namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 活贴图窗与本地历史条目之间的线程安全关联句柄：
/// - 初始 PinToScreen 后台烘焙落盘后写入 EntryId 与最近落盘图像 SHA-256；
/// - 同一单消费者 FIFO 管道内的后续二次导出（复制/另存/入队/CLI）与主动取字回写按序读取该句柄，
///   消除贴图刚创建即二次脱敏导出时的时序竞争；
/// - 若原贴图来源命中敏感窗口黑名单，则标记 WasSkippedByPrivacy，阻止后续二次导出绕过隐私拦截。
/// </summary>
public sealed class HistoryPinBinding
{
    private readonly object _syncRoot = new();
    private string? _entryId;
    private string? _lastPersistedSha256Hex;
    private bool _wasSkippedByPrivacy;

    public string? EntryId
    {
        get
        {
            lock (_syncRoot)
            {
                return _entryId;
            }
        }
    }

    public bool WasSkippedByPrivacy
    {
        get
        {
            lock (_syncRoot)
            {
                return _wasSkippedByPrivacy;
            }
        }
    }

    public void RecordPersisted(string entryId, string sha256Hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256Hex);

        lock (_syncRoot)
        {
            _entryId = entryId;
            _lastPersistedSha256Hex = sha256Hex;
            _wasSkippedByPrivacy = false;
        }
    }

    public void UpdatePersistedHash(string sha256Hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256Hex);

        lock (_syncRoot)
        {
            _lastPersistedSha256Hex = sha256Hex;
        }
    }

    public void MarkSkippedByPrivacy()
    {
        lock (_syncRoot)
        {
            _wasSkippedByPrivacy = true;
            _entryId = null;
            _lastPersistedSha256Hex = null;
        }
    }

    public bool TryGetPersistedState(out string entryId, out string lastSha256Hex)
    {
        lock (_syncRoot)
        {
            if (!_wasSkippedByPrivacy &&
                !string.IsNullOrEmpty(_entryId) &&
                !string.IsNullOrEmpty(_lastPersistedSha256Hex))
            {
                entryId = _entryId;
                lastSha256Hex = _lastPersistedSha256Hex;
                return true;
            }
        }

        entryId = string.Empty;
        lastSha256Hex = string.Empty;
        return false;
    }
}
