namespace RdpManager.Core.Storage;

/// <summary>应用数据路径（按用户隔离，位于 %LOCALAPPDATA%\RdpManager）。</summary>
public static class AppPaths
{
    public const string AppFolderName = "RdpManager";

    public static string DataDir
    {
        get
        {
            // 允许通过环境变量覆盖数据目录（用于自动化冒烟测试 / 绿色版）
            var overrideDir = Environment.GetEnvironmentVariable("RDPMANAGER_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir))
            {
                return overrideDir;
            }

            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root))
            {
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local");
            }

            return Path.Combine(root, AppFolderName);
        }
    }

    public static string VaultPath => Path.Combine(DataDir, "vault.json");
    public static string LogPath => Path.Combine(DataDir, "rdpmanager.log");
}
