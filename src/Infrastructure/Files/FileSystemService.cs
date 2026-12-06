using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.Infrastructure.Files;

public sealed class FileSystemService : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public long GetFileLength(string path) => new FileInfo(path).Length;
    public DateTimeOffset GetLastWriteTimeUtc(string path) => new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);

    public bool IsReparsePoint(string path)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    public long GetAvailableFreeSpaceBytes(string path)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(root)) return 0;
        return new DriveInfo(root).AvailableFreeSpace;
    }
}
