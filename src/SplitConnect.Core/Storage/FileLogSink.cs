using System.Text;
using SplitConnect.Core.Models;

namespace SplitConnect.Core.Storage;

/// <summary>
/// Penulis log harian thread-safe ke dalam folder portable data/logs/.
/// </summary>
public sealed class FileLogSink
{
    private readonly PortablePaths _paths;
    private readonly object _sync = new();

    public FileLogSink(PortablePaths paths)
    {
        _paths = paths;
        _paths.EnsureDirectoriesExist();
    }

    public void Write(TrafficLogEntry entry)
    {
        lock (_sync)
        {
            try
            {
                string filePath = _paths.GetTodayLogFilePath();
                File.AppendAllText(filePath, entry.FormattedLine + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Jangan mengganggu proses utama jika disk sementara terkunci
            }
        }
    }
}
