using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings;

/// <summary>
/// 进程级录屏环境探测缓存与并发去重协调器：
/// - 串行化底层 Media Foundation 探测，杜绝并发重复初始化与枚举；
/// - 非强制刷新时复用进行中的探测任务，且单次调用方取消不会中断共享探测或污染后续等待者。
/// </summary>
internal sealed class RecordingEnvironmentProbeCache
{
    private readonly Func<RecordingEnvironmentSnapshot> _probeFunc;
    private readonly object _stateLock = new();
    private readonly object _executionLock = new();
    private RecordingEnvironmentSnapshot? _cached;
    private Task<RecordingEnvironmentSnapshot>? _inFlightTask;

    public RecordingEnvironmentProbeCache(Func<RecordingEnvironmentSnapshot> probeFunc)
    {
        ArgumentNullException.ThrowIfNull(probeFunc);
        _probeFunc = probeFunc;
    }

    public bool TryGetCached(out RecordingEnvironmentSnapshot snapshot)
    {
        lock (_stateLock)
        {
            if (_cached is { IsProbed: true } cached)
            {
                snapshot = cached;
                return true;
            }
        }

        snapshot = default!;
        return false;
    }

    public RecordingEnvironmentSnapshot ProbeSync()
    {
        RecordingEnvironmentSnapshot snapshot;
        lock (_executionLock)
        {
            snapshot = _probeFunc();
        }

        lock (_stateLock)
        {
            _cached = snapshot;
        }

        return snapshot;
    }

    public Task<RecordingEnvironmentSnapshot> ProbeAsync(
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        Task<RecordingEnvironmentSnapshot> taskToAwait;
        lock (_stateLock)
        {
            if (!forceRefresh && _cached is { IsProbed: true } cached)
            {
                return Task.FromResult(cached);
            }

            if (!forceRefresh && _inFlightTask is { IsCompleted: false } existing)
            {
                taskToAwait = existing;
            }
            else
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return Task.FromCanceled<RecordingEnvironmentSnapshot>(cancellationToken);
                }

                TaskCompletionSource<RecordingEnvironmentSnapshot> tcs = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                Task<RecordingEnvironmentSnapshot> newTask = tcs.Task;
                _ = newTask.ContinueWith(
                    static faulted => _ = faulted.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                _inFlightTask = newTask;
                taskToAwait = newTask;
                _ = Task.Run(() => RunProbeAndComplete(tcs, newTask), CancellationToken.None);
            }
        }

        return cancellationToken.CanBeCanceled
            ? taskToAwait.WaitAsync(cancellationToken)
            : taskToAwait;
    }

    private void RunProbeAndComplete(
        TaskCompletionSource<RecordingEnvironmentSnapshot> tcs,
        Task<RecordingEnvironmentSnapshot> ownerTask)
    {
        try
        {
            RecordingEnvironmentSnapshot snapshot;
            lock (_executionLock)
            {
                snapshot = _probeFunc();
            }

            lock (_stateLock)
            {
                _cached = snapshot;
                if (ReferenceEquals(_inFlightTask, ownerTask))
                {
                    _inFlightTask = null;
                }
            }

            _ = tcs.TrySetResult(snapshot);
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_inFlightTask, ownerTask))
                {
                    _inFlightTask = null;
                }
            }

            _ = tcs.TrySetException(ex);
        }
    }
}
