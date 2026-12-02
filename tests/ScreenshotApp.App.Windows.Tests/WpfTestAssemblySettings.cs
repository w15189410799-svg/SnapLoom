using Xunit;

// WPF Application.LoadComponent / Pack URI PackagePart 在多 STA 线程并发加载同一 BAML 资源字典（如 VectorIcons.xaml）时非线程安全，
// 且各 UI 测试共享进程级 GdiResourceTracker.LiveDIBs 计数与前台窗口焦点，因此禁用本测试程序集跨类并行以消除偶发竞态。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
