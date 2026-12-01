using System.Security.Cryptography;

namespace AgentBoard.Rebuild;

internal static class LocalSessionKey
{
    internal static string Load(string directory)
    {
        var keyPath = Path.Combine(directory, "session.key");
        if (!File.Exists(keyPath))
        {
            var pending = Path.Combine(directory, $".session.{Guid.NewGuid():N}.tmp");
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var file = new FileStream(pending, options))
                {
                    file.Write(RandomNumberGenerator.GetBytes(48));
                    file.Flush(flushToDisk: true);
                }
                try { File.Move(pending, keyPath); }
                catch (IOException) when (File.Exists(keyPath)) { /* Another instance installed its complete key. */ }
            }
            finally { File.Delete(pending); }
        }
        var key = File.ReadAllBytes(keyPath);
        if (key.Length < 32) throw new InvalidDataException("Stored session key is incomplete; restore it from the database backup.");
        return Convert.ToBase64String(key);
    }
}
