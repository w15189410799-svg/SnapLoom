using System.Globalization;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.Core.Imaging;

/// <summary>
/// 导出文件落盘结果元数据。
/// </summary>
public sealed record ExportWriteResult(string FilePath, ExportImageFormat Format, int ByteLength);

/// <summary>
/// 纯 Core 防覆盖唯一路径落盘器：
/// 基于 FileMode.CreateNew 原子建文件并在重名时按 base.ext → base_1.ext → base_2.ext 自动递增，
/// 防并发竞态且绝不静默覆盖用户已有文件。
/// </summary>
public static class ExportFileWriter
{
    public const int DefaultMaxAttempts = 10_000;

    public static ExportWriteResult WriteUnique(
        string directory,
        string fileName,
        ReadOnlySpan<byte> payload,
        ExportImageFormat format,
        int maxAttempts = DefaultMaxAttempts)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Target directory must not be empty.", nameof(directory));
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Target file name must not be empty.", nameof(fileName));
        }

        if (maxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), maxAttempts, "maxAttempts must be at least 1.");
        }

        string normalizedDirectory = Path.GetFullPath(directory.Trim());
        string safeFileName = Path.GetFileName(fileName.Trim());
        if (string.IsNullOrWhiteSpace(safeFileName) ||
            !string.Equals(safeFileName, fileName.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException("Target file name must not contain directory separators.", nameof(fileName));
        }

        string baseName = Path.GetFileNameWithoutExtension(safeFileName);
        string extension = Path.GetExtension(safeFileName);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ImageExporter.GetDefaultExtension(format);
        }

        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "SnapLoom";
        }

        Directory.CreateDirectory(normalizedDirectory);

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            string candidateName = attempt == 0
                ? baseName + extension
                : string.Create(CultureInfo.InvariantCulture, $"{baseName}_{attempt}{extension}");
            string candidatePath = Path.Combine(normalizedDirectory, candidateName);

            FileStream? stream = null;
            try
            {
                stream = new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException ex) when (IsFileAlreadyExistsException(ex, candidatePath))
            {
                continue;
            }

            bool completed = false;
            try
            {
                using (stream)
                {
                    stream.Write(payload);
                    stream.Flush(flushToDisk: false);
                }

                completed = true;
                return new ExportWriteResult(candidatePath, format, payload.Length);
            }
            finally
            {
                if (!completed)
                {
                    TryDeleteQuietly(candidatePath);
                }
            }
        }

        throw new IOException(
            $"Failed to allocate a unique export file name after {maxAttempts} attempts in '{normalizedDirectory}'.");
    }

    private static bool IsFileAlreadyExistsException(IOException ex, string candidatePath)
    {
        const int ErrorFileExists = unchecked((int)0x80070050);
        const int ErrorAlreadyExists = unchecked((int)0x800700B7);
        return ex.HResult is ErrorFileExists or ErrorAlreadyExists || File.Exists(candidatePath);
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
