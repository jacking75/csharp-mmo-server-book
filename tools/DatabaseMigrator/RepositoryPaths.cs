namespace DatabaseMigrator;

public static class RepositoryPaths
{
    /// <summary>database 디렉터리가 있는 저장소 루트. 도구는 어느 하위 폴더에서 실행해도 같은 스크립트를 본다.</summary>
    public static string FindRoot(string? start = null)
    {
        var directory = new DirectoryInfo(start ?? Environment.CurrentDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "database", "migrations")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("database/migrations 가 있는 저장소 루트를 찾을 수 없다.");
    }
}
