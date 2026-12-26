using Microsoft.Data.Sqlite;

namespace Iyu.Tests;

/// <summary>Removes a test's SQLite database file.</summary>
public static class SqliteTestFile
{
    /// <summary>Deletes the file once nothing holds it. Work a host started in the background may still have a connection open for a moment
    /// after the host stopped; a file that stays held for five seconds is a leak, and the test fails with it.</summary>
    public static void Delete(string path)
    {
        for (var tries = 0; ; tries++)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException) when (tries < 50)
            {
                Thread.Sleep(100);
            }
        }
    }
}
